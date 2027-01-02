using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using TinyFanControl.Ipc;
using TinyFanControl.WinUI3.Models;

namespace TinyFanControl.WinUI3.Services;

/// <summary>What Windows knows about the service, and what it can do for one that doesn't answer.</summary>
public interface IServiceHost
{
    /// <summary>Finds out why the service doesn't answer. From any thread.</summary>
    /// <param name="failure">What asking it ran into, or null while it may still answer.</param>
    ServiceProblem Diagnose(Exception? failure);

    /// <summary>Starts the service, after Windows has asked for an administrator.</summary>
    /// <returns>Whether Windows started it.</returns>
    /// <exception cref="OperationCanceledException">The user declined.</exception>
    /// <exception cref="Win32Exception">Windows couldn't even ask.</exception>
    Task<bool> StartAsync();

    /// <summary>Stops the service and starts it again; otherwise as <see cref="StartAsync"/>.</summary>
    Task<bool> RestartAsync();
}

/// <summary>The installed service, through Windows' service manager.</summary>
internal sealed partial class WindowsServiceHost : IServiceHost
{
    private const string ServiceName = "TinyFanControlService";

    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryConfig = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceDisabled = 4;
    private const uint ServiceStopped = 1;
    private const uint ServiceStartPending = 2;
    private const uint ServiceRunning = 4;
    private const int ErrorServiceDoesNotExist = 1060;
    private const int ErrorCancelled = 1223;

    /// <summary>The most that QueryServiceConfig ever returns.</summary>
    private const int MaxConfigSize = 8 * 1024;

    public ServiceProblem Diagnose(Exception? failure) => failure switch
    {
        DaemonException { InnerException: ProtocolMismatchException } => ServiceProblem.VersionMismatch,

        // Something else has the service's pipe, so how the service is says nothing.
        DaemonException { InnerException: UnauthorizedAccessException } => ServiceProblem.Unknown,
        _ => AskWindows(),
    };

    public Task<bool> StartAsync() => RunElevatedAsync("net.exe", $"start {ServiceName}");

    // One prompt for both. The exit code is the start's: a service that wouldn't stop can't be started either. With net's
    // whole path, as cmd would first look for it in the current folder, and run what it finds there as an administrator.
    public Task<bool> RestartAsync()
    {
        var net = Path.Combine(Environment.SystemDirectory, "net.exe");
        return RunElevatedAsync("cmd.exe", $"/d /c {net} stop {ServiceName} /y & {net} start {ServiceName}");
    }

    private static async Task<bool> RunElevatedAsync(string program, string arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, program), arguments)
        {
            UseShellExecute = true, // what "runas" needs
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };

        try
        {
            // The prompt holds up the call until it is answered.
            using var process = await Task.Run(() => Process.Start(start));
            if (process is null) return false;

            await process.WaitForExitAsync();
            return process.ExitCode == 0;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == ErrorCancelled)
        {
            throw new OperationCanceledException(exception.Message, exception);
        }
    }

    private static ServiceProblem AskWindows()
    {
        using var manager = OpenSCManager(0, 0, ScManagerConnect);
        if (manager.IsInvalid) return ServiceProblem.Unknown;

        using var service = OpenService(manager, ServiceName, ServiceQueryConfig | ServiceQueryStatus);
        if (service.IsInvalid) return Marshal.GetLastPInvokeError() == ErrorServiceDoesNotExist ? ServiceProblem.NotInstalled : ServiceProblem.Unknown;

        if (!QueryServiceStatus(service, out var status)) return ServiceProblem.Unknown;
        return status.CurrentState switch
        {
            ServiceStopped => IsDisabled(service) ? ServiceProblem.Disabled : ServiceProblem.Stopped,
            ServiceStartPending => ServiceProblem.Starting,
            ServiceRunning => ServiceProblem.NotAnswering,
            _ => ServiceProblem.Unknown, // stopping or paused, neither for long
        };
    }

    private static unsafe bool IsDisabled(ServiceHandle service)
    {
        var buffer = stackalloc nuint[MaxConfigSize / sizeof(nuint)];

        // The start type is the second of QUERY_SERVICE_CONFIG's numbers.
        return QueryServiceConfig(service, buffer, MaxConfigSize, out _) && ((uint*)buffer)[1] == ServiceDisabled;
    }

    /// <summary>Of the service manager or of a service.</summary>
    private sealed partial class ServiceHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "OpenSCManagerW", SetLastError = true)]
    private static partial ServiceHandle OpenSCManager(nint machineName, nint databaseName, uint access);

    [LibraryImport("advapi32.dll", EntryPoint = "OpenServiceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial ServiceHandle OpenService(ServiceHandle manager, string name, uint access);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryServiceStatus(ServiceHandle service, out ServiceStatus status);

    [LibraryImport("advapi32.dll", EntryPoint = "QueryServiceConfigW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryServiceConfig(ServiceHandle service, void* config, int size, out int needed);

    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseServiceHandle(nint handle);
}

/// <summary>The demo's made-up service, which never touches the installed one. Starting it makes the demo answer.</summary>
internal sealed class DemoServiceHost(ServiceProblem? problem) : IServiceHost
{
    /// <summary>Why the demo doesn't answer, or null while it does.</summary>
    public ServiceProblem? Problem { get; private set; } = problem;

    public ServiceProblem Diagnose(Exception? failure) => Problem ?? ServiceProblem.Unknown;

    public async Task<bool> StartAsync()
    {
        await Task.Delay(2000);
        Problem = null;
        return true;
    }

    public Task<bool> RestartAsync() => StartAsync();
}
