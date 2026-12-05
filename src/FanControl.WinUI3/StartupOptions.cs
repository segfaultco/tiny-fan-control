using System;
using System.Collections.Generic;
using System.Linq;

namespace FanControl.WinUI3;

/// <summary>Command-line switches understood by the app.</summary>
/// <param name="TrayOnly">Start (or stay) in the tray without opening the main window, e.g. for sign-in autostart.</param>
/// <param name="Demo">
/// Show built-in sample hardware instead of connecting to the service. Only the first launch's value counts;
/// later launches are redirected to the running instance.
/// </param>
public sealed record StartupOptions(bool TrayOnly, bool Demo)
{
    public const string TrayArgument = "--tray";
    public const string DemoArgument = "--demo";

    public static StartupOptions FromArgs(IEnumerable<string> args)
    {
        var switches = args.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(switches.Contains(TrayArgument), switches.Contains(DemoArgument));
    }

    /// <summary>Parses the raw argument string a redirected launch carries.</summary>
    public static StartupOptions FromCommandLine(string? commandLine) =>
        FromArgs((commandLine ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}
