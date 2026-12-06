using FanControl.Core.Hardware;
using FanControl.Core.Models;
using Xunit;

namespace FanControl.Hardware.Tests;

/// <summary>
/// What every backend must do. Each backend's test class derives from this and runs it against a fake of its
/// hardware.
/// </summary>
public abstract class BackendContractTests
{
    protected static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// Gets the backend over this test's fake hardware: at least one controllable fan and one temperature sensor,
    /// every fan under firmware control and every sensor with a reading.
    /// </summary>
    protected abstract IHardwareBackend Backend { get; }

    /// <summary>Gets how many groups of devices the fake hardware has, each read by a single update.</summary>
    protected abstract int DeviceGroups { get; }

    /// <summary>Gets how many reads the fake hardware has served so far.</summary>
    protected abstract int Reads { get; }

    /// <summary>Gets how many writes the fake hardware has received so far.</summary>
    protected abstract int Writes { get; }

    protected abstract bool IsUnderFirmwareControl(string fanId);

    /// <summary>Makes every fan and sensor stop giving readings.</summary>
    protected abstract void LoseEveryReading();

    [Fact]
    public void Probe_FindsTheHardwareWithoutWritingToIt()
    {
        Assert.Equal(ProbeResult.Supported, Backend.Probe().Result);
        Assert.Equal(0, Writes);
    }

    [Fact]
    public async Task OpenAsync_PrefixesEveryDeviceIdWithTheBackendId()
    {
        using var session = await Backend.OpenAsync(Token);

        Assert.All(DeviceIds(session), id => Assert.StartsWith($"{Backend.Id}:", id));
    }

    [Fact]
    public async Task OpenAsync_GivesTheSameIdsEveryTime()
    {
        string[] firstIds;
        using (var first = await Backend.OpenAsync(Token))
        {
            firstIds = DeviceIds(first);
        }

        using var second = await Backend.OpenAsync(Token);

        Assert.Equal(firstIds, DeviceIds(second));
    }

    [Fact]
    public async Task Session_WritesNothingUntilAFanIsDriven()
    {
        using var session = await Backend.OpenAsync(Token);

        await session.UpdateAsync(ReadScope.All, Token);
        await session.ReleaseAllAsync(Token);

        Assert.Equal(0, Writes);
    }

    [Fact]
    public async Task ReleaseAllAsync_HandsEveryDrivenFanBackToItsFirmware()
    {
        using var session = await Backend.OpenAsync(Token);
        var controllable = session.Fans.Where(fan => fan.IsControllable).ToArray();
        Assert.NotEmpty(controllable);

        foreach (var fan in controllable)
        {
            var controller = (DutyController)fan.FanController!;
            await controller.AcquireAsync(Token);
            await controller.SetDutyAsync(50f, Token);
        }

        Assert.All(controllable, fan => Assert.False(IsUnderFirmwareControl(fan.Id)));

        await session.ReleaseAllAsync(Token);

        Assert.All(controllable, fan => Assert.True(IsUnderFirmwareControl(fan.Id)));
    }

    [Fact]
    public async Task UpdateAsync_ReadsEachDeviceGroupOnce()
    {
        using var session = await Backend.OpenAsync(Token);
        var readsBefore = Reads;

        await session.UpdateAsync(ReadScope.All, Token);

        Assert.Equal(DeviceGroups, Reads - readsBefore);
    }

    [Fact]
    public async Task UpdateAsync_LeavesTheHardwareAloneWhenNoDeviceIsInScope()
    {
        using var session = await Backend.OpenAsync(Token);
        var readsBefore = Reads;

        await session.UpdateAsync(ReadScope.Only(new HashSet<string>()), Token);

        Assert.Equal(readsBefore, Reads);
    }

    [Fact]
    public async Task UpdateAsync_KeepsMissingReadingsMissing()
    {
        using var session = await Backend.OpenAsync(Token);
        LoseEveryReading();

        await session.UpdateAsync(ReadScope.All, Token);
        foreach (var fan in session.Fans)
        {
            await fan.Refresh(Token);
        }

        foreach (var sensor in session.TemperatureSensors)
        {
            await sensor.Refresh(Token);
        }

        Assert.All(session.Fans, fan => Assert.Null(fan.CurrentSpeed));
        Assert.All(session.TemperatureSensors, sensor => Assert.Null(sensor.CurrentTemperature));
    }

    [Fact]
    public async Task DisposedSession_RefusesToTouchTheHardware()
    {
        var session = await Backend.OpenAsync(Token);
        session.Dispose();
        var (readsBefore, writesBefore) = (Reads, Writes);

        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.UpdateAsync(ReadScope.All, Token).AsTask());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.ReleaseAllAsync(Token).AsTask());

        Assert.Equal((readsBefore, writesBefore), (Reads, Writes));
    }

    private static string[] DeviceIds(IHardwareSession session) =>
    [
        .. session.Fans.Select(fan => fan.Id),
        .. session.FanControllers.Select(controller => controller.Id),
        .. session.TemperatureSensors.Select(sensor => sensor.Id),
    ];
}
