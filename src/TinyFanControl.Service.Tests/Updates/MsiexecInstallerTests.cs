using TinyFanControl.Service.Updates;
using Xunit;

namespace TinyFanControl.Service.Tests.Updates;

public sealed class MsiexecInstallerTests
{
    private readonly MsiexecInstaller installer = new(@"C:\Program Files\TinyFanControl\Data\update.log") { MutexName = $"tinyfancontrol-tests-{Guid.NewGuid():N}" };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void RunsWindowsOwnMsiexecWithoutAnyoneSeeingIt()
    {
        var start = installer.StartInfo(@"C:\Program Files\TinyFanControl\Data\update.msi");

        Assert.Equal(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), start.FileName);
        Assert.False(start.UseShellExecute);
        Assert.Equal(
            ["/i", @"C:\Program Files\TinyFanControl\Data\update.msi", "/qn", "/norestart", "/l*v", @"C:\Program Files\TinyFanControl\Data\update.log"],
            start.ArgumentList);
    }

    [Fact]
    public async Task IsIdleWhileNothingOwnsTheMutex()
    {
        await installer.WaitUntilIdleAsync(Token); // which isn't there

        using var mutex = new Mutex(initiallyOwned: false, installer.MutexName);
        await installer.WaitUntilIdleAsync(Token);

        Assert.True(mutex.WaitOne(0)); // the installer doesn't keep it
        mutex.ReleaseMutex();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaitsForWhoeverOwnsTheMutex(bool abandon)
    {
        using var done = new ManualResetEventSlim();
        using var mutex = new Mutex(initiallyOwned: false, installer.MutexName);
        var owner = StartOwner(mutex, done, abandon);

        var idle = installer.WaitUntilIdleAsync(Token);
        await Task.Delay(200, Token);
        Assert.False(idle.IsCompleted);

        done.Set();
        owner.Join();
        await idle.WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.True(await Task.Run(() => mutex.WaitOne(0), Token)); // and it isn't kept
    }

    [Fact]
    public async Task StopsWaitingWhenTheServiceStops()
    {
        using var mutex = new Mutex(initiallyOwned: false, installer.MutexName);
        using var done = new ManualResetEventSlim();
        var owner = StartOwner(mutex, done, abandon: false);
        using var stopping = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installer.WaitUntilIdleAsync(stopping.Token));

        done.Set();
        owner.Join();
    }

    /// <summary>Starts a thread that owns <paramref name="mutex"/> until <paramref name="done"/>, and waits until it does.</summary>
    private static Thread StartOwner(Mutex mutex, ManualResetEventSlim done, bool abandon)
    {
        using var owned = new ManualResetEventSlim();
        var owner = new Thread(() =>
        {
            mutex.WaitOne();
            owned.Set();
            done.Wait();
            if (!abandon)
                mutex.ReleaseMutex();
        });
        owner.Start();
        owned.Wait(Token);
        return owner;
    }
}
