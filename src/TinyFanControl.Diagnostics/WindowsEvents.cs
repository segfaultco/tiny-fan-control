using System.Diagnostics.Eventing.Reader;
using System.Text;
using EventLevel = System.Diagnostics.Tracing.EventLevel;

namespace TinyFanControl.Diagnostics;

/// <summary>What Windows' event logs say about TinyFanControl, newest first.</summary>
internal static class WindowsEvents
{
    /// <summary>Of each log. On a machine where much goes wrong, the latest ones say enough.</summary>
    private const int MaxEvents = 1000;

    /// <summary>What the service logged, how it or the app crashed, and how installing it went.</summary>
    public static string OfTinyFanControl(CancellationToken cancellationToken) => Read(
        "Application",
        ["TinyFanControl.Service", ".NET Runtime", "Application Error", "Application Hang", "Windows Error Reporting", "MsiInstaller"],
        cancellationToken);

    /// <summary>When Windows started, slept, woke, and started or restarted the service.</summary>
    public static string OfServicesAndSleep(CancellationToken cancellationToken) => Read(
        "System",
        ["Service Control Manager", "EventLog", "Microsoft-Windows-Kernel-Power", "Microsoft-Windows-Power-Troubleshooter"],
        cancellationToken);

    /// <summary>The last 30 days of some sources of a log.</summary>
    private static string Read(string log, string[] sources, CancellationToken cancellationToken)
    {
        var sourceIsOne = string.Join(" or ", sources.Select(source => $"@Name='{source}'"));
        var query = new EventLogQuery(log, PathType.LogName, $"*[System[Provider[{sourceIsOne}] and TimeCreated[timediff(@SystemTime) <= 2592000000]]]") { ReverseDirection = true };

        var text = new StringBuilder();
        using var reader = new EventLogReader(query);
        for (var count = 0; count < MaxEvents && reader.ReadEvent() is { } entry;)
        {
            using (entry)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Only its parts when Windows can't find the text to put them in, as of a program that was uninstalled.
                var message = entry.FormatDescription() ?? string.Join('\n', entry.Properties.Select(property => property.Value));
                if (!IsWanted(entry, message))
                    continue;

                count++;
                text.AppendLine($"{entry.TimeCreated?.ToUniversalTime():yyyy-MM-dd HH:mm:ss}Z {entry.ProviderName} {entry.Id} {(EventLevel)(entry.Level ?? 0)}");
                text.AppendLine("    " + message.ReplaceLineEndings("\n").Trim().Replace("\n", "\n    ")).AppendLine();
            }
        }

        return text.Length > 0 ? text.ToString() : "none";
    }

    /// <summary>Other programs write to most of these sources too.</summary>
    private static bool IsWanted(EventRecord entry, string message) => entry.ProviderName switch
    {
        // Windows started, stopped, or stopped unexpectedly. Others have what doesn't help, such as the computer's former name.
        "EventLog" => entry.Id is 6005 or 6006 or 6008,
        "TinyFanControl.Service" or "Microsoft-Windows-Kernel-Power" or "Microsoft-Windows-Power-Troubleshooter" => true,
        _ => new[] { "TinyFanControl", "PawnIO" }.Any(name => message.Contains(name, StringComparison.OrdinalIgnoreCase)),
    };
}
