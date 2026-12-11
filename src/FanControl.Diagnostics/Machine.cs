using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace FanControl.Diagnostics;

/// <summary>What this machine runs, as far as Fan Control depends on it.</summary>
internal static class Machine
{
    /// <summary>How the names of programs start that drive fans or read the same chips, and so can get in the way.</summary>
    private static readonly string[] Rivals =
    [
        "AIDA64", "AISuite", "AlienFX", "AlienwareCommandCenter", "Argus", "Armoury", "AsusFanControl", "atkexComSvc", "AWCC", "CAM",
        "DellFanManagement", "FanControl", "FanXpert", "GCC", "GHelper", "HandheldCompanion", "HWiNFO", "iCUE", "L-Connect", "LegionSpace",
        "LegionZone", "Lenovo Legion Toolkit", "LenovoVantage", "LibreHardwareMonitor", "MSI Center", "MSI.CentralServer", "MSIAfterburner", "NBFC",
        "NitroSense", "NZXT", "OmenCommandCenter", "OpenHardwareMonitor", "PredatorSense", "SignalRgb", "SIV", "SpeedFan", "ThrottleStop", "TTRGB", "Xtu",
    ];

    /// <summary>Not the other program called FanControl: ours spells it like this.</summary>
    private static readonly string[] Ours = ["fancontrol", "FanControl.Service", "FanControl.WinUI3"];

    public static async Task<string> DescribeAsync(FileInfo[] dumps, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        text.AppendLine($"Saved {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} by Fan Control {Version}, {(Environment.IsPrivilegedProcess ? "elevated" : "not elevated")}");
        text.AppendLine($"Windows {Environment.OSVersion.Version}, {RuntimeInformation.OSArchitecture}, running for {TimeSpan.FromMilliseconds(Environment.TickCount64):d\\.hh\\:mm\\:ss}");
        text.AppendLine($"PawnIO driver: {PawnIOVersion() ?? "not installed"}");

        Section("Programs that may get in the way", Process.GetProcesses()
            .Select(process => process.ProcessName)
            .Where(name => Rivals.Any(rival => name.StartsWith(rival, StringComparison.OrdinalIgnoreCase)) && !Ours.Contains(name))
            .Distinct()
            .Order());
        Section("Crash dumps", dumps.Select(file => $"{file.Name}, {file.LastWriteTimeUtc:yyyy-MM-dd HH:mm:ss}Z, {file.Length >> 20} MB"));

        foreach (var arguments in new[] { "queryex FanControlService", "qc FanControlService", "qfailure FanControlService", "queryex PawnIO" })
        {
            text.AppendLine().AppendLine($"sc {arguments}");
            text.AppendLine(await ServiceControlAsync(arguments, cancellationToken).ConfigureAwait(false));
        }

        return text.ToString();

        void Section(string title, IEnumerable<string> lines) =>
            text.AppendLine().AppendLine(title).AppendLine(string.Join(Environment.NewLine, lines.DefaultIfEmpty("none").Select(line => $"  {line}")));
    }

    /// <summary>What <c>sc</c> says, whether it failed or not: how it failed is worth knowing too.</summary>
    private static async Task<string> ServiceControlAsync(string arguments, CancellationToken cancellationToken)
    {
        // In Windows' own folder: nothing elsewhere on the path can take its place.
        var sc = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), arguments) { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        var output = await Process.RunAndCaptureTextAsync(sc, cancellationToken).ConfigureAwait(false);
        return (output.StandardOutput + output.StandardError).Trim();
    }

    private static string Version =>
        typeof(Machine).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? string.Empty;

    private static string? PawnIOVersion() => Registry.GetValue(
        @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO", "DisplayVersion", null) as string;
}
