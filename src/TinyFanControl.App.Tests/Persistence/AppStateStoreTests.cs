using System.Text.Json;
using TinyFanControl.Core.Models;
using TinyFanControl.Persistence;
using Xunit;

namespace TinyFanControl.App.Tests.Persistence;

public sealed class AppStateStoreTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("tinyfancontrol-tests-").FullName;

    private string FilePath => Path.Combine(folder, "tinyfancontrol-state.json");

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public async Task RehydrateAsync_RestoresFanCurves()
    {
        var store = new AppStateStore(FilePath);
        var controller = new DutyController("/gpu/control/1")
        {
            SetDutyHandler = (_, _) => Task.CompletedTask
        };
        var persistedFan = new FanDevice("/gpu/fan/1") { FanController = controller };
        var sensor = new TemperatureSensor("sensor-gpu");
        var fanCurve = new FanCurve("GPU", sensor, [persistedFan], [(20f, 30)]);

        await store.PersistAsync(new TinyFanControlState([fanCurve], [], null), TestContext.Current.CancellationToken);

        var rehydrated = await store.RehydrateAsync(
            [new FanDevice("/gpu/fan/1") { FanController = controller }],
            [sensor],
            TestContext.Current.CancellationToken);

        var restoredCurve = Assert.Single(rehydrated.FanCurves);
        Assert.Equal("/gpu/fan/1", Assert.Single(restoredCurve.Fans).Id);
        Assert.Equal("sensor-gpu", restoredCurve.Sensor.Id);
    }

    [Fact]
    public async Task RehydrateAsync_SkipsFanCurveWhenSensorNoLongerExists()
    {
        var store = new AppStateStore(FilePath);
        var controller = new DutyController("/gpu/control/1")
        {
            SetDutyHandler = (_, _) => Task.CompletedTask
        };
        var persistedFan = new FanDevice("/gpu/fan/1") { FanController = controller };
        var sensor = new TemperatureSensor("sensor-gpu");
        var fanCurve = new FanCurve("GPU", sensor, [persistedFan], [(20f, 30)]);

        await store.PersistAsync(new TinyFanControlState([fanCurve], [], null), TestContext.Current.CancellationToken);

        var rehydrated = await store.RehydrateAsync(
            [new FanDevice("/gpu/fan/1") { FanController = controller }],
            [],
            TestContext.Current.CancellationToken);

        Assert.Empty(rehydrated.FanCurves);
    }

    [Fact]
    public async Task PersistAsync_SucceedsWhileAScannerBrieflyHoldsTheStateFile()
    {
        var store = new AppStateStore(FilePath);
        var fan = new FanDevice("/gpu/fan/1") { FanController = new DutyController("/gpu/control/1") };
        var sensor = new TemperatureSensor("sensor-gpu");
        await store.PersistAsync(new TinyFanControlState([], [], null), TestContext.Current.CancellationToken);

        // Like Defender or the Search indexer: open for read, without FILE_SHARE_DELETE, for a moment.
        var holder = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        _ = Task.Delay(300, TestContext.Current.CancellationToken).ContinueWith(_ => holder.Dispose(), TestContext.Current.CancellationToken);

        await store.PersistAsync(new TinyFanControlState([new FanCurve("GPU", sensor, [fan], [(20f, 30)])], [], null), TestContext.Current.CancellationToken);

        var rehydrated = await store.RehydrateAsync([fan], [sensor], TestContext.Current.CancellationToken);
        Assert.Single(rehydrated.FanCurves);
    }

    [Fact]
    public async Task RehydrateAsync_SucceedsWhileABackupBrieflyHoldsTheStateFile()
    {
        var token = TestContext.Current.CancellationToken;
        var store = new AppStateStore(FilePath);
        var fan = ControllableFan("/gpu/fan/1");
        var sensor = new TemperatureSensor("sensor-gpu");
        await store.PersistAsync(new TinyFanControlState([new FanCurve("GPU", sensor, [fan], [(20f, 30)])], [], null), token);

        var holder = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None);
        var released = Task.Run(async () =>
        {
            await using (holder)
                await Task.Delay(300, token);
        }, token);

        Assert.Single((await store.RehydrateAsync([fan], [sensor], token)).FanCurves);
        await released;
    }

    [Fact]
    public async Task RehydrateAsync_RestoresNamedCurveWithItsIdAndEveryFan()
    {
        var store = new AppStateStore(FilePath);
        var controller1 = new DutyController("control-1") { SetDutyHandler = (_, _) => Task.CompletedTask };
        var controller2 = new DutyController("control-2") { SetDutyHandler = (_, _) => Task.CompletedTask };
        var fan1 = new FanDevice("fan-1") { FanController = controller1 };
        var fan2 = new FanDevice("fan-2") { FanController = controller2 };
        var sensor = new TemperatureSensor("sensor-cpu");
        var curve = new FanCurve("Case fans", sensor, [fan1, fan2], [(30f, 25), (70f, 90)], 2f, 1500);

        await store.PersistAsync(new TinyFanControlState([curve], [], null), TestContext.Current.CancellationToken);

        var rehydrated = await store.RehydrateAsync(
            [new FanDevice("fan-1") { FanController = controller1 }, new FanDevice("fan-2") { FanController = controller2 }],
            [sensor],
            TestContext.Current.CancellationToken);

        var restored = Assert.Single(rehydrated.FanCurves);
        Assert.Equal(curve.Id, restored.Id);
        Assert.Equal("Case fans", restored.Name);
        Assert.Equal(["fan-1", "fan-2"], restored.Fans.Select(fan => fan.Id));
        Assert.Equal(2f, restored.TemperatureHysteresisC);
        Assert.Equal(1500, restored.ProbeIntervalMs);
    }

    /// <summary>Whoever updates keeps their curves: with a field renamed, this file would count as unreadable.</summary>
    [Fact]
    public async Task RehydrateAsync_ReadsWhatVersion002Saved()
    {
        await File.WriteAllTextAsync(FilePath, """
            {
              "curves": [
                {
                  "id": "3f2504e0-4f89-11d3-9a0c-0305e82c3301",
                  "name": "Case fans",
                  "sensorId": "lhm:cpu",
                  "fanIds": [ "lhm:fan-1" ],
                  "temperatureHysteresisC": 2.5,
                  "probeIntervalMs": 3000,
                  "points": [ { "temperatureC": 30, "percentage": 25 }, { "temperatureC": 70.5, "percentage": 90 } ]
                }
              ],
              "fanModes": { "lhm:fan-2": "auto" },
              "thermalProfileId": "sim:profile/quiet"
            }
            """, TestContext.Current.CancellationToken);

        var state = await new AppStateStore(FilePath).RehydrateAsync(
            [ControllableFan("lhm:fan-1")],
            [new TemperatureSensor("lhm:cpu")],
            TestContext.Current.CancellationToken);

        var curve = Assert.Single(state.FanCurves);
        Assert.Equal(
            (Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301"), "Case fans", "lhm:cpu", 2.5f, 3000),
            (curve.Id, curve.Name, curve.Sensor.Id, curve.TemperatureHysteresisC, curve.ProbeIntervalMs));
        Assert.Equal(["lhm:fan-1"], curve.Fans.Select(fan => fan.Id));
        Assert.Equal([(30f, 25), (70.5f, 90)], curve.Points);
        Assert.Equal(["lhm:fan-2"], state.AutoFanIds);
        Assert.Equal("sim:profile/quiet", state.ThermalProfileId);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{ "id": "3f2504e0-4f89-11d3-9a0c-0305e82c3302", "name": "Broken", "sensorId": null, "fanIds": [], "points": [ { "temperatureC": 30, "percentage": 25 } ] }""")]
    [InlineData("""{ "id": "3f2504e0-4f89-11d3-9a0c-0305e82c3302", "name": "Broken", "sensorId": "lhm:cpu", "fanIds": [ null ], "points": [ { "temperatureC": 30, "percentage": 25 } ] }""")]
    [InlineData("""{ "id": "3f2504e0-4f89-11d3-9a0c-0305e82c3302", "name": "Broken", "sensorId": "lhm:cpu", "fanIds": [], "points": [ null ] }""")]
    public async Task RehydrateAsync_LeavesOutOnlyTheCurveWithAMissingValue(string broken)
    {
        await File.WriteAllTextAsync(FilePath, $$"""
            {
              "curves": [
                {{broken}},
                { "id": "3f2504e0-4f89-11d3-9a0c-0305e82c3301", "name": "Whole", "sensorId": "lhm:cpu", "fanIds": [], "points": [ { "temperatureC": 30, "percentage": 25 } ] }
              ]
            }
            """, TestContext.Current.CancellationToken);

        var state = await new AppStateStore(FilePath).RehydrateAsync([], [new TemperatureSensor("lhm:cpu")], TestContext.Current.CancellationToken);

        Assert.Equal(["Whole"], state.FanCurves.Select(curve => curve.Name));
    }

    [Fact]
    public async Task RehydrateAsync_IgnoresUnknownFieldsAndTheNextSaveDropsThem()
    {
        await File.WriteAllTextAsync(FilePath, """
            {
              "curves": [],
              "fanControllerMappings": [ { "fanId": "sim:fan-1", "controllerId": "sim:control-2" } ],
              "thermalProfileId": "sim:profile/quiet"
            }
            """, TestContext.Current.CancellationToken);

        var store = new AppStateStore(FilePath);
        var state = await store.RehydrateAsync([], [], TestContext.Current.CancellationToken);
        await store.PersistAsync(state, TestContext.Current.CancellationToken);

        Assert.Equal("sim:profile/quiet", state.ThermalProfileId);
        Assert.DoesNotContain("fanControllerMappings", await File.ReadAllTextAsync(FilePath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PersistAsync_WritesFanModesAndTheThermalProfile()
    {
        var store = new AppStateStore(FilePath);

        await store.PersistAsync(new TinyFanControlState([], ["sim:case"], "sim:profile/quiet"), TestContext.Current.CancellationToken);

        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(FilePath, TestContext.Current.CancellationToken));
        var root = document.RootElement;
        Assert.Equal("auto", root.GetProperty("fanModes").GetProperty("sim:case").GetString());
        Assert.Equal("sim:profile/quiet", root.GetProperty("thermalProfileId").GetString());
    }

    [Theory]
    [InlineData("100", "0.5", FanCurve.MinimumProbeIntervalMs, 0.5f)]
    [InlineData("2147483647", "500", FanCurve.MaximumProbeIntervalMs, FanCurve.MaximumTemperatureHysteresisC)]
    public async Task RehydrateAsync_BringsACurveSavedPastTheLimitsWithinThem(string savedInterval, string savedHysteresis, int interval, float hysteresis)
    {
        var token = TestContext.Current.CancellationToken;
        var store = new AppStateStore(FilePath);
        var sensor = new TemperatureSensor("sensor-cpu");
        await store.PersistAsync(new TinyFanControlState([new FanCurve("CPU", sensor, [], [(20f, 30)], temperatureHysteresisC: 7.25f, probeIntervalMs: 1500)], [], null), token);
        var saved = await File.ReadAllTextAsync(FilePath, token);
        Assert.Contains("1500", saved);
        Assert.Contains("7.25", saved);
        await File.WriteAllTextAsync(FilePath, saved.Replace("1500", savedInterval).Replace("7.25", savedHysteresis), token);

        var restored = Assert.Single((await store.RehydrateAsync([], [sensor], token)).FanCurves);

        Assert.Equal(("CPU", interval, hysteresis), (restored.Name, restored.ProbeIntervalMs, restored.TemperatureHysteresisC));
    }

    [Fact]
    public async Task RehydrateAsync_RestoresFanModesAndTheThermalProfile()
    {
        var store = new AppStateStore(FilePath);
        var sensor = new TemperatureSensor("sim:temperature");

        await store.PersistAsync(new TinyFanControlState([], ["sim:case"], "sim:profile/quiet"), TestContext.Current.CancellationToken);

        var rehydrated = await store.RehydrateAsync(
            [new FanDevice("sim:case")],
            [sensor],
            TestContext.Current.CancellationToken);

        Assert.Equal(["sim:case"], rehydrated.AutoFanIds);
        Assert.Equal("sim:profile/quiet", rehydrated.ThermalProfileId);
    }

    [Fact]
    public async Task RehydrateAsync_KeepsTheModeOfAFanThatIsGone()
    {
        var store = new AppStateStore(FilePath);
        var sensor = new TemperatureSensor("sim:temperature");

        await store.PersistAsync(new TinyFanControlState([], ["sim:gone"], null), TestContext.Current.CancellationToken);

        var rehydrated = await store.RehydrateAsync(
            [new FanDevice("sim:case")],
            [sensor],
            TestContext.Current.CancellationToken);

        Assert.Equal(["sim:gone"], rehydrated.AutoFanIds);
    }

    [Fact]
    public async Task PersistAsync_KeepsWhatWasSavedForDevicesThatAreNotThere()
    {
        var token = TestContext.Current.CancellationToken;
        var cpu = new TemperatureSensor("lhm:cpu");
        var ambient = new TemperatureSensor("dell:ambient");
        FanDevice[] lhmFans = [ControllableFan("lhm:fan"), ControllableFan("lhm:spare")];
        FanDevice[] dellFans = [ControllableFan("dell:fan"), ControllableFan("dell:auto")];
        var mixed = new FanCurve("Mixed", cpu, [lhmFans[0], dellFans[0]], [(20f, 30)]);
        var dell = new FanCurve("Dell", ambient, [lhmFans[1]], [(20f, 30)]);
        var doomed = new FanCurve("Doomed", cpu, [dellFans[1]], [(20f, 30)]);
        await new AppStateStore(FilePath).PersistAsync(
            new TinyFanControlState([mixed, dell, doomed], ["dell:auto"], null),
            token);

        // Without Dell, the user deletes a curve and saves twice.
        var store = new AppStateStore(FilePath);
        var partial = await store.RehydrateAsync(lhmFans, [cpu], token);
        Assert.Equal(["Mixed", "Doomed"], partial.FanCurves.Select(curve => curve.Name));
        partial = partial with { FanCurves = [mixed.WithFans([lhmFans[0]])] };
        await store.PersistAsync(partial, token);
        await store.PersistAsync(partial, token);

        var whole = await new AppStateStore(FilePath).RehydrateAsync([.. lhmFans, .. dellFans], [cpu, ambient], token);
        Assert.Equal(["Mixed", "Dell"], whole.FanCurves.Select(curve => curve.Name));
        Assert.Equal(["lhm:fan", "dell:fan"], whole.FanCurves.First().Fans.Select(fan => fan.Id));
        Assert.Equal(["lhm:spare"], whole.FanCurves.Last().Fans.Select(fan => fan.Id));
        Assert.Equal(["dell:auto"], whole.AutoFanIds);
    }

    [Fact]
    public async Task RehydrateAsync_MatchesFanModesIgnoringCase()
    {
        await File.WriteAllTextAsync(FilePath, """
            {
              "curves": [],
              "fanModes": { "SIM:CASE": "auto" }
            }
            """, TestContext.Current.CancellationToken);

        var rehydrated = await new AppStateStore(FilePath).RehydrateAsync(
            [new FanDevice("sim:case")],
            [],
            TestContext.Current.CancellationToken);

        // The mode is restored under the live fan's spelling of its id.
        Assert.Equal(["sim:case"], rehydrated.AutoFanIds);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("\0\0\0\0")]
    [InlineData("""{ "curves": [ { "id": """)]
    public async Task RehydrateAsync_StartsAfreshAndKeepsAFileThatCannotBeRead(string contents)
    {
        await File.WriteAllTextAsync(FilePath, contents, TestContext.Current.CancellationToken);
        var store = new AppStateStore(FilePath);

        var state = await store.RehydrateAsync([], [], TestContext.Current.CancellationToken);
        await store.PersistAsync(state, TestContext.Current.CancellationToken);

        Assert.Empty(state.FanCurves);
        Assert.Equal(contents, await File.ReadAllTextAsync($"{FilePath}.unreadable", TestContext.Current.CancellationToken));
        Assert.True(File.Exists(FilePath));
    }

    [Fact]
    public async Task PersistAsync_KeepsTheCurvesOfAFanThatIsOnlyMonitoredForAWhile()
    {
        var token = TestContext.Current.CancellationToken;
        var cpu = new TemperatureSensor("lhm:cpu");
        var lhmFan = ControllableFan("lhm:fan");
        var ecFan = ControllableFan("ec:fan/0");
        var curve = new FanCurve("CPU", cpu, [lhmFan, ecFan], [(20f, 30)]);
        await new AppStateStore(FilePath).PersistAsync(new TinyFanControlState([curve], [], null), token);

        // The embedded controller's fan is there, but only monitored: the user saves twice meanwhile.
        var store = new AppStateStore(FilePath);
        var monitored = await store.RehydrateAsync([lhmFan, new FanDevice("ec:fan/0")], [cpu], token);
        Assert.Equal(["lhm:fan"], Assert.Single(monitored.FanCurves).Fans.Select(fan => fan.Id));
        await store.PersistAsync(monitored, token);
        await store.PersistAsync(monitored, token);

        var controlled = await new AppStateStore(FilePath).RehydrateAsync([lhmFan, ecFan], [cpu], token);
        Assert.Equal(["lhm:fan", "ec:fan/0"], Assert.Single(controlled.FanCurves).Fans.Select(fan => fan.Id));
    }

    [Fact]
    public async Task PersistAsync_ForgetsWhatAMonitoredFanKeptOnceTheUserRemovesOrMovesIt()
    {
        var token = TestContext.Current.CancellationToken;
        var cpu = new TemperatureSensor("lhm:cpu");
        var lhmFan = ControllableFan("lhm:fan");
        FanDevice[] ecFans = [ControllableFan("ec:fan/0"), ControllableFan("ec:fan/1")];
        var moved = new FanCurve("Moved", cpu, [lhmFan, ecFans[0]], [(20f, 30)]);
        var deleted = new FanCurve("Deleted", cpu, [ecFans[1]], [(20f, 30)]);
        await new AppStateStore(FilePath).PersistAsync(new TinyFanControlState([moved, deleted], [], null), token);

        // While both are only monitored, the user deletes a curve, and another curve takes the first fan.
        var store = new AppStateStore(FilePath);
        var monitored = await store.RehydrateAsync([lhmFan, new FanDevice("ec:fan/0"), new FanDevice("ec:fan/1")], [cpu], token);
        var taker = new FanCurve("Taker", cpu, [ecFans[0]], [(20f, 60)]);
        await store.PersistAsync(monitored with { FanCurves = [monitored.FanCurves.First(), taker] }, token);

        var controlled = await new AppStateStore(FilePath).RehydrateAsync([lhmFan, .. ecFans], [cpu], token);
        Assert.Equal(["Moved", "Taker"], controlled.FanCurves.Select(curve => curve.Name));
        Assert.Equal(["lhm:fan"], controlled.FanCurves.First().Fans.Select(fan => fan.Id));
        Assert.Equal(["ec:fan/0"], controlled.FanCurves.Last().Fans.Select(fan => fan.Id));

        // Deleting the new curve in the same session must not restore the old assignment.
        await store.PersistAsync(monitored with { FanCurves = [monitored.FanCurves.First()] }, token);
        var restored = await new AppStateStore(FilePath).RehydrateAsync([lhmFan, .. ecFans], [cpu], token);
        Assert.Equal(["lhm:fan"], Assert.Single(restored.FanCurves).Fans.Select(fan => fan.Id));
    }

    private static FanDevice ControllableFan(string id) => new(id) { FanController = new DutyController(id) };
}
