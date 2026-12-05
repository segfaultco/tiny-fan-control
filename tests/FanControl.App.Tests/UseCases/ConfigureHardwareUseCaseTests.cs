using FanControl.App.UseCases;
using FanControl.Core.Models;
using Xunit;

namespace FanControl.App.Tests.UseCases;

public sealed class ConfigureHardwareUseCaseTests
{
    [Fact]
    public async Task ExecuteAsync_InfersControllerOnlyForUnassignedFans()
    {
        var gpuController = new FanController("/gpu/control/1")
        {
            UpdateSpeedHandler = (_, _) => Task.CompletedTask
        };
        var sysController = new FanController("/sys/control/2")
        {
            UpdateSpeedHandler = (_, _) => Task.CompletedTask
        };
        var cpuController = new FanController("/cpu/control/3")
        {
            UpdateSpeedHandler = (_, _) => Task.CompletedTask
        };

        var gpuFan = new FanDevice("/gpu/fan/1") { FanController = gpuController };
        var sysFan = new FanDevice("/sys/fan/2") { FanController = null };
        var cpuFan = new FanDevice("/cpu/fan/3") { FanController = null };

        var useCase = new ConfigureHardwareUseCase();

        var output = await useCase.ExecuteAsync(new ConfigureHardwareInput(
                        [gpuFan, sysFan, cpuFan],
                        [gpuController, sysController, cpuController]), TestContext.Current.CancellationToken);

        var configuredGpuFan = Assert.Single(output.Fans, fan => fan.Id == "/gpu/fan/1");
        var configuredSysFan = Assert.Single(output.Fans, fan => fan.Id == "/sys/fan/2");
        var configuredCpuFan = Assert.Single(output.Fans, fan => fan.Id == "/cpu/fan/3");

        Assert.Equal("/gpu/control/1", configuredGpuFan.FanController?.Id);
        Assert.Equal("/sys/control/2", configuredSysFan.FanController?.Id);
        Assert.Equal("/cpu/control/3", configuredCpuFan.FanController?.Id);
    }

    [Fact]
    public async Task ExecuteAsync_DoesNotOverridePreassignedController()
    {
        var inferredController = new FanController("/gpu/control/1")
        {
            UpdateSpeedHandler = (_, _) => Task.CompletedTask
        };
        var assignedController = new FanController("/other/control/9")
        {
            UpdateSpeedHandler = (_, _) => Task.CompletedTask
        };
        var fan = new FanDevice("/gpu/fan/1") { FanController = assignedController };

        var useCase = new ConfigureHardwareUseCase();

        var output = await useCase.ExecuteAsync(new ConfigureHardwareInput(
            [fan],
            [inferredController, assignedController]), TestContext.Current.CancellationToken);

        var configuredFan = Assert.Single(output.Fans);
        Assert.Equal("/other/control/9", configuredFan.FanController?.Id);
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenCancellationAlreadyRequested()
    {
        var useCase = new ConfigureHardwareUseCase();
        using var cancellationSource = new CancellationTokenSource();
        await cancellationSource.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => useCase.ExecuteAsync(
                        new ConfigureHardwareInput(
                            [],
                            []),
                        cancellationSource.Token));
    }
}
