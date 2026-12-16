using System.Diagnostics;
using System.Security.Principal;
using System.Xml.Linq;
using Microsoft.Extensions.Logging.Abstractions;
using TinyFanControl.Service.Updates;
using Xunit;

namespace TinyFanControl.Service.Tests.Updates;

/// <summary>The app here is a copy of Windows' ping, under a name that no other program has.</summary>
public sealed class TrayAppTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "tinyfancontrol-tests", Guid.NewGuid().ToString("N"));
    private readonly string name = $"tinyfancontrol-{Guid.NewGuid():N}.exe";
    private readonly List<Process> started = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string AppPath => Path.Combine(folder, "App", name);

    public void Dispose()
    {
        foreach (var process in started)
        {
            process.Kill();
            process.WaitForExit();
            process.Dispose();
        }

        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public async Task EndsTheInstalledAppWhenItDoesNotCloseAndNothingElse()
    {
        var installed = Start(AppPath);
        var elsewhere = Start(Path.Combine(folder, "Elsewhere", name));

        await CreateTrayApp().CloseAsync(Token);

        Assert.True(installed.HasExited);
        Assert.False(elsewhere.HasExited);
    }

    [Fact]
    public async Task LetsTheAppCloseItself()
    {
        var app = Start(AppPath, pings: 2);

        await CreateTrayApp(TimeSpan.FromMinutes(1)).CloseAsync(Token);

        Assert.Equal(0, app.ExitCode); // a killed one has -1
    }

    [Fact]
    public async Task DoesNotWaitForAnAppThatIsNotOpen()
    {
        Directory.CreateDirectory(folder);
        var trayApp = CreateTrayApp(TimeSpan.FromMinutes(1));

        await trayApp.CloseAsync(Token).WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.Empty(trayApp.GetUsers());
    }

    [Fact]
    public void KnowsItsUsers()
    {
        Start(AppPath);
        Start(AppPath);

        Assert.Equal([CurrentUser], CreateTrayApp().GetUsers());
    }

    [Fact]
    public void IsOpenedAgainAsTheUserAndWithoutTheirAdministratorRights()
    {
        Directory.CreateDirectory(folder);

        var task = CreateTrayApp().TaskFor(CurrentUser, new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

        Assert.Equal(CurrentUser, Value("UserId"));
        Assert.Equal("InteractiveToken", Value("LogonType"));
        Assert.Equal("LeastPrivilege", Value("RunLevel"));
        Assert.Equal((AppPath, "--tray"), (Value("Command"), Value("Arguments")));
        Assert.Equal("2026-01-01T12:05:00Z", Value("EndBoundary"));

        string Value(string element) => task.Descendants().Single(descendant => descendant.Name.LocalName == element).Value;
    }

    private static string CurrentUser
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User!.Value;
        }
    }

    private TrayApp CreateTrayApp(TimeSpan? patience = null) =>
        new(AppPath, Path.Combine(folder, "task.xml"), NullLogger<TrayApp>.Instance) { Patience = patience ?? TimeSpan.FromMilliseconds(50) };

    private Process Start(string path, int pings = 100)
    {
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), path);
        }

        var process = Process.Start(new ProcessStartInfo(path, ["-n", $"{pings}", "127.0.0.1"]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        started.Add(process);
        return process;
    }
}
