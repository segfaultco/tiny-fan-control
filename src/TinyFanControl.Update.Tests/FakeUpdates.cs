using System.Collections.Concurrent;

namespace TinyFanControl.Update.Tests;

/// <summary>Everything the engine needs from outside. It keeps what the engine did, in order.</summary>
internal sealed class FakeUpdates : IReleaseSource, IInstaller, ITrayApp, IUpdateStateStore
{
    private readonly ConcurrentQueue<string> events = new();

    public SigningKey Key { get; } = new();

    public ManualTime Time { get; } = new();

    public string[] Events => events.ToArray();

    /// <summary>What was saved last, as an earlier run of the service may have left it.</summary>
    public UpdateState Saved { get; set; } = new();

    /// <summary>The version of the latest release, unless <see cref="GetLatest"/> is replaced.</summary>
    public string Latest { get; set; } = "1.3.0";

    public Func<Task<SignedChecksums>> GetLatest { get; set; }

    public Func<Task> Download { get; set; } = () => Task.CompletedTask;

    public Func<Task> Close { get; set; } = () => Task.CompletedTask;

    /// <summary>Unless replaced, an install that goes on until Windows Installer stops the service.</summary>
    public Func<CancellationToken, Task<int>> Install { get; set; } = async token =>
    {
        await Task.Delay(Timeout.Infinite, token);
        return 0;
    };

    public Func<CancellationToken, Task> WaitUntilIdle { get; set; } = _ => Task.CompletedTask;

    /// <summary>Called when the app is opened again.</summary>
    public Action? Reopening { get; set; }

    public Exception? SaveFailure { get; set; }

    public FakeUpdates() => GetLatest = () => Task.FromResult(Key.SignRelease(Latest));

    public UpdateEngine CreateEngine(string installed = "1.2.0") =>
        new(this, this, this, this, new ReleaseVerifier([Key.Public]), new InstalledProduct(Version.Parse(installed), "x64"), Time);

    Task<SignedChecksums> IReleaseSource.GetLatestAsync(CancellationToken cancellationToken)
    {
        events.Enqueue("check");
        return GetLatest();
    }

    async Task<string> IReleaseSource.DownloadAsync(ReleasePackage package, Action<int> progress, CancellationToken cancellationToken)
    {
        events.Enqueue($"download {package.FileName}");
        progress(40);
        await Download();
        return "the package";
    }

    void IReleaseSource.DeletePackage() => events.Enqueue("delete");

    Task<int> IInstaller.RunAsync(string packagePath, CancellationToken cancellationToken)
    {
        events.Enqueue($"install {packagePath}");
        return Install(cancellationToken);
    }

    Task IInstaller.WaitUntilIdleAsync(CancellationToken cancellationToken) => WaitUntilIdle(cancellationToken);

    IReadOnlyList<string> ITrayApp.GetUsers() => ["ana", "ben"];

    Task ITrayApp.CloseAsync(CancellationToken cancellationToken)
    {
        events.Enqueue("close");
        return Close();
    }

    Task ITrayApp.ReopenAsync(IReadOnlyList<string> users, CancellationToken cancellationToken)
    {
        Reopening?.Invoke();
        events.Enqueue($"reopen {string.Join(",", users)}".Trim());
        return Task.CompletedTask;
    }

    UpdateState IUpdateStateStore.Rehydrate() => Saved;

    void IUpdateStateStore.Persist(UpdateState state)
    {
        if (SaveFailure is not null)
            throw SaveFailure;

        Saved = state;
        events.Enqueue($"save {state.Target}".Trim());
    }
}
