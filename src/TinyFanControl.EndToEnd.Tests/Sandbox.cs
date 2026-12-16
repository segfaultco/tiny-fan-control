using System.Text;
using Xunit;

namespace TinyFanControl.EndToEnd.Tests;

/// <summary>
/// TinyFanControl as the MSI installs it in Windows Sandbox, which winapp starts on first use and keeps running between
/// test runs.
/// </summary>
internal static class Sandbox
{
    public const string InstallFolder = @"C:\Program Files\TinyFanControl";
    public const string App = $@"{InstallFolder}\App\TinyFanControl.WinUI3.exe";
    public const string Cli = $@"{InstallFolder}\Cli\tinyfancontrol.exe";
    public const string ServiceName = "TinyFanControlService";

    /// <summary>Where <see cref="PushAsync"/> puts files: winapp's work area in the sandbox.</summary>
    public const string WorkFolder = @"C:\WinApp\work";

    private const string AppProcess = "TinyFanControl.WinUI3";

    /// <summary>Copies a file into the sandbox and returns its path there.</summary>
    public static async Task<string> PushAsync(string source, string name)
    {
        await Winapp.RunAsync("target", "push", "sandbox", source, name);
        return $@"{WorkFolder}\{name}";
    }

    /// <summary>Runs a command in the sandbox, as its user, who is an administrator.</summary>
    public static Task<string> ExecAsync(params string[] command) =>
        Winapp.RunAsync(["target", "exec", "sandbox", "--", .. command]);

    /// <summary>
    /// Runs a script, sent encoded so that no quote in it is lost on the way into the sandbox. PowerShell fails it when
    /// its last command fails, even one told to continue silently, so the scripts check before they act instead.
    /// </summary>
    public static Task<string> PowerShellAsync(string script) => ExecAsync(
        // Text: errors as messages, not serialized objects.
        "powershell", "-NoProfile", "-NonInteractive", "-OutputFormat", "Text", "-EncodedCommand",
        Convert.ToBase64String(Encoding.Unicode.GetBytes(
            $"$ErrorActionPreference = 'Stop'\n$ProgressPreference = 'SilentlyContinue'\n{script}")));

    /// <summary>
    /// Starts the app through Explorer. A process that <c>target exec</c> starts itself ends with that command.
    /// </summary>
    public static Task LaunchAppAsync() =>
        // Explorer's exit code says nothing about the launch; the wait for the window does.
        Winapp.TryRunAsync("target", "exec", "sandbox", "--", "explorer.exe", App);

    public static Task<string> UiAsync(string verb, params string[] args) =>
        Winapp.RunAsync(["ui", verb, .. args, "-a", AppProcess, "--on", "sandbox"]);

    /// <summary>
    /// Waits for an element of the app, or for it to show <paramref name="value"/>. On a timeout, saves a screenshot
    /// next to the tests and names it in the exception.
    /// </summary>
    public static async Task WaitForAsync(string selector, string? value = null, int timeoutMs = 15_000)
    {
        string[] args = value is null
            ? ["ui", "wait-for", selector, "--timeout", $"{timeoutMs}", "-a", AppProcess, "--on", "sandbox"]
            : ["ui", "wait-for", selector, "--value", value, "--timeout", $"{timeoutMs}", "-a", AppProcess, "--on", "sandbox"];

        var (exitCode, output) = await Winapp.TryRunAsync(args);
        if (exitCode != 0)
        {
            var screenshot = await ScreenshotAsync();
            throw new WinappException(args, exitCode, $"{output}{Environment.NewLine}Screenshot: {screenshot}");
        }
    }

    private static async Task<string> ScreenshotAsync()
    {
        var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "failures")).FullName;
        var name = TestContext.Current.Test?.TestDisplayName ?? "setup";
        var path = Path.Combine(folder, $"{string.Concat(name.Split(Path.GetInvalidFileNameChars()))}.png");

        var (exitCode, output) = await Winapp.TryRunAsync("ui", "screenshot", "-a", AppProcess, "--on", "sandbox", "-o", path);
        return exitCode == 0 ? path : $"none ({output.Trim()})";
    }
}
