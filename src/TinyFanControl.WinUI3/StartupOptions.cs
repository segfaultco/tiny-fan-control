using System;
using System.Collections.Generic;
using System.Linq;

namespace TinyFanControl.WinUI3;

/// <summary>Command-line switches understood by the app.</summary>
/// <param name="Background">
/// Run in the tray, without the main window, or not at all for a user who turned that off: see
/// <see cref="Services.AppSettings.KeepInTray"/>. Windows starts the app so at sign-in.
/// </param>
/// <param name="Demo">
/// Show built-in sample hardware instead of connecting to the service. Only the first launch's value counts;
/// later launches are redirected to the running instance.
/// </param>
/// <param name="DemoLaptop">
/// With <paramref name="Demo"/>: a laptop whose fan nothing controls yet, where the machine setup offers to look for its
/// control, in place of the tower with every kind of fan control.
/// </param>
public sealed record StartupOptions(bool Background, bool Demo, bool DemoLaptop = false)
{
    public const string BackgroundArgument = "--background";
    public const string DemoArgument = "--demo";
    public const string DemoLaptopArgument = "--demo-laptop";

    public static StartupOptions FromArgs(IEnumerable<string> args)
    {
        var switches = args.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var laptop = switches.Contains(DemoLaptopArgument);
        return new(switches.Contains(BackgroundArgument), laptop || switches.Contains(DemoArgument), laptop);
    }

    /// <summary>Parses the raw argument string a redirected launch carries.</summary>
    public static StartupOptions FromCommandLine(string? commandLine) =>
        FromArgs((commandLine ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}
