using System.Text.Json;
using TinyFanControl.Core.Models;
using TinyFanControl.Persistence;
using Xunit;

namespace TinyFanControl.App.Tests.Persistence;

public sealed class AppStateStoreTests
{
    [Fact]
    public async Task RehydrateAsync_RestoresFanCurves()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            var store = new AppStateStore(stateFilePath);
            var controller = new DutyController("/gpu/control/1")
            {
                SetDutyHandler = (_, _) => Task.CompletedTask
            };
            var persistedFan = new FanDevice("/gpu/fan/1") { FanController = controller };
            var sensor = new TemperatureSensor("sensor-gpu");
            var fanCurve = new FanCurve(
                persistedFan,
                sensor,
                [(20f, 30)],
                FanCurve.DefaultTemperatureHysteresisC);

            await store.PersistAsync(new TinyFanControlState([fanCurve], [], null), TestContext.Current.CancellationToken);

            var rehydrated = await store.RehydrateAsync(
                [new FanDevice("/gpu/fan/1") { FanController = controller }],
                [sensor],
                TestContext.Current.CancellationToken);

            var restoredCurve = Assert.Single(rehydrated.FanCurves);
            Assert.Equal("/gpu/fan/1", Assert.Single(restoredCurve.Fans).Id);
            Assert.Equal("sensor-gpu", restoredCurve.Sensor.Id);
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    [Fact]
    public async Task RehydrateAsync_SkipsFanCurveWhenSensorNoLongerExists()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            var store = new AppStateStore(stateFilePath);
            var controller = new DutyController("/gpu/control/1")
            {
                SetDutyHandler = (_, _) => Task.CompletedTask
            };
            var persistedFan = new FanDevice("/gpu/fan/1") { FanController = controller };
            var sensor = new TemperatureSensor("sensor-gpu");
            var fanCurve = new FanCurve(
                persistedFan,
                sensor,
                [(20f, 30)],
                FanCurve.DefaultTemperatureHysteresisC);

            await store.PersistAsync(new TinyFanControlState([fanCurve], [], null), TestContext.Current.CancellationToken);

            var rehydrated = await store.RehydrateAsync(
                [new FanDevice("/gpu/fan/1") { FanController = controller }],
                [],
                TestContext.Current.CancellationToken);

            Assert.Empty(rehydrated.FanCurves);
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    [Fact]
    public async Task PersistAsync_SucceedsWhileAScannerBrieflyHoldsTheStateFile()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            var store = new AppStateStore(stateFilePath);
            var fan = new FanDevice("/gpu/fan/1") { FanController = new DutyController("/gpu/control/1") };
            var sensor = new TemperatureSensor("sensor-gpu");
            await store.PersistAsync(new TinyFanControlState([], [], null), TestContext.Current.CancellationToken);

