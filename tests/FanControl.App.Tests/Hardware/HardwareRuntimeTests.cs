using FanControl.App.Hardware;
using FanControl.Core.Hardware;
using FanControl.Hardware.Simulation;
using Xunit;

namespace FanControl.App.Tests.Hardware;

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
        Assert.Equal("sim:case", Assert.Single(runtime.FanControllers).Id);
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
    public async Task OpenAsync_ClosesTheSessionsItOpenedWhenALaterBackendFails()
    {
        var opened = new FakeBackend("opened");
        using var runtime = new HardwareRuntime([opened, new FakeBackend("broken", openFailure: new IOException("No driver."))]);

        await Assert.ThrowsAsync<IOException>(() => runtime.OpenAsync(Token));

        Assert.Equal(1, opened.Session!.Disposals);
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
    public async Task ReleaseAllAsync_ReleasesTheOtherSessionsWhenOneFails()
    {
        var broken = new FakeBackend("broken");
        var healthy = new FakeBackend("healthy");
        using var runtime = new HardwareRuntime([broken, healthy]);
        await runtime.OpenAsync(Token);
        broken.Session!.ReleaseFailure = new IOException("The firmware stopped answering.");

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
}
