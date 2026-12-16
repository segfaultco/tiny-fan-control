using TinyFanControl.Ipc;
using TinyFanControl.Service.Updates;
using TinyFanControl.Update;
using TinyFanControl.Update.Tests;
using Xunit;

namespace TinyFanControl.Service.Tests.Updates;

public sealed class UpdateWorkerTests
{
    [Fact]
    public void PhasesKeepTheirValuesForClients() =>
        Assert.Equal(
            Enum.GetValues<UpdatePhase>().Select(phase => ($"{phase}", (int)phase)),
            Enum.GetValues<UpdatePhaseDto>().Select(phase => ($"{phase}", (int)phase)));

    [Fact]
    public async Task RunsTheEngineUntilTheServiceStops()
    {
        var world = new FakeUpdates();
        using var worker = new UpdateWorker(world.CreateEngine("1.2.0"));
        await worker.StartAsync(TestContext.Current.CancellationToken);

        worker.Handle(new CheckForUpdatesMessage());
        while (worker.Status.Phase is not UpdatePhaseDto.Idle)
            await Task.Delay(1, TestContext.Current.CancellationToken);

        await worker.StopAsync(TestContext.Current.CancellationToken);
        Assert.Equal(("1.2.0", "1.3.0", null), (worker.Status.CurrentVersion, worker.Status.AvailableVersion, worker.Status.CheckError));
        Assert.Equal(world.Time.GetUtcNow(), worker.Status.LastChecked);
    }
}
