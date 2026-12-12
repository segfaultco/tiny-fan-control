using Xunit;

namespace FanControl.Update.Tests;

public sealed class UpdateEngineTests : IAsyncDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly FakeUpdates world = new();
    private CancellationTokenSource stopping = new();
    private Task running = Task.CompletedTask;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync() => await StopAsync();

    [Fact]
    public async Task OffersANewerRelease()
    {
        var engine = Start();

        await CheckAsync(engine);

        Assert.Equal(new Version(1, 3, 0), engine.Status.Available);
        Assert.Equal(world.Time.GetUtcNow(), engine.Status.LastChecked);
        Assert.Equal(["check"], world.Events); // nothing is downloaded until a user asks
    }

    [Theory]
    [InlineData("1.2.0")]
    [InlineData("1.1.9")]
    [InlineData("0.9.0")]
    public async Task RefusesAReleaseThatIsNotNewer(string latest)
    {
        world.Latest = latest;
        var engine = Start();

        await CheckAsync(engine);
        Assert.Null(engine.Status.Available);
        Assert.Null(engine.Status.CheckError);

        await InstallAsync(engine);
        Assert.Equal("There is no newer version to install.", engine.Status.InstallError);
        Assert.Equal(["check", "check"], world.Events);
    }

    [Fact]
    public async Task OffersNoReleaseWithoutAPackageForThisKindOfPc()
    {
        world.GetLatest = () => Task.FromResult(world.Key.SignRelease("1.3.0", "win-arm64"));
        var engine = Start();

        await CheckAsync(engine);

        Assert.Null(engine.Status.Available);
    }

    [Fact]
    public async Task StopsOfferingAReleaseThatWasWithdrawn()
    {
        var engine = Start();
        await CheckAsync(engine);

        world.Latest = "1.2.0";
        await CheckAsync(engine);

        Assert.Null(engine.Status.Available);
    }

    [Fact]
    public async Task RefusesAReleaseSignedByAnUnknownKey()
    {
        world.GetLatest = () => Task.FromResult(new SigningKey().SignRelease("1.3.0"));
        var engine = Start();

        await CheckAsync(engine);
        Assert.Null(engine.Status.Available);
        Assert.Contains("isn't signed", engine.Status.CheckError);

        await InstallAsync(engine);
        Assert.Contains("isn't signed", engine.Status.InstallError);
        Assert.Equal(["check", "check"], world.Events);
    }

    [Fact]
    public async Task RecoversFromACheckThatFails()
    {
        var works = world.GetLatest;
        world.GetLatest = () => throw new IOException("There is no network.");
        var engine = Start();

        await CheckAsync(engine);
        Assert.Equal(("There is no network.", null), (engine.Status.CheckError, engine.Status.LastChecked));

        world.GetLatest = works;
        await CheckAsync(engine);
        Assert.Null(engine.Status.CheckError);
        Assert.Equal(new Version(1, 3, 0), engine.Status.Available);
    }

    /// <summary>How an HttpClient's timeout shows, which isn't the service stopping.</summary>
    [Fact]
    public async Task RecoversFromACheckThatTimesOut()
    {
        world.GetLatest = () => Task.FromException<SignedManifest>(new TaskCanceledException());
        var engine = Start();

        await CheckAsync(engine);

        Assert.Equal("It took too long.", engine.Status.CheckError);
        Assert.False(running.IsCompleted);
    }

    [Fact]
    public async Task IgnoresRequestsWhileBusy()
    {
        var answer = new TaskCompletionSource<SignedManifest>();
        world.GetLatest = () => answer.Task;
        var engine = Start();

        engine.RequestCheck();
        Assert.Equal(UpdatePhase.Checking, engine.Status.Phase); // already in the answer to whoever asked
        engine.RequestCheck();
        engine.RequestInstall();
        world.Time.Advance(UpdateEngine.FirstCheck);
        answer.SetResult(world.Key.SignRelease("1.3.0"));
        await UntilIdleAsync(engine);

        await CheckAsync(engine);
        Assert.Equal(["check", "check"], world.Events);
    }

    [Fact]
    public async Task ChecksSomeMinutesAfterItStartsAndThenTwiceADay()
    {
        var engine = Start();
        Assert.Empty(world.Events);

        world.Time.Advance(UpdateEngine.FirstCheck);
        await UntilIdleAsync(engine);
        Assert.Equal(["check"], world.Events);

        world.Time.Advance(UpdateEngine.CheckInterval);
        await UntilIdleAsync(engine);
        Assert.Equal(["check", "check"], world.Events);
    }

    [Fact]
    public async Task ChecksOnlyWhenAskedToWithAutomaticChecksOff()
    {
        var engine = Start();

        engine.SetAutomaticChecks(false);
        world.Time.Advance(UpdateEngine.FirstCheck);
        world.Time.Advance(UpdateEngine.CheckInterval);

        Assert.Equal(UpdatePhase.Idle, engine.Status.Phase); // a check starts at once
        Assert.Equal(["save"], world.Events);

        await CheckAsync(engine);
        Assert.Equal(new Version(1, 3, 0), engine.Status.Available);

        engine.SetAutomaticChecks(true);
        world.Time.Advance(UpdateEngine.CheckInterval);
        await UntilIdleAsync(engine);
        Assert.Equal(["save", "check", "save", "check"], world.Events);
    }

    [Fact]
    public async Task RemembersThatAutomaticChecksAreOff()
    {
        var engine = Start();
        engine.SetAutomaticChecks(false);
        await InstallUntilStoppedAsync(engine); // and an install doesn't forget it

        engine = Start("1.3.0");
        await UntilIdleAsync(engine);

        Assert.False(engine.Status.AutomaticChecks);
        Assert.False(world.Saved.AutomaticChecks);
    }

    [Fact]
    public void TellsWhoeverTurnsAutomaticChecksOffThatItCouldNotBeSaved()
    {
        world.SaveFailure = new IOException("The disk is full.");
        var engine = Start();

        Assert.Throws<IOException>(() => engine.SetAutomaticChecks(false));
        Assert.True(engine.Status.AutomaticChecks);
    }

    [Fact]
    public async Task InstallsWhenAskedTo()
    {
        var engine = Start();

        await InstallUntilStoppedAsync(engine);

        Assert.Equal(
            ["check", "download https://example.com/FanControl-1.3.0-x64.msi", "save 1.3.0", "close", "install the package"],
            world.Events);
        Assert.Equal(UpdatePhase.Installing, engine.Status.Phase);

        // What the next start of the service needs.
        Assert.Equal((new Version(1, 3, 0), "ana,ben"), (world.Saved.Target, string.Join(",", world.Saved.ReopenFor!)));
    }

    [Fact]
    public async Task InstallsTheLatestReleaseEvenIfTheOfferHasChanged()
    {
        var engine = Start();
        await CheckAsync(engine);
        Assert.Equal(new Version(1, 3, 0), engine.Status.Available);

        world.Latest = "1.4.0";
        await InstallUntilStoppedAsync(engine);

        Assert.Equal(new Version(1, 4, 0), world.Saved.Target);
        Assert.Contains("download https://example.com/FanControl-1.4.0-x64.msi", world.Events);
    }

    [Fact]
    public async Task ShowsHowFarTheDownloadIs()
    {
        var rest = new TaskCompletionSource();
        world.Download = () => rest.Task;
        var engine = Start();

        engine.RequestInstall();
        await UntilAsync(() => engine.Status.Percent == 40);
        Assert.Equal(UpdatePhase.Downloading, engine.Status.Phase);

        rest.SetException(new InvalidDataException("The downloaded update isn't what was released."));
        await UntilIdleAsync(engine);
        Assert.Equal("The downloaded update isn't what was released.", engine.Status.InstallError);
        Assert.Null(engine.Status.CheckError);
        Assert.Null(world.Saved.Target);
        Assert.DoesNotContain("close", world.Events);
    }

    [Theory]
    [InlineData(1603, "Windows Installer couldn't install version 1.3.0 (error 1603).", null)]
    [InlineData(1618, "Windows is installing something else. Try again when it is done.", null)]
    [InlineData(3010, "Restart Windows to finish installing version 1.3.0.", "1.3.0")]
    [InlineData(1641, "Restart Windows to finish installing version 1.3.0.", "1.3.0")]
    [InlineData(0, "Restart Windows to finish installing version 1.3.0.", "1.3.0")]
    public async Task SaysWhyAnInstallEndedWithoutStoppingTheService(int exitCode, string reason, string? target)
    {
        world.Install = _ => Task.FromResult(exitCode);
        var engine = Start();

        await InstallAsync(engine);

        Assert.Equal(reason, engine.Status.InstallError);
        Assert.Equal((target, null), (world.Saved.Target?.ToString(), world.Saved.ReopenFor));
        Assert.Equal([$"save {target}".Trim(), "delete", "reopen ana,ben"], world.Events[^3..]);

        world.Download = () => Task.Delay(Timeout.Infinite, stopping.Token);
        engine.RequestInstall(); // again
        Assert.Null(engine.Status.InstallError);
    }

    [Fact]
    public async Task ReopensTheAppEvenIfClearingTheInstallStateFails()
    {
        world.Install = _ =>
        {
            world.SaveFailure = new IOException("The disk is full.");
            return Task.FromResult(1603);
        };
        var engine = Start();

        await InstallAsync(engine);

        Assert.Equal("The disk is full.", engine.Status.InstallError);
        Assert.Equal(["delete", "reopen ana,ben"], world.Events[^2..]);
    }

    [Fact]
    public async Task TheAppIsOpenedAgainWhenTheInstallDoesNotStart()
    {
        world.Install = _ => throw new IOException("There is no msiexec.exe.");
        var engine = Start();

        await InstallAsync(engine);

        Assert.Equal("There is no msiexec.exe.", engine.Status.InstallError);
        Assert.Null(world.Saved.Target);
        Assert.Equal("reopen ana,ben", world.Events[^1]);
    }

    /// <summary>The app closes itself when it sees that phase.</summary>
    [Fact]
    public async Task TheAppIsNotOpenedAgainDuringTheInstallingPhase()
    {
        UpdatePhase? seen = null;
        var engine = Start();
        world.Install = _ => Task.FromResult(1603);
        world.Reopening = () => seen = engine.Status.Phase;

        await InstallAsync(engine);

        Assert.Equal(UpdatePhase.Finishing, seen);
    }

    [Fact]
    public async Task ReportsAnUpdateThatWorked()
    {
        await InstallUntilStoppedAsync(Start());
        var idle = new TaskCompletionSource();
        world.WaitUntilIdle = _ => idle.Task;

        var engine = Start("1.3.0");

        // Not yet: Windows Installer can still fail, and put the old version back.
        Assert.Equal((UpdatePhase.Finishing, false), (engine.Status.Phase, engine.Status.JustUpdated));
        Assert.DoesNotContain("reopen ana,ben", world.Events);

        idle.SetResult();
        await UntilIdleAsync(engine);
        Assert.Equal((true, null), (engine.Status.JustUpdated, engine.Status.InstallError));
        Assert.Equal(["save", "delete", "reopen ana,ben"], world.Events[^3..]);
        Assert.Equal(new UpdateState(), world.Saved);
    }

    [Fact]
    public async Task ReportsAnUpdateThatWasRolledBack()
    {
        await InstallUntilStoppedAsync(Start());

        var engine = Start();
        await UntilIdleAsync(engine);

        Assert.False(engine.Status.JustUpdated);
        Assert.Equal("Version 1.3.0 wasn't installed. Fan Control is still on version 1.2.0.", engine.Status.InstallError);
        Assert.Equal("reopen ana,ben", world.Events[^1]);
        Assert.Equal(new UpdateState(), world.Saved);

        // The next check doesn't hide it, and the user can try again.
        await CheckAsync(engine);
        Assert.NotNull(engine.Status.InstallError);
        await InstallUntilStoppedAsync(engine);
        Assert.Equal(new Version(1, 3, 0), world.Saved.Target);
    }

    [Fact]
    public async Task DoesNotWaitForeverForAnInstallToEnd()
    {
        world.Saved = new UpdateState(Target: new Version(1, 3, 0));
        world.WaitUntilIdle = token => Task.Delay(Timeout.Infinite, token);
        var engine = Start("1.3.0");

        engine.RequestCheck(); // busy
        world.Time.Advance(UpdateEngine.InstallPatience);
        await UntilIdleAsync(engine);

        Assert.True(engine.Status.JustUpdated);
        Assert.Equal(["save", "delete", "reopen"], world.Events);
    }

    [Fact]
    public async Task GoesOnAfterAnInstallItCouldNotFinish()
    {
        world.Saved = new UpdateState(Target: new Version(1, 3, 0));
        world.SaveFailure = new IOException("The disk is full.");
        var engine = Start("1.3.0");
        await UntilIdleAsync(engine);
        Assert.Equal("The disk is full.", engine.Status.InstallError);

        await CheckAsync(engine);

        Assert.NotNull(engine.Status.LastChecked);
    }

    /// <summary>Starts an engine as a starting service does.</summary>
    private UpdateEngine Start(string installed = "1.2.0")
    {
        var engine = world.CreateEngine(installed);
        running = engine.RunAsync(stopping.Token);
        return engine;
    }

    private async Task StopAsync()
    {
        await stopping.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    /// <summary>Installs the latest release, which stops the service.</summary>
    private async Task InstallUntilStoppedAsync(UpdateEngine engine)
    {
        engine.RequestInstall();
        await UntilAsync(() => world.Events is [.., "install the package"]);
        await StopAsync();
        stopping = new CancellationTokenSource();
    }

    private static Task CheckAsync(UpdateEngine engine)
    {
        engine.RequestCheck();
        return UntilIdleAsync(engine);
    }

    private static Task InstallAsync(UpdateEngine engine)
    {
        engine.RequestInstall();
        return UntilIdleAsync(engine);
    }

    private static Task UntilIdleAsync(UpdateEngine engine) => UntilAsync(() => engine.Status.Phase is UpdatePhase.Idle);

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Token);
        patience.CancelAfter(Patience);
        while (!condition())
            await Task.Delay(1, patience.Token);
    }
}
