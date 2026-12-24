param($what, $name = "tests", [int]$rounds = 60)
$ErrorActionPreference = 'Continue'
$repository = Split-Path $PSScriptRoot
$app = 'C:\Program Files\TinyFanControl\App\TinyFanControl.WinUI3.exe'
$key = 'HKLM:\SYSTEM\CurrentControlSet\Services\TinyFanControlService'
$source = 'HKLM:\SYSTEM\CurrentControlSet\Services\EventLog\Application\TinyFanControl.Service'

function Show-Why($name, $minutes = 6) {
    New-Item -ItemType Directory "$repository\shots" -Force | Out-Null
    $started = (Get-Date).AddMinutes(-$minutes)
    "---- why $name"
    "-- processes that started and ended"
    Get-WinEvent -FilterHashtable @{ LogName = 'Security'; Id = 4688, 4689; StartTime = $started } -ErrorAction SilentlyContinue | Sort-Object TimeCreated, RecordId | ForEach-Object {
        $data = @{}
        ([xml]$_.ToXml()).Event.EventData.Data | ForEach-Object { $data[$_.Name] = $_.'#text' }
        $time = $_.TimeCreated.ToString('HH:mm:ss.fff')
        if ($_.Id -eq 4688 -and $data.NewProcessName -match 'TinyFan|explorer|WerFault|powershell|winapp|msiexec|consent|smartscreen|openwith') { "$time start $($data.NewProcessId) $($data.NewProcessName) by $($data.ProcessId) $($data.ParentProcessName) $($data.CommandLine)".Substring(0, [Math]::Min(330, "$time start $($data.NewProcessId) $($data.NewProcessName) by $($data.ProcessId) $($data.ParentProcessName) $($data.CommandLine)".Length)) }
        if ($_.Id -eq 4689 -and $data.ProcessName -match 'TinyFan|explorer|WerFault') { "$time end   $($data.ProcessId) $($data.ProcessName) with $($data.Status)" }
    }
    Get-Process | Where-Object { $_.SessionId -ne 0 -or $_.Name -like 'TinyFan*' } | Sort-Object StartTime | Format-Table Name, Id, SessionId, StartTime, MainWindowTitle -AutoSize | Out-String -Width 200
    foreach ($log in 'Application', 'System', 'Microsoft-Windows-Shell-Core/Operational', 'Microsoft-Windows-AppModel-Runtime/Admin') {
        "-- $log"
        Get-WinEvent -FilterHashtable @{ LogName = $log; StartTime = $started } -ErrorAction SilentlyContinue | Select-Object -First 80 | ForEach-Object {
            $message = "$($_.Message)" -replace '\s+', ' '
            $most = if ($message -match 'TinyFan') { 3000 } else { 300 }
            "$($_.TimeCreated.ToString('HH:mm:ss.fff')) $($_.ProviderName) $($_.Id) $($message.Substring(0, [Math]::Min($most, $message.Length)))"
        }
    }
    Get-ChildItem "$env:LOCALAPPDATA\TinyFanControl", 'C:\Program Files\TinyFanControl\Data' -Recurse -ErrorAction SilentlyContinue | Format-Table FullName, Length, LastWriteTime -AutoSize | Out-String -Width 200
    winapp ui list-windows
    Add-Type -AssemblyName System.Windows.Forms, System.Drawing
    $bounds = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $bitmap = New-Object System.Drawing.Bitmap $bounds.Width, $bounds.Height
    [System.Drawing.Graphics]::FromImage($bitmap).CopyFromScreen(0, 0, 0, 0, $bitmap.Size)
    $bitmap.Save("$repository\shots\$name.png")
    Copy-Item "$env:LOCALAPPDATA\TinyFanControl\Dumps\*.dmp" "$repository\shots" -ErrorAction SilentlyContinue
}

