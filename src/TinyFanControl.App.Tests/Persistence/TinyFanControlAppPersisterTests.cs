using System.Text.Json;
using TinyFanControl.App.Persistence;
using TinyFanControl.Core.Models;
using Xunit;

namespace TinyFanControl.App.Tests.Persistence;

public sealed class TinyFanControlAppPersisterTests
{
    [Fact]
    public async Task RehydrateAsync_RestoresFanCurves()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            var persister = new TinyFanControlAppPersister(stateFilePath);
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

            await persister.PersistAsync(new TinyFanControlState([fanCurve], [], null), TestContext.Current.CancellationToken);

            var rehydrated = await persister.RehydrateAsync(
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
            var persister = new TinyFanControlAppPersister(stateFilePath);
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

            await persister.PersistAsync(new TinyFanControlState([fanCurve], [], null), TestContext.Current.CancellationToken);

            var rehydrated = await persister.RehydrateAsync(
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
            var persister = new TinyFanControlAppPersister(stateFilePath);
            var fan = new FanDevice("/gpu/fan/1") { FanController = new DutyController("/gpu/control/1") };
            var sensor = new TemperatureSensor("sensor-gpu");
            await persister.PersistAsync(new TinyFanControlState([], [], null), TestContext.Current.CancellationToken);

            // Like Defender or the Search indexer: open for read, without FILE_SHARE_DELETE, for a moment.
            var holder = new FileStream(stateFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            _ = Task.Delay(300, TestContext.Current.CancellationToken).ContinueWith(_ => holder.Dispose(), TestContext.Current.CancellationToken);

            await persister.PersistAsync(new TinyFanControlState([new FanCurve(fan, sensor, [(20f, 30)])], [], null), TestContext.Current.CancellationToken);

            var rehydrated = await persister.RehydrateAsync([fan], [sensor], TestContext.Current.CancellationToken);
            Assert.Single(rehydrated.FanCurves);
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
            var persister = new TinyFanControlAppPersister(stateFilePath);
            var controller1 = new DutyController("control-1") { SetDutyHandler = (_, _) => Task.CompletedTask };
            var controller2 = new DutyController("control-2") { SetDutyHandler = (_, _) => Task.CompletedTask };
            var fan1 = new FanDevice("fan-1") { FanController = controller1 };
            var fan2 = new FanDevice("fan-2") { FanController = controller2 };
            var sensor = new TemperatureSensor("sensor-cpu");
            var curve = new FanCurve("Case fans", sensor, [fan1, fan2], [(30f, 25), (70f, 90)], 2f, 1500);

            await persister.PersistAsync(new TinyFanControlState([curve], [], null), TestContext.Current.CancellationToken);

            var rehydrated = await persister.RehydrateAsync(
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
    public async Task RehydrateAsync_MigratesPerFanCurvesToCurvesNamedAfterTheirFan()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stateFilePath)!);
            await File.WriteAllTextAsync(stateFilePath, """
                {
                  "fanCurves": [
                    { "fanId": "fan-1", "sensorId": "sensor-cpu", "temperatureHysteresisC": 1, "probeIntervalMs": 2000,
                      "points": [ { "temperatureC": 30, "percentage": 25 }, { "temperatureC": 70, "percentage": 90 } ] }
                  ]
                }
                """, TestContext.Current.CancellationToken);

            var persister = new TinyFanControlAppPersister(stateFilePath);
            var controller = new DutyController("lhm:control-1") { SetDutyHandler = (_, _) => Task.CompletedTask };

            var rehydrated = await persister.RehydrateAsync(
                [new FanDevice("lhm:fan-1") { Name = "Chassis Fan #1", FanController = controller }],
                [new TemperatureSensor("lhm:sensor-cpu")],
                TestContext.Current.CancellationToken);

            var migrated = Assert.Single(rehydrated.FanCurves);
            Assert.Equal("Chassis Fan #1", migrated.Name);
            Assert.Equal("lhm:fan-1", Assert.Single(migrated.Fans).Id);
            Assert.Equal("lhm:sensor-cpu", migrated.Sensor.Id);
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    [Fact]
    public async Task RehydrateAsync_BindsAVersionOneFileToTheSameLibreHardwareMonitorDevices()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stateFilePath)!);
            await File.WriteAllTextAsync(stateFilePath, """
                {
                  "curves": [
                    { "id": "6f0c3a52-58b6-4f7e-9a51-1d6c0f6a2c01", "name": "CPU", "sensorId": "/intelcpu/0/temperature/0",
                      "fanIds": [ "/lpc/nct6798d/0/fan/1" ], "temperatureHysteresisC": 1, "probeIntervalMs": 2000,
                      "points": [ { "temperatureC": 30, "percentage": 25 }, { "temperatureC": 70, "percentage": 90 } ] }
                  ]
                }
                """, TestContext.Current.CancellationToken);

