using System.Runtime.Versioning;
using System.ServiceProcess;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace TinyFanControl.Service.Tests;

[SupportedOSPlatform("windows")]
public sealed class PowerEventsTests
{
    [Fact]
    public async Task HandleAsync_ReleasesTheFansOnSuspend()
    {
        var app = new FakeTinyFanControlApp();

        await new PowerEvents(app, NullLogger<PowerEvents>.Instance).HandleAsync(PowerBroadcastStatus.Suspend);

        Assert.Equal(1, app.SuspendCallCount);
        Assert.Equal(0, app.ResumeCallCount);
    }

    [Fact]
    public async Task HandleAsync_TakesTheFansBackOnTheAutomaticResume()
    {
        var app = new FakeTinyFanControlApp();

        await new PowerEvents(app, NullLogger<PowerEvents>.Instance).HandleAsync(PowerBroadcastStatus.ResumeAutomatic);

        Assert.Equal(1, app.ResumeCallCount);
        Assert.Equal(0, app.SuspendCallCount);
    }

    [Theory]
    [InlineData(PowerBroadcastStatus.ResumeSuspend)]
    [InlineData(PowerBroadcastStatus.PowerStatusChange)]
    [InlineData(PowerBroadcastStatus.BatteryLow)]
    public async Task HandleAsync_IgnoresOtherEvents(PowerBroadcastStatus status)
    {
        var app = new FakeTinyFanControlApp();

        await new PowerEvents(app, NullLogger<PowerEvents>.Instance).HandleAsync(status);

        Assert.Equal(0, app.SuspendCallCount);
        Assert.Equal(0, app.ResumeCallCount);
    }

    [Fact]
    public async Task HandleAsync_SwallowsAFailedResume()
    {
        var app = new FakeTinyFanControlApp { CurvesFail = true };

        await new PowerEvents(app, NullLogger<PowerEvents>.Instance).HandleAsync(PowerBroadcastStatus.ResumeAutomatic);

        Assert.Equal(1, app.ResumeCallCount);
    }
}
