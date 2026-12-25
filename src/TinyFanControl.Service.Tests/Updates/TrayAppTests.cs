using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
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
    public void FindsAnAppThatHasOnlyJustStarted()
    {
        StartSuspended(AppPath);

        Assert.Equal([CurrentUser], CreateTrayApp().GetUsers());
    }

    [Theory]
    [InlineData("S-1-5-21-1004336348-1177238915-682003330-1001", true)] // on this PC, or in a domain
    [InlineData("S-1-12-1-1234567890-1234567891-1234567892-1234567893", true)] // in Microsoft Entra ID
    [InlineData("S-1-5-18", false)] // SYSTEM
    [InlineData("S-1-5-19", false)] // LOCAL SERVICE
    [InlineData("S-1-5-80-1-2-3-4-5", false)] // a service's own account
    public void IsOpenedAgainOnlyForPeople(string user, bool isPerson)
    {
        Directory.CreateDirectory(folder);

        Assert.Equal(isPerson, TrayApp.IsPerson(new SecurityIdentifier(user)));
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

    private static void CopyPing(string path)
    {
        if (File.Exists(path))
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), path);
    }

    private Process Start(string path, int pings = 100)
    {
        CopyPing(path);

        var process = Process.Start(new ProcessStartInfo(path, ["-n", $"{pings}", "127.0.0.1"]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        started.Add(process);
        return process;
    }

    /// <summary>Starts it without letting it run, so it stays as every process is at first: with none of its modules loaded.</summary>
    private void StartSuspended(string path)
    {
        const uint createSuspended = 0x4, createNoWindow = 0x08000000;
        CopyPing(path);

        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
        if (!CreateProcess(path, 0, 0, 0, false, createSuspended | createNoWindow, 0, null, in startup, out var process))
            throw new Win32Exception();

        started.Add(Process.GetProcessById(process.ProcessId));
        CloseHandle(process.Thread);
        CloseHandle(process.Process);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcess(
        string application, nint commandLine, nint processAttributes, nint threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint flags, nint environment, string? directory, in StartupInfo startup, out ProcessInformation process);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short ShowWindow, Reserved2Size;
        public nint Reserved2, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process, Thread;
        public int ProcessId, ThreadId;
    }
}
