using System.Text;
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
    public async Task RehydrateAsync_SkipsFanCurveWhenSensorNoLongerExists()
    {
        var store = new AppStateStore(FilePath);
        var fan = ControllableFan("/gpu/fan/1");
        var fanCurve = new FanCurve("GPU", new TemperatureSensor("sensor-gpu"), [fan], [(20f, 30)]);

        await store.PersistAsync(new TinyFanControlState([fanCurve], [], null), TestContext.Current.CancellationToken);

        var rehydrated = await store.RehydrateAsync(
            [fan],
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
        FanDevice[] fans = [ControllableFan("fan-1"), ControllableFan("fan-2")];
        var sensor = new TemperatureSensor("sensor-cpu");
        var curve = new FanCurve("Case fans", sensor, fans, [(30f, 25), (70f, 90)], 2f, 1500);

        await store.PersistAsync(new TinyFanControlState([curve], [], null), TestContext.Current.CancellationToken);

        var rehydrated = await store.RehydrateAsync(
            [ControllableFan("fan-1"), ControllableFan("fan-2")],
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
    [InlineData("2147483647", "20", FanCurve.MaximumProbeIntervalMs, FanCurve.MaximumTemperatureHysteresisC)]
    public async Task RehydrateAsync_BringsACurveSavedPastTheLimitsWithinThem(string savedInterval, string savedHysteresis, int interval, float hysteresis)
    {
        var token = TestContext.Current.CancellationToken;
        var store = new AppStateStore(FilePath);
        var sensor = new TemperatureSensor("sensor-cpu");

        // A random id may hold a 1500 too, and would be edited with the interval.
        var curve = new FanCurve("CPU", sensor, [], [(20f, 30)], temperatureHysteresisC: 4.25f, probeIntervalMs: 1500, id: Guid.Empty);
        await store.PersistAsync(new TinyFanControlState([curve], [], null), token);
        var saved = await File.ReadAllTextAsync(FilePath, token);
        Assert.Contains("1500", saved);
        Assert.Contains("4.25", saved);
        await File.WriteAllTextAsync(FilePath, saved.Replace("1500", savedInterval).Replace("4.25", savedHysteresis), token);

        var restored = Assert.Single((await store.RehydrateAsync([], [sensor], token)).FanCurves);

        Assert.Equal(("CPU", interval, hysteresis), (restored.Name, restored.ProbeIntervalMs, restored.TemperatureHysteresisC));
    }

    [Fact]
    public async Task RehydrateAsync_ReducesACurveSavedWithTooManyPoints()
    {
        var token = TestContext.Current.CancellationToken;
        const string onePoint = "{ \"temperatureC\": 30, \"percentage\": 25 }";
        Assert.Contains(onePoint, GoodCurve);
        var points = string.Join(", ", Enumerable.Range(0, 100).Select(i => $"{{ \"temperatureC\": {i}, \"percentage\": {i} }}"));
        await File.WriteAllTextAsync(FilePath, State(GoodCurve.Replace(onePoint, points)), token);

        var state = await new AppStateStore(FilePath).RehydrateAsync([ControllableFan("fan-1")], [new TemperatureSensor("cpu")], token);

        var curve = Assert.Single(state.FanCurves);
        Assert.Equal(["fan-1"], curve.Fans.Select(fan => fan.Id));
        Assert.Equal(FanCurve.MaxPoints, curve.Points.Count);
        Assert.Equal(((0f, 0), (99f, 99)), (curve.Points[0], curve.Points[^1]));
    }

    [Fact]
    public async Task RehydrateAsync_LeavesOutCurvesPastTheLimitAndEverySaveKeepsThem()
    {
        var token = TestContext.Current.CancellationToken;
        var sensor = new TemperatureSensor("cpu");
        FanCurve[] curves = [.. Enumerable.Range(0, 66).Select(i => new FanCurve($"Curve {i}", sensor, [], [(20f, 30)]))];
        await new AppStateStore(FilePath).PersistAsync(new TinyFanControlState(curves, [], null), token);

        var store = new AppStateStore(FilePath);
        var state = await store.RehydrateAsync([], [sensor], token);
        Assert.Equal(curves[..64], state.FanCurves);
        await store.PersistAsync(state, token);
        Assert.Equal(66, await SavedCurveCount(token));

        // Once there is room, they are back.
        await store.PersistAsync(state with { FanCurves = curves[..62] }, token);
        Assert.Equal([.. curves[..62], .. curves[64..]], (await new AppStateStore(FilePath).RehydrateAsync([], [sensor], token)).FanCurves);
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

    /// <summary>Damaged entries of <c>curves</c>. None shares its id or its fan with <see cref="GoodCurve"/>.</summary>
    public static TheoryData<string> UnusableCurves =>
    [
        // null where a value should be
        Damaged("\"id\": \"3f2504e0-4f89-11d3-9a0c-0305e82c3302\"", "\"id\": null"),
        Damaged("\"Damaged\"", "null"),
        Damaged("\"cpu\"", "null"),
        Damaged("[ \"fan-2\" ]", "null"),
        Damaged("\"fan-2\"", "\"fan-2\", null"),
        Damaged("\"probeIntervalMs\": 2000", "\"probeIntervalMs\": null"),
        Damaged("[ { \"temperatureC\": 30, \"percentage\": 25 } ]", "null"),
        Damaged("{ \"temperatureC\": 30, \"percentage\": 25 }", "null"),
        Damaged("\"percentage\": 25", "\"percentage\": null"),

        // a wrong type
        "5",
        "\"curve\"",
        "[ null ]",
        Damaged("\"Damaged\"", "{ \"text\": \"Damaged\" }"),
        Damaged("[ \"fan-2\" ]", "\"fan-2\""),
        Damaged("\"temperatureC\": 30", "\"temperatureC\": \"warm\""),

        // something missing
        "{}",
        Damaged("\"id\": \"3f2504e0-4f89-11d3-9a0c-0305e82c3302\",", ""),
        Damaged("\"name\": \"Damaged\",", ""),
        Damaged("\"sensorId\": \"cpu\",", ""),
        Damaged(", \"percentage\": 25", ""),

        // text that isn't text: half a surrogate pair, which can't be written as a string again
        Damaged("Damaged", "\\uD800"),

        // what FanCurve refuses, also for a sensor that is gone: a number past float's range can't be written again
        Damaged("Damaged", " "),
        Damaged("{ \"temperatureC\": 30, \"percentage\": 25 }", ""),
        Damaged("\"temperatureHysteresisC\": 2", "\"temperatureHysteresisC\": -1"),
        Damaged("\"temperatureC\": 30", "\"temperatureC\": 1e999"),
        Damaged("\"temperatureC\": 30", "\"temperatureC\": 1e999").Replace("\"cpu\"", "\"gone\""),
    ];

    [Theory]
    [MemberData(nameof(UnusableCurves))]
    public async Task RehydrateAsync_LeavesOutACurveItCannotUseAndEverySaveKeepsIt(string damaged)
    {
        var token = TestContext.Current.CancellationToken;
        FanDevice[] fans = [ControllableFan("fan-1"), ControllableFan("fan-2")];
        await File.WriteAllTextAsync(FilePath, State(damaged, GoodCurve), token);

        // Three starts, with two saves each.
        for (var start = 0; start < 3; start++)
        {
            var store = new AppStateStore(FilePath);
            var state = await store.RehydrateAsync(fans, [new TemperatureSensor("cpu")], token);

            Assert.Equal(["Good"], state.FanCurves.Select(curve => curve.Name));
            Assert.Equal(["fan-1"], state.FanCurves.Single().Fans.Select(fan => fan.Id));
            Assert.Equal(["fan-3"], state.AutoFanIds);

            await store.PersistAsync(state, token);
            await store.PersistAsync(state, token);
        }

        Assert.Contains(damaged, await File.ReadAllTextAsync(FilePath, token));
        Assert.Equal(2, await SavedCurveCount(token));
        Assert.False(File.Exists($"{FilePath}.unreadable"));
    }

    /// <summary>An editor that saves in an old code page writes an ü that isn't UTF-8. It is the user's text all the same.</summary>
    [Fact]
    public async Task PersistAsync_KeepsTheBytesOfACurveThatIsNotUtf8()
    {
        var token = TestContext.Current.CancellationToken;
        var damaged = Damaged("Damaged", "L\u00fcfter");
        await File.WriteAllTextAsync(FilePath, State(damaged, GoodCurve), Encoding.Latin1, token);

        var store = new AppStateStore(FilePath);
        var state = await store.RehydrateAsync([ControllableFan("fan-1")], [new TemperatureSensor("cpu")], token);
        await store.PersistAsync(state, token);

        Assert.Single(state.FanCurves);
        Assert.Contains(damaged, await File.ReadAllTextAsync(FilePath, Encoding.Latin1, token));
    }

    [Fact]
    public async Task RehydrateAsync_DropsANullCurve()
    {
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(FilePath, State("null", GoodCurve), token);
        var store = new AppStateStore(FilePath);

        var state = await store.RehydrateAsync([ControllableFan("fan-1")], [new TemperatureSensor("cpu")], token);
        await store.PersistAsync(state, token);

        Assert.Single(state.FanCurves);
        Assert.Equal(1, await SavedCurveCount(token));
    }

    [Theory]
    [InlineData("""{ "curves": null, "fanModes": { "fan-3": "auto" }, "thermalProfileId": "quiet" }""", 0, 1)]
    [InlineData("""{ "fanModes": { "fan-3": "auto" }, "thermalProfileId": "quiet" }""", 0, 1)]
    [InlineData($$"""{ "curves": [ {{GoodCurve}} ], "fanModes": null, "thermalProfileId": "quiet" }""", 1, 0)]
    [InlineData($$"""{ "curves": [ {{GoodCurve}} ], "thermalProfileId": "quiet" }""", 1, 0)]
    public async Task RehydrateAsync_RestoresTheRestWhenCurvesOrFanModesAreNullOrMissing(string contents, int curves, int autoFans)
    {
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(FilePath, contents, token);

        var state = await new AppStateStore(FilePath).RehydrateAsync([ControllableFan("fan-1")], [new TemperatureSensor("cpu")], token);

        Assert.Equal((curves, autoFans, "quiet"), (state.FanCurves.Count, state.AutoFanIds.Count, state.ThermalProfileId));
    }

    [Fact]
    public async Task RehydrateAsync_GivesTheFansOfACurveItCannotUseToTheNextThatWantsThem()
    {
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(FilePath, State(Damaged("Damaged", " ").Replace("fan-2", "fan-1"), GoodCurve), token);

        var state = await new AppStateStore(FilePath).RehydrateAsync([ControllableFan("fan-1")], [new TemperatureSensor("cpu")], token);

        Assert.Equal(["fan-1"], Assert.Single(state.FanCurves).Fans.Select(fan => fan.Id));
    }

    public static TheoryData<string> UnusableCurvesWithAnId =>
    [
        Damaged("Damaged", " "),
        Damaged("\"fan-2\"", "null"),
        Damaged("Damaged", " ").Replace("\"id\"", "\"ID\""),
    ];

    /// <summary>One id, one curve: the one that works wins, and deleting it doesn't bring the damaged one back.</summary>
    [Theory]
    [MemberData(nameof(UnusableCurvesWithAnId))]
    public async Task PersistAsync_ForgetsACurveItCannotUseOnceAnotherHasItsId(string damaged)
    {
        var token = TestContext.Current.CancellationToken;
        var sensor = new TemperatureSensor("cpu");
        await File.WriteAllTextAsync(FilePath, State(damaged, GoodCurve), token);

        var store = new AppStateStore(FilePath);
        var state = await store.RehydrateAsync([], [sensor], token);
        var replacement = new FanCurve("Replacement", sensor, [], [(20f, 30)], id: Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3302"));
        await store.PersistAsync(state with { FanCurves = [.. state.FanCurves, replacement] }, token);

        Assert.Equal(2, await SavedCurveCount(token));
        var restored = await new AppStateStore(FilePath).RehydrateAsync([], [sensor], token);
        Assert.Equal(["Good", "Replacement"], restored.FanCurves.Select(curve => curve.Name));

        await store.PersistAsync(state, token);
        Assert.Equal(1, await SavedCurveCount(token));
    }

    /// <summary>The file can hold both already. Deleting the curve the user sees deletes that id, whether or not its sensor is there.</summary>
    [Theory]
    [InlineData("cpu", 0)]
    [InlineData("gone", 1)]
    public async Task RehydrateAsync_ForgetsACurveItCannotUseWhenAnotherHasItsId(string sensorId, int savedAfterDeletingAll)
    {
        var token = TestContext.Current.CancellationToken;
        var twin = DamagedCurve.Replace("Damaged", "Twin").Replace("\"cpu\"", $"\"{sensorId}\"");
        await File.WriteAllTextAsync(FilePath, State(Damaged("Damaged", " "), twin), token);

        var store = new AppStateStore(FilePath);
        var state = await store.RehydrateAsync([], [new TemperatureSensor("cpu")], token);
        await store.PersistAsync(state with { FanCurves = [] }, token);

        Assert.Equal(savedAfterDeletingAll, await SavedCurveCount(token));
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

    private const string GoodCurve =
        """{ "id": "3f2504e0-4f89-11d3-9a0c-0305e82c3301", "name": "Good", "sensorId": "cpu", "fanIds": [ "fan-1" ], "temperatureHysteresisC": 2, "probeIntervalMs": 2000, "points": [ { "temperatureC": 30, "percentage": 25 } ] }""";

    private const string DamagedCurve =
        """{ "id": "3f2504e0-4f89-11d3-9a0c-0305e82c3302", "name": "Damaged", "sensorId": "cpu", "fanIds": [ "fan-2" ], "temperatureHysteresisC": 2, "probeIntervalMs": 2000, "points": [ { "temperatureC": 30, "percentage": 25 } ] }""";

    /// <summary>A curve that would be fine but for <paramref name="damage"/> in place of <paramref name="part"/>.</summary>
    private static string Damaged(string part, string damage)
    {
        Assert.Contains(part, DamagedCurve);
        return DamagedCurve.Replace(part, damage);
    }

    private static string State(params string[] curves) =>
        $$"""{ "curves": [ {{string.Join(", ", curves)}} ], "fanModes": { "fan-3": "auto" } }""";

    private async Task<int> SavedCurveCount(CancellationToken token)
    {
        using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(FilePath, token));
        return document.RootElement.GetProperty("curves").GetArrayLength();
    }

    private static FanDevice ControllableFan(string id) => new(id) { FanController = new DutyController($"control-{id}") };
}