            var persister = new TinyFanControlAppPersister(stateFilePath);
            var controller = new DutyController("lhm:/lpc/nct6798d/0/control/1");

            var rehydrated = await persister.RehydrateAsync(
                [new FanDevice("lhm:/lpc/nct6798d/0/fan/1") { FanController = controller }],
                [new TemperatureSensor("lhm:/intelcpu/0/temperature/0")],
                TestContext.Current.CancellationToken);

            var curve = Assert.Single(rehydrated.FanCurves);
            Assert.Equal("lhm:/intelcpu/0/temperature/0", curve.Sensor.Id);
            Assert.Equal("lhm:/lpc/nct6798d/0/fan/1", Assert.Single(curve.Fans).Id);

            // Version 1 predates fan modes and thermal profiles, so there is nothing to restore for them.
            Assert.Empty(rehydrated.AutoFanIds);
            Assert.Null(rehydrated.ThermalProfileId);
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    /// <summary>Older versions saved which controller drives each fan. That is for its backend to find out.</summary>
    [Fact]
    public async Task RehydrateAsync_IgnoresTheControllersOlderVersionsSavedAndTheNextSaveDropsThem()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stateFilePath)!);
            await File.WriteAllTextAsync(stateFilePath, """
                {
                  "schemaVersion": 3,
                  "curves": [],
                  "fanControllerMappings": [ { "fanId": "sim:fan-1", "controllerId": "sim:control-2" } ],
                  "thermalProfileId": "sim:profile/quiet"
                }
                """, TestContext.Current.CancellationToken);

            var persister = new TinyFanControlAppPersister(stateFilePath);
            var state = await persister.RehydrateAsync([], [], TestContext.Current.CancellationToken);
            await persister.PersistAsync(state, TestContext.Current.CancellationToken);

            Assert.Equal("sim:profile/quiet", state.ThermalProfileId);
            Assert.DoesNotContain("fanControllerMappings", await File.ReadAllTextAsync(stateFilePath, TestContext.Current.CancellationToken));
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    [Fact]
    public async Task PersistAsync_WritesSchemaVersionThreeWhichIsReadBackUnchanged()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            var persister = new TinyFanControlAppPersister(stateFilePath);
            var fan = new FanDevice("sim:fan") { FanController = new DutyController("sim:fan") };
            var sensor = new TemperatureSensor("sim:temperature");
            var curve = new FanCurve("Case", sensor, [fan], [(30f, 25)]);

            await persister.PersistAsync(new TinyFanControlState([curve], [], null), TestContext.Current.CancellationToken);
            var rehydrated = await persister.RehydrateAsync([fan], [sensor], TestContext.Current.CancellationToken);

            Assert.Contains("\"schemaVersion\": 3",await File.ReadAllTextAsync(stateFilePath, TestContext.Current.CancellationToken));
            Assert.Equal("sim:fan", Assert.Single(Assert.Single(rehydrated.FanCurves).Fans).Id);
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
            var persister = new TinyFanControlAppPersister(stateFilePath);

            await persister.PersistAsync(new TinyFanControlState([], ["sim:case"], "sim:profile/quiet"), TestContext.Current.CancellationToken);

            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(stateFilePath, TestContext.Current.CancellationToken));
            var root = document.RootElement;
            Assert.Equal(3, root.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("auto", root.GetProperty("fanModes").GetProperty("sim:case").GetString());
            Assert.Equal("sim:profile/quiet", root.GetProperty("thermalProfileId").GetString());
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
            var persister = new TinyFanControlAppPersister(stateFilePath);
            var sensor = new TemperatureSensor("sim:temperature");

            await persister.PersistAsync(new TinyFanControlState([], ["sim:case"], "sim:profile/quiet"), TestContext.Current.CancellationToken);

            var rehydrated = await persister.RehydrateAsync(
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
            var persister = new TinyFanControlAppPersister(stateFilePath);
            var sensor = new TemperatureSensor("sim:temperature");

            await persister.PersistAsync(new TinyFanControlState([], ["sim:gone"], null), TestContext.Current.CancellationToken);

            var rehydrated = await persister.RehydrateAsync(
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
            await new TinyFanControlAppPersister(stateFilePath).PersistAsync(
                new TinyFanControlState([mixed, dell, doomed], ["dell:auto"], null),
                token);

            // Without Dell, the user deletes a curve and saves twice.
            var persister = new TinyFanControlAppPersister(stateFilePath);
            var partial = await persister.RehydrateAsync(lhmFans, [cpu], token);
            Assert.Equal(["Mixed", "Doomed"], partial.FanCurves.Select(curve => curve.Name));
            partial = partial with { FanCurves = [mixed.WithFans([lhmFans[0]])] };
            await persister.PersistAsync(partial, token);
            await persister.PersistAsync(partial, token);

            var whole = await new TinyFanControlAppPersister(stateFilePath).RehydrateAsync([.. lhmFans, .. dellFans], [cpu, ambient], token);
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
                  "schemaVersion": 3,
                  "curves": [],
                  "fanModes": { "SIM:CASE": "auto" }
                }
                """, TestContext.Current.CancellationToken);

            var rehydrated = await new TinyFanControlAppPersister(stateFilePath).RehydrateAsync(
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

    [Fact]
    public async Task RehydrateAsync_LoadsAVersionTwoFile()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stateFilePath)!);
            await File.WriteAllTextAsync(stateFilePath, """
                {
                  "schemaVersion": 2,
                  "curves": [
                    { "id": "6f0c3a52-58b6-4f7e-9a51-1d6c0f6a2c02", "name": "Case", "sensorId": "sim:temperature",
                      "fanIds": [ "sim:fan-1" ], "temperatureHysteresisC": 1, "probeIntervalMs": 2000,
                      "points": [ { "temperatureC": 30, "percentage": 25 }, { "temperatureC": 70, "percentage": 90 } ] }
                  ]
                }
                """, TestContext.Current.CancellationToken);

            var controller = new DutyController("sim:control-1") { SetDutyHandler = (_, _) => Task.CompletedTask };
            var sensor = new TemperatureSensor("sim:temperature");

            var rehydrated = await new TinyFanControlAppPersister(stateFilePath).RehydrateAsync(
                [new FanDevice("sim:fan-1") { FanController = controller }],
                [sensor],
                TestContext.Current.CancellationToken);

            var curve = Assert.Single(rehydrated.FanCurves);
            Assert.Equal(Guid.Parse("6f0c3a52-58b6-4f7e-9a51-1d6c0f6a2c02"), curve.Id);
            Assert.Equal("Case", curve.Name);
            Assert.Equal("sim:temperature", curve.Sensor.Id);
            Assert.Equal("sim:fan-1", Assert.Single(curve.Fans).Id);

            // Version 2 predates fan modes and thermal profiles.
            Assert.Empty(rehydrated.AutoFanIds);
            Assert.Null(rehydrated.ThermalProfileId);
        }
        finally
        {
            DeleteTempStateFile(stateFilePath);
        }
    }

    [Fact]
    public async Task PersistAsync_RewritesAVersionTwoFileAsVersionThree()
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stateFilePath)!);
            await File.WriteAllTextAsync(stateFilePath, """
                {
                  "schemaVersion": 2,
                  "curves": [
                    { "id": "6f0c3a52-58b6-4f7e-9a51-1d6c0f6a2c02", "name": "Case", "sensorId": "sim:temperature",
                      "fanIds": [ "sim:fan-1" ], "temperatureHysteresisC": 1, "probeIntervalMs": 2000,
                      "points": [ { "temperatureC": 30, "percentage": 25 }, { "temperatureC": 70, "percentage": 90 } ] }
                  ]
                }
                """, TestContext.Current.CancellationToken);

            var persister = new TinyFanControlAppPersister(stateFilePath);
            var controller = new DutyController("sim:control-1") { SetDutyHandler = (_, _) => Task.CompletedTask };
            var sensor = new TemperatureSensor("sim:temperature");

            var rehydrated = await persister.RehydrateAsync(
                [new FanDevice("sim:fan-1") { FanController = controller }],
                [sensor],
                TestContext.Current.CancellationToken);

            await persister.PersistAsync(rehydrated, TestContext.Current.CancellationToken);

            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(stateFilePath, TestContext.Current.CancellationToken));
            var root = document.RootElement;
            Assert.Equal(3, root.GetProperty("schemaVersion").GetInt32());

            var savedCurve = Assert.Single(root.GetProperty("curves").EnumerateArray());
            Assert.Equal(Guid.Parse("6f0c3a52-58b6-4f7e-9a51-1d6c0f6a2c02"), savedCurve.GetProperty("id").GetGuid());
            Assert.Equal("Case", savedCurve.GetProperty("name").GetString());
            Assert.Equal("sim:temperature", savedCurve.GetProperty("sensorId").GetString());
            Assert.Equal("sim:fan-1", Assert.Single(savedCurve.GetProperty("fanIds").EnumerateArray()).GetString());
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
    [InlineData("""{ "schemaVersion": 3, "curves": [ { "id": """)]
    public async Task RehydrateAsync_StartsAfreshAndKeepsAFileThatCannotBeRead(string contents)
    {
        var stateFilePath = GetTempStateFilePath();

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stateFilePath)!);
            await File.WriteAllTextAsync(stateFilePath, contents, TestContext.Current.CancellationToken);
            var persister = new TinyFanControlAppPersister(stateFilePath);

            var state = await persister.RehydrateAsync([], [], TestContext.Current.CancellationToken);
            await persister.PersistAsync(state, TestContext.Current.CancellationToken);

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
            var gpu = new TemperatureSensor("lhm:gpu");
            var lhmFan = ControllableFan("lhm:fan");
            var ecFan = ControllableFan("ec:fan/0");
            Directory.CreateDirectory(Path.GetDirectoryName(stateFilePath)!);
            await File.WriteAllTextAsync(stateFilePath, $$"""
                {
                  "schemaVersion": 3,
                  "curves": [
                    { "id": "{{Guid.NewGuid()}}", "name": "CPU", "sensorId": "lhm:cpu", "fanIds": [ "lhm:fan", "ec:fan/0" ], "temperatureHysteresisC": 1, "probeIntervalMs": 2000,
                      "points": [ { "temperatureC": 20, "percentage": 30 } ] }
                  ],
                  "fanCurves": [
                    { "fanId": "ec:fan/1", "sensorId": "lhm:gpu", "temperatureHysteresisC": 1, "probeIntervalMs": 2000, "points": [ { "temperatureC": 40, "percentage": 50 } ] }
                  ]
                }
                """, token);

            // The embedded controller's fans are there, but only monitored: the user saves twice meanwhile.
            var persister = new TinyFanControlAppPersister(stateFilePath);
            var monitored = await persister.RehydrateAsync([lhmFan, new FanDevice("ec:fan/0"), new FanDevice("ec:fan/1")], [cpu, gpu], token);
            Assert.Equal(["lhm:fan"], Assert.Single(monitored.FanCurves).Fans.Select(fan => fan.Id));
            await persister.PersistAsync(monitored, token);
            await persister.PersistAsync(monitored, token);

            var controlled = await new TinyFanControlAppPersister(stateFilePath).RehydrateAsync([lhmFan, ecFan, ControllableFan("ec:fan/1")], [cpu, gpu], token);
            Assert.Equal(["lhm:fan", "ec:fan/0"], controlled.FanCurves.First().Fans.Select(fan => fan.Id));
            Assert.Equal(("ec:fan/1", "lhm:gpu"), (Assert.Single(controlled.FanCurves.Last().Fans).Id, controlled.FanCurves.Last().Sensor.Id));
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
            await new TinyFanControlAppPersister(stateFilePath).PersistAsync(new TinyFanControlState([moved, deleted], [], null), token);

            // While both are only monitored, the user deletes a curve, and another curve takes the first fan.
            var persister = new TinyFanControlAppPersister(stateFilePath);
            var monitored = await persister.RehydrateAsync([lhmFan, new FanDevice("ec:fan/0"), new FanDevice("ec:fan/1")], [cpu], token);
            var taker = new FanCurve("Taker", cpu, [ecFans[0]], [(20f, 60)]);
            await persister.PersistAsync(monitored with { FanCurves = [monitored.FanCurves.First(), taker] }, token);

            var controlled = await new TinyFanControlAppPersister(stateFilePath).RehydrateAsync([lhmFan, .. ecFans], [cpu], token);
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