            // Like Defender or the Search indexer: open for read, without FILE_SHARE_DELETE, for a moment.
            var holder = new FileStream(stateFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            _ = Task.Delay(300, TestContext.Current.CancellationToken).ContinueWith(_ => holder.Dispose(), TestContext.Current.CancellationToken);

            await store.PersistAsync(new TinyFanControlState([new FanCurve(fan, sensor, [(20f, 30)])], [], null), TestContext.Current.CancellationToken);

            var rehydrated = await store.RehydrateAsync([fan], [sensor], TestContext.Current.CancellationToken);
            Assert.Single(rehydrated.FanCurves);
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    [Fact]
    public async Task RehydrateAsync_SucceedsWhileABackupBrieflyHoldsTheStateFile()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            var token = TestContext.Current.CancellationToken;
            var store = new AppStateStore(stateFilePath);
            var fan = ControllableFan("/gpu/fan/1");
            var sensor = new TemperatureSensor("sensor-gpu");
            await store.PersistAsync(new TinyFanControlState([new FanCurve(fan, sensor, [(20f, 30)])], [], null), token);

            var holder = new FileStream(stateFilePath, FileMode.Open, FileAccess.Read, FileShare.None);
            var released = Task.Run(async () =>
            {
                await using (holder)
                    await Task.Delay(300, token);
            }, token);

            Assert.Single((await store.RehydrateAsync([fan], [sensor], token)).FanCurves);
            await released;
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    [Fact]
    public async Task RehydrateAsync_RestoresNamedCurveWithItsIdAndEveryFan()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            var store = new AppStateStore(stateFilePath);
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
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    [Fact]
    public async Task RehydrateAsync_IgnoresUnknownFieldsAndTheNextSaveDropsThem()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stateFilePath)!);
            await File.WriteAllTextAsync(stateFilePath, """
                {
                  "curves": [],
                  "fanControllerMappings": [ { "fanId": "sim:fan-1", "controllerId": "sim:control-2" } ],
                  "thermalProfileId": "sim:profile/quiet"
                }
                """, TestContext.Current.CancellationToken);

            var store = new AppStateStore(stateFilePath);
            var state = await store.RehydrateAsync([], [], TestContext.Current.CancellationToken);
            await store.PersistAsync(state, TestContext.Current.CancellationToken);

            Assert.Equal("sim:profile/quiet", state.ThermalProfileId);
            Assert.DoesNotContain("fanControllerMappings", await File.ReadAllTextAsync(stateFilePath, TestContext.Current.CancellationToken));
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    [Fact]
    public async Task PersistAsync_WritesFanModesAndTheThermalProfile()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            var store = new AppStateStore(stateFilePath);

            await store.PersistAsync(new TinyFanControlState([], ["sim:case"], "sim:profile/quiet"), TestContext.Current.CancellationToken);

            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(stateFilePath, TestContext.Current.CancellationToken));
            var root = document.RootElement;
            Assert.Equal("auto", root.GetProperty("fanModes").GetProperty("sim:case").GetString());
            Assert.Equal("sim:profile/quiet", root.GetProperty("thermalProfileId").GetString());
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    [Theory]
    [InlineData("100", "0.5", FanCurve.MinimumProbeIntervalMs, 0.5f)]
    [InlineData("2147483647", "500", FanCurve.MaximumProbeIntervalMs, FanCurve.MaximumTemperatureHysteresisC)]
    public async Task RehydrateAsync_BringsACurveSavedPastTheLimitsWithinThem(string savedInterval, string savedHysteresis, int interval, float hysteresis)
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            var token = TestContext.Current.CancellationToken;
            var store = new AppStateStore(stateFilePath);
            var sensor = new TemperatureSensor("sensor-cpu");
            await store.PersistAsync(new TinyFanControlState([new FanCurve("CPU", sensor, [], [(20f, 30)], temperatureHysteresisC: 7.25f, probeIntervalMs: 1500)], [], null), token);
            var saved = await File.ReadAllTextAsync(stateFilePath, token);
            Assert.Contains("1500", saved);
            Assert.Contains("7.25", saved);
            await File.WriteAllTextAsync(stateFilePath, saved.Replace("1500", savedInterval).Replace("7.25", savedHysteresis), token);

            var restored = Assert.Single((await store.RehydrateAsync([], [sensor], token)).FanCurves);

            Assert.Equal(("CPU", interval, hysteresis), (restored.Name, restored.ProbeIntervalMs, restored.TemperatureHysteresisC));
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    [Fact]
    public async Task RehydrateAsync_RestoresFanModesAndTheThermalProfile()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            var store = new AppStateStore(stateFilePath);
            var sensor = new TemperatureSensor("sim:temperature");

            await store.PersistAsync(new TinyFanControlState([], ["sim:case"], "sim:profile/quiet"), TestContext.Current.CancellationToken);

            var rehydrated = await store.RehydrateAsync(
                [new FanDevice("sim:case")],
                [sensor],
                TestContext.Current.CancellationToken);

            Assert.Equal(["sim:case"], rehydrated.AutoFanIds);
            Assert.Equal("sim:profile/quiet", rehydrated.ThermalProfileId);
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    [Fact]
    public async Task RehydrateAsync_KeepsTheModeOfAFanThatIsGone()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            var store = new AppStateStore(stateFilePath);
            var sensor = new TemperatureSensor("sim:temperature");

            await store.PersistAsync(new TinyFanControlState([], ["sim:gone"], null), TestContext.Current.CancellationToken);

            var rehydrated = await store.RehydrateAsync(
                [new FanDevice("sim:case")],
                [sensor],
                TestContext.Current.CancellationToken);

            Assert.Equal(["sim:gone"], rehydrated.AutoFanIds);
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    [Fact]
    public async Task PersistAsync_KeepsWhatWasSavedForDevicesThatAreNotThere()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            var token = TestContext.Current.CancellationToken;
            var cpu = new TemperatureSensor("lhm:cpu");
            var ambient = new TemperatureSensor("dell:ambient");
            FanDevice[] lhmFans = [FanOf("lhm:fan"), FanOf("lhm:spare")];
            FanDevice[] dellFans = [FanOf("dell:fan"), FanOf("dell:auto")];
            var mixed = new FanCurve("Mixed", cpu, [lhmFans[0], dellFans[0]], [(20f, 30)]);
            var dell = new FanCurve("Dell", ambient, [lhmFans[1]], [(20f, 30)]);
            var doomed = new FanCurve("Doomed", cpu, [dellFans[1]], [(20f, 30)]);
            await new AppStateStore(stateFilePath).PersistAsync(
                new TinyFanControlState([mixed, dell, doomed], ["dell:auto"], null),
                token);

            // Without Dell, the user deletes a curve and saves twice.
            var store = new AppStateStore(stateFilePath);
            var partial = await store.RehydrateAsync(lhmFans, [cpu], token);
            Assert.Equal(["Mixed", "Doomed"], partial.FanCurves.Select(curve => curve.Name));
            partial = partial with { FanCurves = [mixed.WithFans([lhmFans[0]])] };
            await store.PersistAsync(partial, token);
            await store.PersistAsync(partial, token);

            var whole = await new AppStateStore(stateFilePath).RehydrateAsync([.. lhmFans, .. dellFans], [cpu, ambient], token);
            Assert.Equal(["Mixed", "Dell"], whole.FanCurves.Select(curve => curve.Name));
            Assert.Equal(["lhm:fan", "dell:fan"], whole.FanCurves.First().Fans.Select(fan => fan.Id));
            Assert.Equal(["lhm:spare"], whole.FanCurves.Last().Fans.Select(fan => fan.Id));
            Assert.Equal(["dell:auto"], whole.AutoFanIds);
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }

        static FanDevice FanOf(string id) => new(id) { FanController = new DutyController(id) };
    }

    [Fact]
    public async Task RehydrateAsync_MatchesFanModesIgnoringCase()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stateFilePath)!);
            await File.WriteAllTextAsync(stateFilePath, """
                {
                  "curves": [],
                  "fanModes": { "SIM:CASE": "auto" }
                }
                """, TestContext.Current.CancellationToken);

            var rehydrated = await new AppStateStore(stateFilePath).RehydrateAsync(
                [new FanDevice("sim:case")],
                [],
                TestContext.Current.CancellationToken);

            // The mode is restored under the live fan's spelling of its id.
            Assert.Equal(["sim:case"], rehydrated.AutoFanIds);
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("\0\0\0\0")]
    [InlineData("""{ "curves": [ { "id": """)]
    public async Task RehydrateAsync_StartsAfreshAndKeepsAFileThatCannotBeRead(string contents)
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stateFilePath)!);
            await File.WriteAllTextAsync(stateFilePath, contents, TestContext.Current.CancellationToken);
            var store = new AppStateStore(stateFilePath);

            var state = await store.RehydrateAsync([], [], TestContext.Current.CancellationToken);
            await store.PersistAsync(state, TestContext.Current.CancellationToken);

            Assert.Empty(state.FanCurves);
            Assert.Equal(contents, await File.ReadAllTextAsync($"{stateFilePath}.unreadable", TestContext.Current.CancellationToken));
            Assert.True(File.Exists(stateFilePath));
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    [Fact]
    public async Task PersistAsync_KeepsTheCurvesOfAFanThatIsOnlyMonitoredForAWhile()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            var token = TestContext.Current.CancellationToken;
            var cpu = new TemperatureSensor("lhm:cpu");
            var lhmFan = ControllableFan("lhm:fan");
            var ecFan = ControllableFan("ec:fan/0");
            var curve = new FanCurve("CPU", cpu, [lhmFan, ecFan], [(20f, 30)]);
            await new AppStateStore(stateFilePath).PersistAsync(new TinyFanControlState([curve], [], null), token);

            // The embedded controller's fan is there, but only monitored: the user saves twice meanwhile.
            var store = new AppStateStore(stateFilePath);
            var monitored = await store.RehydrateAsync([lhmFan, new FanDevice("ec:fan/0")], [cpu], token);
            Assert.Equal(["lhm:fan"], Assert.Single(monitored.FanCurves).Fans.Select(fan => fan.Id));
            await store.PersistAsync(monitored, token);
            await store.PersistAsync(monitored, token);

            var controlled = await new AppStateStore(stateFilePath).RehydrateAsync([lhmFan, ecFan], [cpu], token);
            Assert.Equal(["lhm:fan", "ec:fan/0"], Assert.Single(controlled.FanCurves).Fans.Select(fan => fan.Id));
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    [Fact]
    public async Task PersistAsync_ForgetsWhatAMonitoredFanKeptOnceTheUserRemovesOrMovesIt()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            var token = TestContext.Current.CancellationToken;
            var cpu = new TemperatureSensor("lhm:cpu");
            var lhmFan = ControllableFan("lhm:fan");
            FanDevice[] ecFans = [ControllableFan("ec:fan/0"), ControllableFan("ec:fan/1")];
            var moved = new FanCurve("Moved", cpu, [lhmFan, ecFans[0]], [(20f, 30)]);
            var deleted = new FanCurve("Deleted", cpu, [ecFans[1]], [(20f, 30)]);
            await new AppStateStore(stateFilePath).PersistAsync(new TinyFanControlState([moved, deleted], [], null), token);

            // While both are only monitored, the user deletes a curve, and another curve takes the first fan.
            var store = new AppStateStore(stateFilePath);
            var monitored = await store.RehydrateAsync([lhmFan, new FanDevice("ec:fan/0"), new FanDevice("ec:fan/1")], [cpu], token);
            var taker = new FanCurve("Taker", cpu, [ecFans[0]], [(20f, 60)]);
            await store.PersistAsync(monitored with { FanCurves = [monitored.FanCurves.First(), taker] }, token);

            var controlled = await new AppStateStore(stateFilePath).RehydrateAsync([lhmFan, .. ecFans], [cpu], token);
            Assert.Equal(["Moved", "Taker"], controlled.FanCurves.Select(curve => curve.Name));
            Assert.Equal(["lhm:fan"], controlled.FanCurves.First().Fans.Select(fan => fan.Id));
            Assert.Equal(["ec:fan/0"], controlled.FanCurves.Last().Fans.Select(fan => fan.Id));
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    private static FanDevice ControllableFan(string id) => new(id) { FanController = new DutyController(id) };

    private static string GetTempStateFilePath()
    {
        var tempDirectoryPath = Path.Combine(Path.GetTempPath(), "tinyfancontrol-tests", Guid.NewGuid().ToString("N"));
        return Path.Combine(tempDirectoryPath, "tinyfancontrol-state.json");
    }

    private static void DeleteTempStateFile(string stateFilePath)
    {
        var directoryPath = Path.GetDirectoryName(stateFilePath);
        if (directoryPath is null || !Directory.Exists(directoryPath))
        {
            return;
        }

        Directory.Delete(directoryPath, recursive: true);
    }
}
