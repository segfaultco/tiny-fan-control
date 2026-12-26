using System.Text;
using Microsoft.VisualBasic.FileIO;
using Xunit;

namespace TinyFanControl.EndToEnd.Tests;

/// <summary>
/// TinyFanControl as the MSI installs it in Windows Sandbox, which winapp starts on first use and keeps running between
/// test runs. GitHub's runners can't start one, but each is thrown away after its job: there, the sandbox is the runner.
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

    /// <summary>
    /// Whether the sandbox is the machine that the tests run on. Never one that somebody keeps, not even if it runs jobs for
    /// GitHub: the tests uninstall TinyFanControl and delete what it saved.
    /// </summary>
    private static readonly bool IsThisMachine = Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted";

    /// <summary>Copies a file or a folder into the sandbox and returns its path there.</summary>
    public static async Task<string> PushAsync(string source, string name)
    {
        var path = $@"{WorkFolder}\{name}";
        if (!IsThisMachine)
            await Programs.RunAsync("winapp", "target", "push", "sandbox", source, name);
        else if (File.Exists(source))
            FileSystem.CopyFile(source, path, overwrite: true);
        else
            FileSystem.CopyDirectory(source, path, overwrite: true);

        return path;
    }

    /// <summary>Runs a command in the sandbox, as its user, who is an administrator.</summary>
    public static Task<string> ExecAsync(params string[] command) => IsThisMachine
        ? Programs.RunAsync(command[0], command[1..])
        : Programs.RunAsync("winapp", ["target", "exec", "sandbox", "--", .. command]);

    /// <summary>
    /// Runs a script, sent encoded so that no quote in it is lost on the way into the sandbox. PowerShell fails it when
    /// its last command fails, even one told to continue silently, so the scripts check before they act instead.
    /// </summary>
    public static Task<string> PowerShellAsync(string script) => ExecAsync(
        "powershell", "-NoProfile", "-NonInteractive", "-EncodedCommand",
        Convert.ToBase64String(Encoding.Unicode.GetBytes($$"""
            $ErrorActionPreference = 'Stop'
            $ProgressPreference = 'SilentlyContinue'
            trap { $_ | Out-String; exit 1 } # as text: on its own, PowerShell writes a serialized object
            # Not PowerShell 7's, when that runs the tests on GitHub: Windows PowerShell can't load its modules.
            $env:PSModulePath = [Environment]::GetEnvironmentVariable('PSModulePath', 'Machine')
            {{script}}
            """)));

    /// <summary>
    /// Starts the app through Explorer, and waits for its process, without which winapp gives up at once. A process that
    /// <c>target exec</c> starts itself ends with that command.
    /// </summary>
    public static Task LaunchAppAsync() => PowerShellAsync($$"""
        Start-Process explorer.exe '"{{App}}"' -Wait # its exit code says nothing about the launch
        for ($i = 0; $i -lt 50 -and -not (Get-Process {{AppProcess}} -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 100 }
        """);

    public static Task<string> UiAsync(string verb, params string[] args) =>
        Programs.RunAsync("winapp", ["ui", verb, .. args, "-a", AppProcess, "--on", IsThisMachine ? "local" : "sandbox"]);

    /// <summary>
    /// Waits for an element of the app, or for it to show <paramref name="value"/>. On a timeout, saves a screenshot
    /// next to the tests and names it in the exception.
    /// </summary>
    public static async Task WaitForAsync(string selector, string? value = null, int timeoutMs = 15_000)
    {
        string[] condition = value is null ? [selector] : [selector, "--value", value];
        try
        {
            await UiAsync("wait-for", [.. condition, "--timeout", $"{timeoutMs}"]);
        }
        catch (ProgramException exception)
        {
            throw new TimeoutException($"{exception.Message}{Environment.NewLine}Screenshot: {await ScreenshotAsync()}", exception);
        }
    }

    private static async Task<string> ScreenshotAsync()
    {
        var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "failures")).FullName;
        var name = TestContext.Current.Test?.TestDisplayName ?? "setup";
        var path = Path.Combine(folder, $"{string.Concat(name.Split(Path.GetInvalidFileNameChars()))}.png");
        try
        {
            await UiAsync("screenshot", "-o", path);
            return path;
        }
        catch (ProgramException exception)
        {
            return $"none ({exception.Message})";
        }
    }
}
