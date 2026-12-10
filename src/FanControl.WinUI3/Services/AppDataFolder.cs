using System;
using System.IO;

namespace FanControl.WinUI3.Services;

/// <summary>Where the app keeps its own files: %LocalAppData%\FanControl.</summary>
/// <remarks>
/// <c>FANCONTROL_APP_DATA</c> moves it, so a measured run (fcperf's app scenario) never reads or changes the user's
/// setup and settings.
/// </remarks>
internal static class AppDataFolder
{
    public const string Variable = "FANCONTROL_APP_DATA";

    public static string Get() =>
        Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } folder
            ? folder
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FanControl");
}