switch ($what) {
    'audit' {
        # So that a failure shows which processes started and how they ended
        auditpol /set /subcategory:'{0CCE922B-69AE-11D9-BED3-505054503030}' /success:enable
        auditpol /set /subcategory:'{0CCE922C-69AE-11D9-BED3-505054503030}' /success:enable
        reg add HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\Audit /v ProcessCreationIncludeCmdLine_Enabled /t REG_DWORD /d 1 /f
    }
    'why' { Show-Why $name 2 }
    'first-starts' {
        # How often the app survives its first start: waiting as .NET does by itself (1) and as the fix does (0), with WinUI's checks for nested messages off and on
        $msi = (Get-Item msi\*.msi).FullName
        $msiexec = Start-Process msiexec -ArgumentList '/i', $msi, '/qn' -Wait -PassThru
        "installed: $($msiexec.ExitCode); $env:NUMBER_OF_PROCESSORS processors"
        Set-ItemProperty $key -Name Environment -Type MultiString -Value 'TinyFanControl__Backends__sim__Enabled=true', 'Logging__EventLog__LogLevel__TinyFanControl=Debug'
        Restart-Service TinyFanControlService -Force
        $xaml = 'HKLM:\Software\Microsoft\WinUI\Xaml'
        New-Item $xaml -Force | Out-Null
        $env:TFC_WAITS = "$repository\waits.txt"
        New-Item -ItemType Directory "$repository\shots" -Force | Out-Null
        $results = foreach ($round in 1..$rounds) {
            foreach ($checks in 0, 1) {
                foreach ($pumps in '1', '0') {
                    Set-ItemProperty $xaml -Name EnableReentrancyChecks -Type DWord -Value $checks
                    $env:TFC_PUMP = $pumps
                    Get-ChildItem "$env:LOCALAPPDATA\TinyFanControl" -ErrorAction SilentlyContinue | Where-Object Name -ne 'Dumps' | Remove-Item -Recurse -Force
                    Remove-Item $env:TFC_WAITS -ErrorAction SilentlyContinue
                    $process = Start-Process $app -PassThru
                    $null = $process.Handle # so that its exit code can be read
                    $ended = $process.WaitForExit(5000)
                    if (-not $ended -and (Get-Process WerFault -ErrorAction SilentlyContinue)) { $ended = $process.WaitForExit(60000) }
                    $process.Refresh()
                    $code = if ($ended) { '0x{0:X8}' -f $process.ExitCode } elseif ($process.MainWindowHandle -eq 0) { 'no window' } else { 'fine' }
                    [pscustomobject]@{ Checks = $checks; Pumps = $pumps; Result = $code; Waits = [int](Get-Content $env:TFC_WAITS -ErrorAction SilentlyContinue) }
                    if ($ended) {
                        Write-Host "$(Get-Date -Format HH:mm:ss) round $round, checks $checks, pumps ${pumps}: $code"
                        if ($checks -eq 0) { Copy-Item "$env:LOCALAPPDATA\TinyFanControl\Dumps\*.dmp" "$repository\shots" -ErrorAction SilentlyContinue }
                    }
                    else { Stop-Process -Id $process.Id -Force }
                    Start-Sleep -Milliseconds 200
                }
            }
        }
        $results | Group-Object Checks, Pumps | ForEach-Object {
            $waited = @($_.Group | Where-Object Waits -gt 0)
            "RESULT checks,pumps=$($_.Name): $($_.Count) starts, $(($_.Group | Group-Object Result | ForEach-Object { "$($_.Count) $($_.Name)" }) -join ', '); the UI thread waited in $($waited.Count) of them, at most $(($_.Group.Waits | Measure-Object -Maximum).Maximum) times"
        }
    }
    'starts' {
        $msi = (Get-Item msi\*.msi).FullName
        $msiexec = Start-Process msiexec -ArgumentList '/i', $msi, '/qn' -Wait -PassThru
        "installed: $($msiexec.ExitCode); the MSI registered the source: $(Test-Path $source)"
        sc.exe failure TinyFanControlService reset= 0 actions= '""'
        foreach ($settings in , @('TinyFanControl__Backends__sim__Enabled=true', 'Logging__EventLog__LogLevel__TinyFanControl=Debug')) {
            Set-ItemProperty $key -Name Environment -Type MultiString -Value $settings
            foreach ($registered in $false, $true) {
                $crashes = 0; $told = 0
                $begin = Get-Date
                foreach ($i in 1..150) {
                    Stop-Service TinyFanControlService -ErrorAction SilentlyContinue
                    Remove-Item $source -Recurse -ErrorAction SilentlyContinue
                    Start-Sleep -Milliseconds 1200
                    if ($registered) { New-Item $source | New-ItemProperty -Name EventMessageFile -PropertyType ExpandString -Value 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\EventLogMessages.dll' | Out-Null; Start-Sleep -Milliseconds 200 }
                    $before = Get-Date
                    Start-Service TinyFanControlService -ErrorAction SilentlyContinue
                    Start-Sleep -Milliseconds 600
                    if ((Get-Service TinyFanControlService).Status -ne 'Running') {
                        $crashes++
                        if ($told++ -lt 2) {
                            Start-Sleep 1
                            Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $before } -ErrorAction SilentlyContinue | Where-Object Message -like '*TinyFan*' | ForEach-Object { "  $($_.TimeCreated.ToString('HH:mm:ss.fff')) $($_.ProviderName) $($_.Id) $($_.Message.Substring(0, [Math]::Min(4000, $_.Message.Length)))" }
                        }
                    }
                }
                "$($settings[1]), source registered before the start: ${registered}: $crashes of 150 starts failed, in $([int]((Get-Date) - $begin).TotalSeconds) s"
            }
        }
    }
    'install' {
        # Whether the MSI leaves the source as .NET would have, and takes it away again
        $msi = (Get-Item msi\*.msi).FullName
        $msiexec = Start-Process msiexec -ArgumentList '/i', $msi, '/qn' -Wait -PassThru
        "installed: $($msiexec.ExitCode)"
        reg query 'HKLM\SYSTEM\CurrentControlSet\Services\EventLog\Application\TinyFanControl.Service'
        $msiexec = Start-Process msiexec -ArgumentList '/x', $msi, '/qn' -Wait -PassThru
        "uninstalled: $($msiexec.ExitCode)"
        reg query 'HKLM\SYSTEM\CurrentControlSet\Services\EventLog\Application\TinyFanControl.Service'
    }
}
exit 0
