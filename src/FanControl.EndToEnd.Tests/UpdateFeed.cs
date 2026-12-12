using System.Security.Cryptography;
using System.Text.Json;

namespace FanControl.EndToEnd.Tests;

/// <summary>
/// What GitHub and the maintainer are to an installed copy: the latest release, signed with a key that only this run has,
/// which Windows Sandbox serves to itself over https, with a certificate that only the sandbox trusts.
/// </summary>
internal sealed class UpdateFeed : IDisposable
{
    private const string Address = "https://localhost:8443";
    private const string TaskName = "Fan Control E2E feed";

    /// <summary>Where the feed is in the sandbox: what <see cref="folder"/> holds, pushed.</summary>
    private const string Served = $@"{Sandbox.WorkFolder}\feed";

    /// <summary>Serves the files of <see cref="Served"/>, to one client at a time.</summary>
    private const string Server = $$"""
        $listener = [Net.HttpListener]::new()
        $listener.Prefixes.Add('{{Address}}/')
        $listener.Start()
        while ($true) {
            $context = $listener.GetContext()
            try {
                $file = [IO.File]::OpenRead('{{Served}}' + $context.Request.Url.LocalPath)
                try {
                    $context.Response.ContentLength64 = $file.Length
                    $file.CopyTo($context.Response.OutputStream)
                }
                finally { $file.Dispose() }
            }
            catch { $context.Response.StatusCode = 404 }
            try { $context.Response.Close() } catch { }
        }
        """;

    /// <summary>Ends and removes what an earlier run or this one started.</summary>
    private const string Stop = $$"""
        Get-ScheduledTask -TaskName '{{TaskName}}' -ErrorAction SilentlyContinue | ForEach-Object {
            Stop-ScheduledTask -InputObject $_
            Unregister-ScheduledTask -InputObject $_ -Confirm:$false
        }
        if (netsh http show sslcert ipport=0.0.0.0:8443 | Select-String '0.0.0.0:8443') { netsh http delete sslcert ipport=0.0.0.0:8443 | Out-Null }
        Get-ChildItem Cert:\LocalMachine\My, Cert:\LocalMachine\Root |
            Where-Object FriendlyName -eq '{{TaskName}}' |
            Remove-Item
        if (Test-Path '{{Served}}') { Remove-Item '{{Served}}' -Recurse -Force }
        """;

    /// <summary>
    /// Windows serves https itself, with a certificate that only the machine's own store has. A task, because what
    /// <c>target exec</c> starts ends with it.
    /// </summary>
    private const string Start = $$"""
        $certificate = New-SelfSignedCertificate -DnsName localhost -FriendlyName '{{TaskName}}' -CertStoreLocation Cert:\LocalMachine\My
        $root = Get-Item Cert:\LocalMachine\Root
        $root.Open('ReadWrite')
        $root.Add($certificate)
        $root.Close()
        netsh http add sslcert ipport=0.0.0.0:8443 certhash=$($certificate.Thumbprint) certstorename=MY 'appid={2fce0d7c-9a4e-4a55-a07c-5ad7a4cbf9d0}' | Out-Null
        if ($LASTEXITCODE) { throw "netsh couldn't use the certificate." }

        $action = New-ScheduledTaskAction -Execute powershell.exe -Argument '-NoProfile -ExecutionPolicy Bypass -File {{Served}}\feed.ps1'
        Register-ScheduledTask -TaskName '{{TaskName}}' -Action $action -User SYSTEM | Start-ScheduledTask
        """;

    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("fancontrol-e2e-feed-");

    /// <summary>The service's settings, under <c>FanControl:Updates</c>, that make it take its updates from here.</summary>
    public object Settings => new
    {
        TrustedKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
        FeedUrl = $"{Address}/release.json",
    };

    public async Task StartAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(folder.FullName, "feed.ps1"), Server);
        await Sandbox.PowerShellAsync(Stop);
        await Sandbox.PushAsync(folder.FullName, "feed");
        await Sandbox.PowerShellAsync(Start);
    }

    public static Task StopAsync() => Sandbox.PowerShellAsync(Stop);

    /// <summary>Makes an MSI the latest release, as the release workflow does.</summary>
    public async Task PublishAsync(string version, string msi)
    {
        var name = $"FanControl-{version}-x64.msi";
        var copy = new FileInfo(Path.Combine(folder.FullName, name));
        File.Copy(msi, copy.FullName, overwrite: true);

        await using (var content = copy.OpenRead())
        {
            var manifest = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version,
                packages = new Dictionary<string, object>
                {
                    ["win-x64"] = new
                    {
                        url = $"{Address}/{name}",
                        size = content.Length,
                        sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(content)),
                    },
                },
            });
            await File.WriteAllBytesAsync(Path.Combine(folder.FullName, "release.json"), manifest);
            await File.WriteAllBytesAsync(
                Path.Combine(folder.FullName, "release.json.sig"),
                key.SignData(manifest, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        }

        // Only what changed is copied.
        await Sandbox.PushAsync(folder.FullName, "feed");
    }

    public void Dispose()
    {
        key.Dispose();
        folder.Delete(recursive: true);
    }
}
