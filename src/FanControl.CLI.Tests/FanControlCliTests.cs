using System.Globalization;
using System.Reflection;
using FanControl.Diagnostics;
using FanControl.Ipc;
using Spectre.Console;
using Xunit;

namespace FanControl.CLI.Tests;

public sealed class FanControlCliTests
{
    private static readonly FanControlDto Duty = new(ControlKindDto.Duty, 100f, [], [], []);

    private readonly FakeDaemonClient service = new();
    private readonly StringWriter output = new();
    private readonly StringWriter error = new();

    /// <summary>The service alone drives the hardware and saves what the user chose. Others ask it to, through its pipe.</summary>
    [Fact]
    public void TheCommandLineReachesNothingButTheServicesPipe()
    {
        Assert.Equal(["FanControl.Diagnostics", "FanControl.Ipc"], OwnReferencesOf(typeof(FanControlCli).Assembly).Order());
        Assert.Equal(["FanControl.Ipc"], OwnReferencesOf(typeof(DiagnosticsFile).Assembly));
        Assert.Empty(OwnReferencesOf(typeof(IDaemonClient).Assembly));

        static IEnumerable<string?> OwnReferencesOf(Assembly assembly) => assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name)
            .Where(name => name?.StartsWith("FanControl.", StringComparison.Ordinal) is true);
    }

    [Fact]
    public async Task List_ShowsWhatDrivesEachKindOfFanAndItsOutput()
    {
        service.Snapshot = SnapshotOf(
            Fan("sim:case", Duty) with { CurrentSpeed = 901.6f, AppliedPercentage = 54.4f },
            Fan("sim:cpu-fan", new FanControlDto(ControlKindDto.Levels, 100f, [new FanLevelDto("Off", 0f), new FanLevelDto("Max", 100f)], [], []))
                with { AppliedPercentage = 100f, AppliedLevel = 1 },
            Fan("sim:gpu-fan", new FanControlDto(ControlKindDto.FirmwareCurve, 100f, [], [40f, 60f, 80f], [0, 0, 0])) with { UploadedTable = [20, 55, 90] },
            Fan("sim:exhaust", new FanControlDto(ControlKindDto.Boost, 50f, [], [], [])) with { AppliedPercentage = 20f },
            Fan("sim:pump", null));

        Assert.Equal(0, await RunAsync("list"));

        Assert.Equal([new RequestSnapshotMessage()], service.Sent);
        Assert.Equal(["sim:case", "The sim:case", "902 rpm", "Duty up to 100 %", "Curve", "54 %"], RowOf("sim:case"));
        Assert.Equal(["sim:cpu-fan", "The sim:cpu-fan", "N/A", "Levels: Off / Max", "Curve", "Max"], RowOf("sim:cpu-fan"));
        Assert.Equal(["sim:gpu-fan", "The sim:gpu-fan", "N/A", "Firmware curve, 3 steps 40–80 °C", "Curve", "table 20 55 90"], RowOf("sim:gpu-fan"));
        Assert.Equal(["sim:exhaust", "The sim:exhaust", "N/A", "Boost up to 50 %", "Curve", "+20 %"], RowOf("sim:exhaust"));
        Assert.Equal(["sim:pump", "The sim:pump", "N/A", "Monitor only", "", ""], RowOf("sim:pump"));
    }

    [Fact]
    public async Task List_ShowsAutoForAFanItsFirmwareRuns()
    {
        service.Snapshot = SnapshotOf(Fan("sim:case", Duty) with { Mode = FanModeDto.Auto });

        await RunAsync("list");

        Assert.Equal(["sim:case", "The sim:case", "N/A", "Duty up to 100 %", "Auto", "Auto"], RowOf("sim:case"));
    }

    [Fact]
    public async Task List_ShowsWhatADegradedFanRuns()
    {
        service.Snapshot = SnapshotOf(Fan("sim:case", Duty) with { AppliedPercentage = 60f, RunningPercentage = 0f });

        await RunAsync("list");

        Assert.Equal(["sim:case", "The sim:case", "N/A", "Duty up to 100 %", "Curve", "60 %, runs 0 % (degraded)"], RowOf("sim:case"));
    }

    [Fact]
    public async Task List_ShowsSensorsCurvesProfilesAndBackends()
    {
        service.Snapshot = new CurrentSnapshotMessage(
            [new CurrentSnapshotMessage.BackendDto("sim", ProbeResultDto.Supported, "Always there.")],
            [new CurrentSnapshotMessage.TemperatureSensorDto("sim:cpu", "CPU", "CPU", HardwareKindDto.Cpu, 52.26f)],
            [new CurrentSnapshotMessage.FanCurveDto("curve-1", "Quiet", "SIM:CPU", ["sim:case", "sim:gone"], 1f, 2000, 47.5f, 52f, [new CurvePointDto(30f, 25), new CurvePointDto(50.5f, 70)])],
            [Fan("sim:case", Duty)],
            [new CurrentSnapshotMessage.ThermalProfileDto("sim:profile/quiet", "Quiet", true), new CurrentSnapshotMessage.ThermalProfileDto("sim:profile/fast", "Fast", false)]);

        await RunAsync("list");

        Assert.Equal(["sim:cpu", "CPU", "52.3 °C"], RowOf("sim:cpu"));
        Assert.Equal(
            ["curve-1", "Quiet", "The sim:case (sim:case), sim:gone", "CPU (SIM:CPU)", "2000 ms", "52.3 °C", "47.50%", "30.0°C→25%, 50.5°C→70%"],
            RowOf("curve-1"));
        Assert.Equal(["sim:profile/quiet", "Quiet", "●"], RowOf("sim:profile/quiet"));
        Assert.Equal(["sim:profile/fast", "Fast", ""], RowOf("sim:profile/fast"));
        Assert.Equal(["sim", "Supported", "Always there."], RowOf("sim"));
        Assert.Contains("Total: 1 fans, 1 sensors, 1 curves, 2 thermal profiles", output.ToString());
    }

    [Fact]
    public async Task List_ShowsNamesWithBracketsAsTheyAre()
    {
        service.Snapshot = new CurrentSnapshotMessage(
            [new CurrentSnapshotMessage.BackendDto("[b]", ProbeResultDto.Unsupported, "[why]")],
            [new CurrentSnapshotMessage.TemperatureSensorDto("[s]", "[sensor]", "", HardwareKindDto.Other, null)],
            [new CurrentSnapshotMessage.FanCurveDto("[c]", "[curve]", "[s]", ["[f]"], 0f, 1000, null, null, [])],
            [Fan("[f]", new FanControlDto(ControlKindDto.Levels, 100f, [new FanLevelDto("[off]", 0f), new FanLevelDto("[max]", 100f)], [], [])) with { AppliedLevel = 0 }],
            [new CurrentSnapshotMessage.ThermalProfileDto("[p]", "[profile]", false)]);

        Assert.Equal(0, await RunAsync("list"));

        Assert.Equal(["[f]", "The [f]", "N/A", "Levels: [off] / [max]", "Curve", "[off]"], RowOf("[f]"));
        Assert.Equal(["[s]", "[sensor]", "N/A"], RowOf("[s]"));
        Assert.Equal(["[c]", "[curve]", "The [f] ([f])", "[sensor] ([s])", "1000 ms", "N/A", "N/A", ""], RowOf("[c]"));
        Assert.Equal(["[p]", "[profile]", ""], RowOf("[p]"));
        Assert.Equal(["[b]", "Unsupported", "[why]"], RowOf("[b]"));
    }

    [Fact]
    public async Task ListWatch_AsksAgainUntilItIsInterrupted()
    {
        using var interrupt = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        service.OnRequest = count =>
        {
            if (count == 3) interrupt.Cancel();
        };

        Assert.Equal(130, await RunAsync(interrupt.Token, "list", "--watch", "--interval", "1"));

        Assert.Equal(3, service.Sent.Count);
        Assert.Empty(error.ToString());
    }

    [Fact]
    public async Task AttachCurve_SendsTheWholeCurve()
    {
        Assert.Equal(0, await RunAsync(
            "attach-curve", "--fan-id", "sim:case", "--fan-id", "sim:exhaust", "--sensor-id", "sim:cpu", "--name", "[Case]",
            "--points", "30:25,50.5:70", "--hysteresis-c", "1.5", "--probe-interval-ms", "500"));

        var curve = Assert.IsType<SaveFanCurveMessage>(Assert.Single(service.Sent));
        Assert.True(Guid.TryParse(curve.CurveId, out _));
        Assert.Equal(("[Case]", "sim:cpu", 1.5f, 500), (curve.Name, curve.SensorId, curve.TemperatureHysteresisC, curve.ProbeIntervalMs));
        Assert.Equal(["sim:case", "sim:exhaust"], curve.FanIds);
        Assert.Equal([new CurvePointDto(30f, 25), new CurvePointDto(50.5f, 70)], curve.Points);
        Assert.Contains($"Created curve [Case] ({curve.CurveId}) for fans sim:case, sim:exhaust using sensor sim:cpu", output.ToString());
    }

    [Fact]
    public async Task AttachCurve_HasNoHysteresisAndTheUsualProbeIntervalByDefault()
    {
        await RunAsync("attach-curve", "--fan-id", "sim:case", "--sensor-id", "sim:cpu", "--name", "Case", "--points", "30:25");

        var curve = Assert.IsType<SaveFanCurveMessage>(Assert.Single(service.Sent));
        Assert.Equal((0f, 2000), (curve.TemperatureHysteresisC, curve.ProbeIntervalMs));
    }

    [Fact]
    public async Task AttachCurve_LeavesNamingTheCurveToTheService()
    {
        await RunAsync("attach-curve", "--fan-id", "sim:case", "--sensor-id", "sim:cpu", "--points", "30:25");

        Assert.Empty(Assert.IsType<SaveFanCurveMessage>(Assert.Single(service.Sent)).Name);
        Assert.Contains("Created curve Named by the service (", output.ToString());
    }

    [Theory]
    [InlineData("auto", FanModeDto.Auto, "Fan The sim:case (sim:case) is left to its firmware (Auto).")]
    [InlineData("CURVE", FanModeDto.Curve, "Fan The sim:case (sim:case) now follows its curve.")]
    public async Task FanMode_SendsTheMode(string mode, FanModeDto expected, string answer)
    {
        service.Snapshot = SnapshotOf(Fan("sim:case", Duty));

        Assert.Equal(0, await RunAsync("fan-mode", "--fan-id", "sim:case", "--mode", mode));

        Assert.Equal([new SetFanModeMessage("sim:case", expected)], service.Sent);
        Assert.Equal(answer, output.ToString().Trim());
    }

    [Fact]
    public async Task ThermalProfile_SendsTheProfile()
    {
        service.Snapshot = service.Snapshot with { Profiles = [new CurrentSnapshotMessage.ThermalProfileDto("sim:profile/quiet", "Quiet [eco]", true)] };

        Assert.Equal(0, await RunAsync("thermal-profile", "--id", "sim:profile/quiet"));

        Assert.Equal([new SetThermalProfileMessage("sim:profile/quiet")], service.Sent);
        Assert.Equal("Selected thermal profile Quiet [eco].", output.ToString().Trim());
    }

    [Fact]
    public async Task Diagnostics_SavesTheFileEvenWithoutTheService()
    {
        service.Failure = new DaemonException("The Fan Control service isn't answering.");
        var path = Path.Combine(Path.GetTempPath(), $"fancontrol-cli-tests-{Guid.NewGuid():N}.zip");
        try
        {
            Assert.Equal(0, await RunAsync("diagnostics", "--output", path));

            Assert.Contains($"Saved {path}.", output.ToString());
            Assert.True(File.Exists(path));
            Assert.Empty(error.ToString());
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Where Windows writes one and a half as 1,5, reading 1.5 its way would make it 15.</summary>
    [Fact]
    public async Task NumbersAreTheSameInEveryLocale()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        service.Snapshot = service.Snapshot with { Sensors = [new CurrentSnapshotMessage.TemperatureSensorDto("sim:cpu", "CPU", "CPU", HardwareKindDto.Cpu, 52.5f)] };

        await RunAsync("attach-curve", "--fan-id", "sim:case", "--sensor-id", "sim:cpu", "--name", "Case", "--points", "30:25,50.5:70", "--hysteresis-c", "1.5");
        await RunAsync("list");

        var curve = service.Sent.OfType<SaveFanCurveMessage>().Single();
        Assert.Equal([new CurvePointDto(30f, 25), new CurvePointDto(50.5f, 70)], curve.Points);
        Assert.Equal(1.5f, curve.TemperatureHysteresisC);
        Assert.Equal(["sim:cpu", "CPU", "52.5 °C"], RowOf("sim:cpu"));
    }

    [Fact]
    public async Task AFailureIsItsSentenceOnStderr()
    {
        service.Failure = new DaemonException("Fan 'sim:pump' is not controllable.");

        Assert.Equal(1, await RunAsync("fan-mode", "--fan-id", "sim:pump", "--mode", "auto"));

        Assert.Equal(service.Failure.Message + Environment.NewLine, error.ToString());
        Assert.Empty(output.ToString());
    }

    [Theory]
    [InlineData("Invalid point '30'. Use temp:percent format.", "attach-curve", "--fan-id", "f", "--sensor-id", "s", "--points", "30")]
    [InlineData("Invalid temperature 'hot' in point 'hot:25'.", "attach-curve", "--fan-id", "f", "--sensor-id", "s", "--points", "hot:25")]
    [InlineData("Invalid percentage '2.5' in point '30:2.5'.", "attach-curve", "--fan-id", "f", "--sensor-id", "s", "--points", "30:2.5")]
    [InlineData("--interval must be a whole number greater than 0.", "list", "--watch", "--interval", "0")]
    [InlineData("--interval must be a whole number greater than 0.", "list", "--watch", "--interval", "often")]
    [InlineData("Argument 'loud' not recognized.", "fan-mode", "--fan-id", "f", "--mode", "loud")]
    [InlineData("--id", "thermal-profile")]
    public async Task ABadOptionIsToldOnStderrWithoutAskingTheService(string expected, params string[] args)
    {
        Assert.Equal(1, await RunAsync(args));

        Assert.Contains(expected, error.ToString());
        Assert.Empty(output.ToString());
        Assert.Empty(service.Sent);
    }

    private static CurrentSnapshotMessage SnapshotOf(params CurrentSnapshotMessage.FanDeviceDto[] fans) => new([], [], [], fans, []);

    private static CurrentSnapshotMessage.FanDeviceDto Fan(string id, FanControlDto? control) =>
        new(id, $"The {id}", "Simulation", HardwareKindDto.Other, control, FanModeDto.Curve, null, null, null, null, null);

    private Task<int> RunAsync(params string[] args) => RunAsync(TestContext.Current.CancellationToken, args);

    private Task<int> RunAsync(CancellationToken cancellationToken, params string[] args)
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(output),
        });
        console.Profile.Width = 250; // no cell wraps

        return FanControlCli.RunAsync(args, service, console, error, cancellationToken);
    }

    /// <summary>The cells of the printed table row whose first cell is <paramref name="id"/>.</summary>
    private string[] RowOf(string id) => output.ToString()
        .Split('\n')
        .Select(line => line.Trim().Trim('│', '|').Split('│', '|').Select(cell => cell.Trim()).ToArray())
        .Single(cells => cells[0] == id);
}
