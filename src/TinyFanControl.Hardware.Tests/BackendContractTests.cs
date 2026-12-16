using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using Xunit;

namespace TinyFanControl.Hardware.Tests;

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

    /// <summary>Acquires <paramref name="controller"/>, then writes a mid output to it.</summary>
    protected static async Task DriveAsync(FanController controller)
    {
        await controller.AcquireAsync(Token);
        await WriteMidOutputAsync(controller);
    }

    /// <summary>Writes a mid output to <paramref name="controller"/>, whatever its kind, without acquiring it first.</summary>
    protected static Task WriteMidOutputAsync(FanController controller) => controller switch
    {
        DutyController duty => duty.SetDutyAsync(duty.Snap(50f), Token),
        BoostController boost => boost.SetBoostAsync(boost.Snap(25f), Token),
        LevelController level => level.SetLevelAsync(1, Token),
        FirmwareCurveController curve => curve.UploadAsync(curve.Shape.Resample(RampOver(curve.Shape)), Token),
        _ => throw new ArgumentException($"Unknown fan controller kind: {controller.GetType().Name}.", nameof(controller)),
    };

    /// <summary>A curve that climbs from the shape's first step at its minimum to its last step at its maximum.</summary>
    private static FanCurve RampOver(FirmwareCurveShape shape) => new(
        "Ramp",
        new TemperatureSensor("ramp"),
        [],
        [(shape.TemperaturesC[0], shape.MinPercent), (shape.TemperaturesC[^1], shape.MaxPercent)]);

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
        await FanController.ReleaseAllAsync(session.FanControllers, Token);

        Assert.Equal(0, Writes);
    }

    [Fact]
    public async Task Controllers_RefuseWritesUntilAcquired()
    {
        using var session = await Backend.OpenAsync(Token);
        Assert.NotEmpty(session.FanControllers);

        foreach (var controller in session.FanControllers)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => WriteMidOutputAsync(controller));
        }

        Assert.Equal(0, Writes);
    }

    [Fact]
    public async Task Release_HandsEveryDrivenFanBackToItsFirmware()
    {
        using var session = await Backend.OpenAsync(Token);
        var controllable = session.Fans.Where(fan => fan.IsControllable).ToArray();
        Assert.NotEmpty(controllable);

        foreach (var fan in controllable)
        {
            await DriveAsync(fan.FanController!);
        }

        Assert.All(controllable, fan => Assert.False(IsUnderFirmwareControl(fan.Id)));

        await FanController.ReleaseAllAsync(session.FanControllers, Token);

        Assert.All(controllable, fan => Assert.True(IsUnderFirmwareControl(fan.Id)));
    }

    [Fact]
    public async Task Release_HandsBackTheFansACrashedSessionDrove()
    {
        var crashed = await Backend.OpenAsync(Token);
        foreach (var controller in crashed.FanControllers)
        {
            await DriveAsync(controller);
        }

        // Neither released nor disposed: the process died with its fans driven.
        using var restarted = await Backend.OpenAsync(Token);
        await FanController.ReleaseAllAsync(restarted.FanControllers, Token);

        Assert.All(restarted.Fans.Where(fan => fan.IsControllable), fan => Assert.True(IsUnderFirmwareControl(fan.Id)));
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
        foreach (var controller in session.FanControllers)
        {
            await Assert.ThrowsAsync<ObjectDisposedException>(() => controller.ReleaseAsync(Token));
        }

        Assert.Equal((readsBefore, writesBefore), (Reads, Writes));
    }

    [Fact]
    public async Task DisposedSession_RefusesToDriveItsFans()
    {
        var session = await Backend.OpenAsync(Token);
        var controllers = session.FanControllers;
        Assert.NotEmpty(controllers);
        session.Dispose();
        var (readsBefore, writesBefore) = (Reads, Writes);

        foreach (var controller in controllers)
        {
            await Assert.ThrowsAsync<ObjectDisposedException>(() => DriveAsync(controller));
        }

        Assert.Equal((readsBefore, writesBefore), (Reads, Writes));
    }

    [Fact]
    public async Task ThermalProfiles_SelectingOneMakesItActive()
    {
        using var session = await Backend.OpenAsync(Token);

        foreach (var control in session.ThermalProfiles)
        {
            var profile = control.Profiles[^1];
            await control.SelectAsync(profile.Id, Token);
            await session.UpdateAsync(ReadScope.All, Token);
            await control.Refresh(Token);

            Assert.Equal(profile.Id, control.ActiveProfileId);
        }
    }

    [Fact]
    public async Task Release_LeavesTheThermalProfileAlone()
    {
        using var session = await Backend.OpenAsync(Token);
        foreach (var controller in session.FanControllers)
        {
            await DriveAsync(controller);
        }

        foreach (var control in session.ThermalProfiles)
        {
            var profile = control.Profiles[^1];
            await control.SelectAsync(profile.Id, Token);
            await FanController.ReleaseAllAsync(session.FanControllers, Token);
            await session.UpdateAsync(ReadScope.All, Token);
            await control.Refresh(Token);

            Assert.Equal(profile.Id, control.ActiveProfileId);
        }
    }

    private static string[] DeviceIds(IHardwareSession session) =>
    [
        .. session.Fans.Select(fan => fan.Id),
        .. session.FanControllers.Select(controller => controller.Id),
        .. session.TemperatureSensors.Select(sensor => sensor.Id),
    ];
}
