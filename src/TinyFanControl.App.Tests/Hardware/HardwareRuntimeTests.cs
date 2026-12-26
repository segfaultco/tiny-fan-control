using Microsoft.Extensions.Logging;
using TinyFanControl.App.Hardware;
using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Simulation;
using Xunit;

namespace TinyFanControl.App.Tests.Hardware;

public sealed class HardwareRuntimeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Constructor_RejectsTwoBackendsWithTheSameId()
    {
        Assert.Throws<ArgumentException>(() => new HardwareRuntime([new FakeBackend("vendor"), new FakeBackend("VENDOR")]));
    }

    [Fact]
    public async Task OpenAsync_OpensOnlyBackendsWhoseHardwareIsThere()
    {
        var missing = new FakeBackend("missing", ProbeResult.Unsupported);
        var simulated = new SimulatedBackend([new SimulatedSensor("cpu", 40f)], [new SimulatedFan("case")]);
        using var runtime = new HardwareRuntime([missing, simulated]);

        await runtime.OpenAsync(Token);

        Assert.Null(missing.Session);
        Assert.Equal("sim:case", Assert.Single(runtime.Fans).Id);
        Assert.Equal("sim:cpu", Assert.Single(runtime.TemperatureSensors).Id);
    }

    [Fact]
    public async Task OpenAsync_ReleasesEveryFanOfEverySession()
    {
        var first = new FakeBackend("first");
        var second = new FakeBackend("second");
        using var runtime = new HardwareRuntime([first, second]);

        await runtime.OpenAsync(Token);

        Assert.Equal(1, first.Session!.Releases);
        Assert.Equal(1, second.Session!.Releases);
    }

    [Fact]
    public async Task ReopenAsync_HandsTheFanBackAndOpensTheBackendAgainWithNewDevices()
    {
        var vendor = new FakeBackend("vendor") { OpenFailure = new IOException("No profile.") };
        var other = new FakeBackend("other");
        using var runtime = new HardwareRuntime([vendor, other]);
        await runtime.OpenAsync(Token);
        Assert.Equal(ProbeResult.Failed, runtime.Backends.Single(status => status.Id == "vendor").Probe.Result);
        var otherFan = runtime.Fans.Single();

        vendor.OpenFailure = null;
        await runtime.ReopenAsync("VENDOR", Token);

        Assert.Equal(ProbeResult.Supported, runtime.Backends.Single(status => status.Id == "vendor").Probe.Result);
        Assert.Contains(runtime.Fans, fan => fan.Id == "vendor:fan");
        Assert.Contains(otherFan, runtime.Fans);
        Assert.Equal(1, vendor.Session!.Releases);

        var opened = vendor.Session;
        await opened.FanControllers[0].AcquireAsync(Token);
        await runtime.ReopenAsync("vendor", Token);

        Assert.Equal(2, opened.Releases);
        Assert.Equal(1, opened.Disposals);
        Assert.NotSame(opened, vendor.Session);
        Assert.Equal(1, other.Session!.Releases);
    }

    [Fact]
    public async Task ReopenAsync_ThrowsForABackendThatIsNotRegistered()
    {
        using var runtime = new HardwareRuntime([new FakeBackend("vendor")]);
        await runtime.OpenAsync(Token);

        await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.ReopenAsync("ec", Token));
    }

    [Fact]
    public async Task Describe_TellsHowEachBackendIsDoing()
    {
        var missing = new FakeBackend("missing", ProbeResult.Unsupported);
        var broken = new FakeBackend("broken");
        var healthy = new FakeBackend("healthy");
        using var runtime = new HardwareRuntime([missing, broken, healthy]);
        await runtime.OpenAsync(Token);
        broken.UpdateFailure = new IOException("The driver is gone.");

        var description = runtime.Describe();

        Assert.Contains("== missing: Unsupported. Fake.", description);
        Assert.Contains("The driver is gone.", description);
        Assert.Contains("DutyController healthy:fan: released, fan healthy:fan", description);
        Assert.Contains("The chip of healthy.", description);
    }

    public static TheoryData<Exception?, Exception?> StartFailures => new()
    {
        { new IOException("No driver."), null },
        { null, new IOException("No driver.") },
        { null, new OperationCanceledException("No driver.") }, // the driver's own, not ours
    };

    [Theory]
    [MemberData(nameof(StartFailures))]
    public async Task OpenAsync_GoesOnWithoutABackendThatFails(Exception? probeFailure, Exception? openFailure)
    {
        var broken = new FakeBackend("broken") { ProbeFailure = probeFailure, OpenFailure = openFailure };
        var healthy = new FakeBackend("healthy");
        using var runtime = new HardwareRuntime([broken, healthy]);

        await runtime.OpenAsync(Token);
        await runtime.UpdateAsync(ReadScope.All, Token);

        Assert.Equal(
            [new("broken", BackendProbe.Failed("No driver.")), new("healthy", BackendProbe.Supported("Fake."))],
            runtime.Backends);
        Assert.Equal("healthy:fan", Assert.Single(runtime.Fans).Id);
        Assert.Equal(1, healthy.Session!.Updates);
    }

    [Fact]
    public async Task OpenAsync_StopsWhenItIsCancelled()
    {
        using var cancellation = new CancellationTokenSource();
        var backend = new FakeBackend("only") { Opening = cancellation.Cancel };
        using var runtime = new HardwareRuntime([backend]);

        await Assert.ThrowsAsync<OperationCanceledException>(() => runtime.OpenAsync(cancellation.Token));
    }

    [Fact]
    public async Task UpdateAsync_ReleasesFansThatCouldNotBeReleasedOnOpening()
    {
        var backend = new FakeBackend("only") { ReleaseFailure = new IOException("Busy.") };
        using var runtime = new HardwareRuntime([backend]);
        await runtime.OpenAsync(Token);
        Assert.Equal(ProbeResult.Failed, Assert.Single(runtime.Backends).Probe.Result);

        backend.ReleaseFailure = null;
        await runtime.UpdateAsync(ReadScope.All, Token);
        await runtime.UpdateAsync(ReadScope.All, Token);

        Assert.Equal(1, backend.Session!.Releases);
        Assert.Equal(ProbeResult.Supported, Assert.Single(runtime.Backends).Probe.Result);
    }

    [Fact]
    public async Task UpdateAsync_LeavesABackendWithoutReadingsWhileItFails()
    {
        var broken = new FakeBackend("broken");
        var healthy = new FakeBackend("healthy");
        var logger = new LogRecorder<HardwareRuntime>();
        using var runtime = new HardwareRuntime([broken, healthy], logger);
        await runtime.OpenAsync(Token);
        await runtime.UpdateAsync(ReadScope.All, Token);
        await RefreshAsync(broken.Session!);

        broken.UpdateFailure = new IOException("The firmware stopped answering.");
        await runtime.UpdateAsync(ReadScope.All, Token);
        await runtime.UpdateAsync(ReadScope.All, Token);
        await RefreshAsync(broken.Session!);
        await RefreshAsync(healthy.Session!);

        Assert.Equal(BackendProbe.Failed("The firmware stopped answering."), runtime.Backends.First().Probe);
        Assert.Equal((null, null, null), ReadingsOf(broken.Session!));
        Assert.Equal((1000f, 40f, "healthy:profile/quiet"), ReadingsOf(healthy.Session!));
        Assert.Equal(1, logger.Errors);

        broken.UpdateFailure = null;
        await runtime.UpdateAsync(ReadScope.All, Token);
        await RefreshAsync(broken.Session!);

        Assert.Equal(BackendProbe.Supported("Fake."), runtime.Backends.First().Probe);
        Assert.Equal((1000f, 40f, "broken:profile/quiet"), ReadingsOf(broken.Session!));
    }

    [Fact]
    public async Task UpdateAsync_StopsWhenItIsCancelled()
    {
        var backend = new FakeBackend("only") { UpdateFailure = new OperationCanceledException() };
        using var runtime = new HardwareRuntime([backend]);
        await runtime.OpenAsync(Token);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => runtime.UpdateAsync(ReadScope.All, new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task SelectThermalProfileAsync_SurvivesAFirmwareThatRefuses()
    {
        var backend = new FakeBackend("only") { ProfileFailure = new InvalidOperationException("Refused.") };
        var logger = new LogRecorder<HardwareRuntime>();
        using var runtime = new HardwareRuntime([backend], logger);
        await runtime.OpenAsync(Token);

        await runtime.SelectThermalProfileAsync("only:profile/quiet", Token);

        Assert.Equal(1, logger.Errors);
        Assert.Equal(BackendProbe.Supported("Fake."), Assert.Single(runtime.Backends).Probe);
    }

    [Fact]
    public async Task SelectThermalProfileAsync_StopsWhenItIsCancelled()
    {
        var backend = new FakeBackend("only") { ProfileFailure = new OperationCanceledException() };
        using var runtime = new HardwareRuntime([backend]);
        await runtime.OpenAsync(Token);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => runtime.SelectThermalProfileAsync("only:profile/quiet", new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task UpdateAsync_UpdatesEachSessionOnce()
    {
        var first = new FakeBackend("first");
        var second = new FakeBackend("second");
        using var runtime = new HardwareRuntime([first, second]);
        await runtime.OpenAsync(Token);

        await runtime.UpdateAsync(ReadScope.All, Token);

        Assert.Equal(1, first.Session!.Updates);
        Assert.Equal(1, second.Session!.Updates);
    }

    [Fact]
    public async Task ReleaseAllAsync_ReleasesTheOtherFansWhenOneFails()
    {
        var broken = new FakeBackend("broken");
        var healthy = new FakeBackend("healthy");
        using var runtime = new HardwareRuntime([broken, healthy]);
        await runtime.OpenAsync(Token);
        broken.ReleaseFailure = new IOException("The firmware stopped answering.");

        var exception = await Assert.ThrowsAsync<AggregateException>(() => runtime.ReleaseAllAsync(Token));

        Assert.IsType<IOException>(Assert.Single(exception.InnerExceptions));
        Assert.Equal(2, healthy.Session!.Releases);
    }

    [Fact]
    public async Task Dispose_ClosesEverySessionOnce()
    {
        var backend = new FakeBackend("only");
        var runtime = new HardwareRuntime([backend]);
        await runtime.OpenAsync(Token);

        runtime.Dispose();
        runtime.Dispose();

        Assert.Equal(1, backend.Session!.Disposals);
    }

    private static async Task RefreshAsync(FakeSession session)
    {
        await session.Fans[0].Refresh(Token);
        await session.TemperatureSensors[0].Refresh(Token);
        await session.ThermalProfiles[0].Refresh(Token);
    }

    private static (float? Speed, float? Temperature, string? ProfileId) ReadingsOf(FakeSession session) =>
        (session.Fans[0].CurrentSpeed, session.TemperatureSensors[0].CurrentTemperature, session.ThermalProfiles[0].ActiveProfileId);
}
