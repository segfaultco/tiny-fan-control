using FanControl.App.UseCases;
using FanControl.Core.Abstractions;
using FanControl.Core.Models;
using Xunit;

namespace FanControl.App.Tests.UseCases;

public sealed class EnumerateHardwareUseCaseTests
{
    [Fact]
    public async Task ExecuteAsync_ReturnsEnumeratedHardwareFromFacade()
    {
        var fan = new FanDevice("fan-1")
        {
            FanController = new FanController("control-1")
            {
                UpdateSpeedHandler = (_, _) => Task.CompletedTask
            }
        };
        var controller = new FanController("control-1")
        {
            UpdateSpeedHandler = (_, _) => Task.CompletedTask
        };
        var sensor = new TemperatureSensor("sensor-1");

        var facade = new TestHardwareProviderFacade
        {
            Fans = [fan],
            FanControllers = [controller],
            TemperatureSensors = [sensor]
        };

        var useCase = new EnumerateHardwareUseCase(facade);

        var output = await useCase.ExecuteAsync(new EnumerateHardwareInput(), TestContext.Current.CancellationToken);

        Assert.Single(output.Fans);
        Assert.Single(output.FanControllers);
        Assert.Single(output.TemperatureSensors);
        Assert.Equal("fan-1", Assert.Single(output.Fans).Id);
        Assert.Equal("control-1", Assert.Single(output.FanControllers).Id);
        Assert.Equal("sensor-1", Assert.Single(output.TemperatureSensors).Id);
        Assert.Equal(1, facade.GetFansCalls);
        Assert.Equal(1, facade.GetFanControllersCalls);
        Assert.Equal(1, facade.GetTemperatureSensorsCalls);
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenCancellationAlreadyRequested()
    {
        var facade = new TestHardwareProviderFacade
        {
            Fans = [],
            FanControllers = [],
            TemperatureSensors = []
        };

        var useCase = new EnumerateHardwareUseCase(facade);
        using var cancellationSource = new CancellationTokenSource();
        await cancellationSource.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() => useCase.ExecuteAsync(
                new EnumerateHardwareInput(),
                cancellationSource.Token));

        Assert.Equal(0, facade.GetFansCalls);
        Assert.Equal(0, facade.GetFanControllersCalls);
        Assert.Equal(0, facade.GetTemperatureSensorsCalls);
    }

    private sealed class TestHardwareProviderFacade : IHardwareProviderFacade
    {
        public required IReadOnlyCollection<FanDevice> Fans { get; init; }
        public required IReadOnlyCollection<FanController> FanControllers { get; init; }
        public required IReadOnlyCollection<TemperatureSensor> TemperatureSensors { get; init; }

        public int GetFansCalls { get; private set; }
        public int GetFanControllersCalls { get; private set; }
        public int GetTemperatureSensorsCalls { get; private set; }

        public Task<IReadOnlyCollection<FanDevice>> GetFansAsync()
        {
            GetFansCalls++;
            return Task.FromResult(Fans);
        }

        public Task<IReadOnlyCollection<FanController>> GetFanControllersAsync()
        {
            GetFanControllersCalls++;
            return Task.FromResult(FanControllers);
        }

        public Task<IReadOnlyCollection<TemperatureSensor>> GetTemperatureSensorsAsync()
        {
            GetTemperatureSensorsCalls++;
            return Task.FromResult(TemperatureSensors);
        }
    }
}
