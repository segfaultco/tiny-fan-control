using System;
using System.IO;

namespace TinyFanControl.WinUI3.Services;

/// <summary>Where the app keeps its own files: %LocalAppData%\TinyFanControl.</summary>
/// <remarks>
/// <c>TINYFANCONTROL_APP_DATA</c> moves it, so a measured run (tfcperf's app scenario) never reads or changes the user's
/// setup and settings.
/// </remarks>
internal static class AppDataFolder
{
    public const string Variable = "TINYFANCONTROL_APP_DATA";

    public static string Get() =>
        Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } folder
            ? folder
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TinyFanControl");
}
