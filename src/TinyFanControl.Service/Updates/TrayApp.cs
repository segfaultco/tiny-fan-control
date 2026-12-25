using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32.SafeHandles;
using TinyFanControl.Update;

namespace TinyFanControl.Service.Updates;

/// <summary>The app in every session. Its users are known by their SIDs.</summary>
/// <param name="exePath">The installed app. One that runs from elsewhere is none of this service's business.</param>
/// <param name="taskPath">Where a task is written for Task Scheduler to read: a place where only administrators can write.</param>
internal sealed class TrayApp(string exePath, string taskPath, ILogger<TrayApp> logger) : ITrayApp
{
    private const uint TokenQuery = 0x0008;

    /// <summary>How long a task that was already started stays in Task Scheduler, which then removes it.</summary>
    private static readonly TimeSpan TaskLifetime = TimeSpan.FromMinutes(5);

    /// <summary>The app asks the service how things are every 2 seconds while its window is open.</summary>
    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(5);

    public IReadOnlyList<string> GetUsers() => FindOpen().Select(UserOf).OfType<string>().Distinct().ToArray();

    public async Task CloseAsync(CancellationToken cancellationToken)
    {
        var open = FindOpen();
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(Patience);
        try
        {
            await Task.WhenAll(open.Select(app => app.WaitForExitAsync(patience.Token))).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            foreach (var app in open)
                app.Kill();

            // Its files can be replaced once it is gone.
            await Task.WhenAll(open.Select(app => app.WaitForExitAsync(cancellationToken))).ConfigureAwait(false);
        }
    }

    /// <remarks>
    /// Through Task Scheduler, which starts it as the user, in their session and without administrator rights. What this
    /// service starts itself runs as SYSTEM, where nobody can see it.
    /// </remarks>
    public async Task ReopenAsync(IReadOnlyList<string> users, CancellationToken cancellationToken)
    {
        foreach (var user in users)
        {
            // Any user may create tasks, and one that already had the name would be theirs to change. Nobody can guess this one.
            var name = $"TinyFanControl {Guid.NewGuid():N}";
            TaskFor(user, DateTimeOffset.UtcNow).Save(taskPath);

            if (await RunAsync("/create", "/tn", name, "/xml", taskPath).ConfigureAwait(false) != 0
                || await RunAsync("/run", "/tn", name).ConfigureAwait(false) != 0)
            {
                logger.LogWarning("Task Scheduler couldn't open the app again after the update.");
            }
        }

        File.Delete(taskPath);

        async Task<int> RunAsync(params string[] arguments)
        {
            using var schtasks = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments) { CreateNoWindow = true })!;
            await schtasks.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return schtasks.ExitCode;
        }
    }

    /// <summary>A task that opens the app for <paramref name="user"/>, if they are signed in.</summary>
    /// <remarks>
    /// Its trigger never fires, and is there to end: Task Scheduler removes a task whose trigger has. Without the other
    /// settings, it wouldn't start the app on battery power, would run it at a low priority, and would end it after three days.
    /// </remarks>
    internal XDocument TaskFor(string user, DateTimeOffset now)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        return new XDocument(
            new XDeclaration("1.0", Encoding.Unicode.WebName, null),
            new XElement(ns + "Task",
                new XAttribute("version", "1.2"),
                new XElement(ns + "Triggers",
                    new XElement(ns + "TimeTrigger",
                        new XElement(ns + "StartBoundary", Boundary(now - TaskLifetime)),
                        new XElement(ns + "EndBoundary", Boundary(now + TaskLifetime)))),
                new XElement(ns + "Principals",
                    new XElement(ns + "Principal",
                        new XAttribute("id", "User"),
                        new XElement(ns + "UserId", user),
                        new XElement(ns + "LogonType", "InteractiveToken"),
                        new XElement(ns + "RunLevel", "LeastPrivilege"))),
                new XElement(ns + "Settings",
                    new XElement(ns + "DisallowStartIfOnBatteries", false),
                    new XElement(ns + "StopIfGoingOnBatteries", false),
                    new XElement(ns + "ExecutionTimeLimit", "PT0S"),
                    new XElement(ns + "Priority", 5),
                    new XElement(ns + "DeleteExpiredTaskAfter", "PT0S")),
                new XElement(ns + "Actions",
                    new XAttribute("Context", "User"),
                    new XElement(ns + "Exec",
                        new XElement(ns + "Command", exePath),
                        new XElement(ns + "Arguments", "--tray")))));

        static string Boundary(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
    }

    private Process[] FindOpen() => Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exePath)).Where(IsInstalled).ToArray();

    /// <summary>Whether it is the installed app, and not another program by that name.</summary>
    private bool IsInstalled(Process app)
    {
        try
        {
            // Taking its handle also keeps Windows from giving its id to another process. Its main module has the path too,
            // but not until the process has loaded, and an app that has only just started must be found as well.
            var path = new char[short.MaxValue];
            var length = path.Length;
            return QueryFullProcessImageName(app.SafeHandle, 0, path, ref length)
                && path.AsSpan(0, length).Equals(exePath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return false; // it has just ended
        }
    }

    /// <summary>The user it runs as, or null when that isn't a person, e.g. SYSTEM: for those it isn't opened again.</summary>
    private static string? UserOf(Process app)
    {
        if (!OpenProcessToken(app.SafeHandle, TokenQuery, out var token))
            return null;

        using (token)
        using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
            return identity.User is { } user && IsPerson(user) ? user.Value : null;
    }

    /// <remarks>Windows calls only S-1-5-21 an account's SID. Users of Microsoft Entra ID, a work or school account, have S-1-12-1.</remarks>
    internal static bool IsPerson(SecurityIdentifier user) =>
        user.IsAccountSid() || user.Value.StartsWith("S-1-12-1-", StringComparison.Ordinal);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, [Out] char[] path, ref int length);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
}
