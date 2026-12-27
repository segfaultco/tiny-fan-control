using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;
using TinyFanControl.Perf.Scenarios;

namespace TinyFanControl.Perf;

/// <summary>
/// The verification loop: builds the service and the app, runs every test project and the scenarios that measure what
/// recurs every tick (the service alone, beside the app in the tray, beside its open window, and on real hardware),
/// keeps each metric's median over the runs, and compares it with this machine's committed baseline. Each scenario runs
/// in a process of its own, so one run's state never reaches the next.
/// </summary>
/// <remarks>
/// Real hardware shows more when elevated, so idle-tick only compares with a baseline measured at the same elevation.
/// Exits 1 when the build or a test fails, when a scenario can't measure, or when a metric regressed.
/// </remarks>
internal sealed partial class Verify : IScenario
{
    /// <summary>Metrics that depend on what this machine's hardware shows, which depends on elevation too.</summary>
    private const string RealHardware = "idle-tick.";

    /// <summary>How far above the baseline a metric may go: the larger of an amount and a percentage. Others never fail.</summary>
    private static readonly Dictionary<string, (decimal Amount, decimal Percent)> Tolerances = new()
    {
        ["alloc_bytes_per_tick"] = (8, 0),
        ["cpu_mcycles_per_tick"] = (0, 20),
        ["wakeups_per_tick"] = (0.5m, 20),
        ["hw_updates_per_tick"] = (0.1m, 0),
        ["private_mb"] = (2, 5),
        ["threads"] = (2, 0),
        ["handles"] = (20, 0),

        // Opening and closing the window must not grow the app: any lasting growth per cycle adds up for good.
        ["private_mb_per_cycle"] = (0.5m, 0),
        ["handles_per_cycle"] = (2, 0),
        ["threads_per_cycle"] = (0.5m, 0),
    };

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

#if DEBUG
    private static readonly bool DebugBuild = true;
#else
    private static readonly bool DebugBuild = false;
#endif

    public string Name => "verify";

    public string Usage => "[--runs 3] [--warmup-s 60] [--seconds 60] [--label local] [--update-baseline] [--baseline <json>] [--result <json>]";

    public string Description => "The verification loop: build, test, measure what recurs every tick, compare with the baseline.";

    public async Task<int> RunAsync(Options options, Report report)
    {
        if (DebugBuild)
            throw new UsageException("A Debug build would measure Debug code: dotnet run --project src/TinyFanControl.Perf -c Release -- verify");

        var runs = options.Int("runs", 3);
        var warmup = options.Int("warmup-s", 60, min: ServiceScenario.MinWarmupSeconds);
        var window = options.Int("seconds", 60);
        var label = options.String("label") ?? "local";
        var updateBaseline = options.Flag("update-baseline");
        var resultPath = options.String("result") is { } given ? Path.GetFullPath(given) : null;
        if (!LabelPattern().IsMatch(label)) throw new UsageException("--label takes letters, digits, '.', '_' and '-'.");

        var repo = FindRepo();
        var givenBaseline = options.String("baseline") is { } path ? Path.GetFullPath(path) : null;
        var baselines = Path.Combine(repo, ".issue", "measurements", "baselines");

        try
        {
            var dirty = resultPath is not null
                ? Read(resultPath).RootElement.GetProperty("dirty").GetBoolean()
                : Run("git", ["status", "--porcelain"], repo, capture: true).Length > 0;
            if (updateBaseline && dirty)
                throw new UsageException("A baseline must come from a commit: this checkout, or the result, has uncommitted changes.");

            resultPath ??= await MeasureAsync(repo, label, dirty, runs, warmup, window);

            // Each machine has a baseline of its own. Until this one has, another machine's still checks allocations.
            string cpu;
            using (var result = Read(resultPath)) cpu = Text(result.RootElement, "machine", "cpu");
            var baselinePath = givenBaseline ?? Path.Combine(baselines, $"{MachineKey(cpu)}.json");
            var regressions = Compare(resultPath, givenBaseline is null && !File.Exists(baselinePath)
                ? NewestBaseline(baselines) ?? baselinePath
                : baselinePath);

            if (updateBaseline)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(baselinePath)!);
                File.Copy(resultPath, baselinePath, overwrite: true);
                Console.WriteLine($"\nThe baseline is now this result: {baselinePath}");
            }

            if (regressions == 0) return 0;
            Console.WriteLine($"\nRegressed metrics: {regressions}.");
            return 1;
        }
        catch (VerifyException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    private static async Task<string> MeasureAsync(string repo, string label, bool dirty, int runs, int warmup, int window)
    {
        var run = Path.Combine(repo, "artifacts", "verify", $"{DateTime.Now.ToString("yyyyMMdd-HHmmss", Invariant)}-{label}");
        Directory.CreateDirectory(run);

        Console.WriteLine("== building src/TinyFanControl.Service");
        Run(Dotnet, ["build", "src/TinyFanControl.Service", "-c", "Release", "-v:quiet", "-nologo"], repo);

        // The app builds per platform, into bin/<platform>/Release/<tfm>/<rid>.
        var (platform, rid) = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? ("ARM64", "win-arm64") : ("x64", "win-x64");
        Console.WriteLine("== building src/TinyFanControl.WinUI3");
        Run(Dotnet, ["build", "src/TinyFanControl.WinUI3", "-c", "Release", $"-p:Platform={platform}", "-v:quiet", "-nologo"], repo);
        var appExe = Directory.GetFiles(Path.Combine(repo, "src", "TinyFanControl.WinUI3", "bin", platform, "Release"), "TinyFanControl.WinUI3.exe", SearchOption.AllDirectories)
            .SingleOrDefault(path => Path.GetFileName(Path.GetDirectoryName(path)) == rid)
            ?? throw new VerifyException($"The app's build left no TinyFanControl.WinUI3.exe for {rid}.");

        var tests = (Passed: 0, Skipped: 0);
        foreach (var project in Directory.GetFiles(Path.Combine(repo, "src"), "*.Tests.csproj", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(project);
            Console.WriteLine($"== testing {name}");
            Run(Dotnet, ["test", "--project", project, "-c", "Release", "--results-directory", run, "--report-xunit-trx", "--report-xunit-trx-filename", $"{name}.trx"], repo);

            var counters = XDocument.Load(Path.Combine(run, $"{name}.trx")).Descendants().First(element => element.Name.LocalName == "Counters");
            tests.Passed += (int?)counters.Attribute("passed") ?? 0;
            tests.Skipped += (int?)counters.Attribute("notExecuted") ?? 0;
        }

        string[] timing = ["--warmup-s", $"{warmup}", "--seconds", $"{window}"];
        var serviceExe = Path.Combine(repo, "src", "TinyFanControl.Service", "bin", "Release", "net11.0", "TinyFanControl.Service.exe");
        string[] service = ["service", "--exe", serviceExe, .. timing];
        string[] app = ["app", "--service", serviceExe, "--exe", appExe, .. timing];
        var scenarios = new (string Name, string[] Args)[]
        {
            ("sim-tick", ["sim-tick"]),
            ("sim-tick-watched", ["sim-tick", "--watched"]),
            ("service", service),
            ("service-watched", [.. service, "--watched"]),
            ("tray", [.. app, "--tray"]),
            ("full-app", app),
            ("closed", [.. app, "--closed"]),
            ("window-cycles", ["app", "--service", serviceExe, "--exe", appExe, "--cycles", "10"]),
            ("idle-tick", ["idle-tick", .. timing]),
        };

        var samples = new OrderedDictionary<string, List<decimal>>(); // In the order the scenarios print them.
        for (var i = 1; i <= runs; i++)
        {
            foreach (var (name, args) in scenarios)
            {
                Console.WriteLine($"== {name} ({i}/{runs})");
                foreach (var line in Run(Environment.ProcessPath!, args, repo, capture: true).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    Console.WriteLine(line);

                    // Text, such as the sensor a curve follows, is only shown.
                    var separator = line.IndexOf('=');
                    if (separator < 0 || !decimal.TryParse(line[(separator + 1)..], NumberStyles.Float, Invariant, out var value)) continue;

                    var key = $"{name}.{line[..separator]}";
                    if (!samples.TryGetValue(key, out var values)) samples[key] = values = [];
                    values.Add(value);
                }
            }
        }

        var resultPath = Path.Combine(run, "result.json");
        using (var stream = File.Create(resultPath))
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            json.WriteStartObject();
            json.WriteString("label", label);
            json.WriteString("commit", Run("git", ["rev-parse", "HEAD"], repo, capture: true).Trim());
            json.WriteBoolean("dirty", dirty);
            json.WriteString("date", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", Invariant));

            json.WriteStartObject("machine");
            json.WriteString("cpu", CpuName());
            json.WriteNumber("cores", Environment.ProcessorCount);
            json.WriteNumber("osBuild", Environment.OSVersion.Version.Build);
            json.WriteString("dotnet", Environment.Version.ToString());
            json.WriteString("powerPlan", PowerPlan(repo));
            json.WriteBoolean("elevated", Environment.IsPrivilegedProcess);
            json.WriteEndObject();

            json.WriteStartObject("runs");
            json.WriteNumber("count", runs);
            json.WriteNumber("warmupSeconds", warmup);
            json.WriteNumber("windowSeconds", window);
            json.WriteBoolean("watchedUsesAppClient", true);
            json.WriteEndObject();

            json.WriteStartObject("tests");
            json.WriteNumber("passed", tests.Passed);
            json.WriteNumber("skipped", tests.Skipped);
            json.WriteEndObject();

            json.WriteStartObject("metrics");
            foreach (var (key, values) in samples) json.WriteNumber(key, Median(values));
            json.WriteEndObject();
            json.WriteEndObject();
        }

        await using (var end = new FileStream(resultPath, FileMode.Append)) end.WriteByte((byte)'\n');
        return resultPath;
    }

    /// <summary>Prints and saves the comparison with the baseline, and gets how many metrics regressed.</summary>
    private static int Compare(string resultPath, string baselinePath)
    {
        using var now = Read(resultPath);
        using var baseline = File.Exists(baselinePath) ? Read(baselinePath) : null;
        var nowRoot = now.RootElement;
        var baseRoot = baseline?.RootElement;

        var otherMachine = baseRoot is { } b1 && Text(b1, "machine", "cpu") != Text(nowRoot, "machine", "cpu");
        var baseElevated = baseRoot is { } b2 && Flag(b2, "machine", "elevated");
        var otherElevation = baseRoot is not null && baseElevated != Flag(nowRoot, "machine", "elevated");
        // Older runs opened a new pipe per poll, charging the service for a handshake every tick.
        var differentWatcher = baseRoot is { } b3
            && Flag(b3, "runs", "watchedUsesAppClient") != Flag(nowRoot, "runs", "watchedUsesAppClient");

        var regressions = 0;
        var rows = new List<string>();
        foreach (var metric in nowRoot.GetProperty("metrics").EnumerateObject())
        {
            var name = metric.Name;
            var kind = name[(name.LastIndexOf('.') + 1)..];
            if (otherMachine && (kind != "alloc_bytes_per_tick" || name.StartsWith(RealHardware, StringComparison.Ordinal))) continue;
            if (otherElevation && name.StartsWith(RealHardware, StringComparison.Ordinal)) continue;

            var value = metric.Value.GetDecimal();
            if (differentWatcher && name.StartsWith("service-watched.", StringComparison.Ordinal))
            {
                rows.Add($"| {name} | | {Format(value)} | | polling changed |");
                continue;
            }

            if (baseRoot?.GetProperty("metrics").TryGetProperty(name, out var old) != true)
            {
                rows.Add($"| {name} | | {Format(value)} | | |");
                continue;
            }

            var before = old.GetDecimal();
            var change = value - before;
            var verdict = "";
            if (Tolerances.TryGetValue(kind, out var tolerance))
            {
                var allowed = Math.Max(tolerance.Amount, before * tolerance.Percent / 100);
                verdict = change > allowed ? "**regressed**" : change < -allowed ? "improved" : "ok";
                if (change > allowed) regressions++;
            }

            var changeText = change.ToString("+0.###;-0.###;0", Invariant);
            if (before != 0) changeText += (change / before).ToString(" (+0.0%); (-0.0%); (0.0%)", Invariant);
            rows.Add($"| {name} | {Format(before)} | {Format(value)} | {changeText} | {verdict} |");
        }

        var note = baseRoot is not { } baseValue
            ? $"There is no baseline to compare with at {baselinePath}."
            : otherMachine
                ? $"The baseline is from another machine ({Text(baseValue, "machine", "cpu")}), so only allocations on simulated hardware compare."
                : $"The baseline is {Text(baseValue, "label")} at {Text(baseValue, "commit")}."
                    + (otherElevation ? $" It was measured {(baseElevated ? "elevated" : "unelevated")}, so idle-tick doesn't compare." : "");

        var tests = nowRoot.GetProperty("tests");
        var summary = new StringBuilder()
            .Append($"# {Text(nowRoot, "label")} at {Text(nowRoot, "commit")}")
            .Append(Flag(nowRoot, "dirty") ? " with uncommitted changes" : "").Append('\n')
            .Append('\n')
            .Append($"{note} {tests.GetProperty("passed").GetInt32()} tests passed, {tests.GetProperty("skipped").GetInt32()} skipped.\n")
            .Append('\n')
            .Append("| Metric | Baseline | Now | Change | Verdict |\n")
            .Append("|---|---:|---:|---:|---|\n")
            .AppendJoin('\n', rows).Append('\n')
            .ToString();

        Console.WriteLine($"\n{summary}");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(resultPath)!, "summary.md"), summary);
        return regressions;
    }

    /// <summary>The dotnet of the install this process runs on, else the one on the path.</summary>
    private static string Dotnet => File.Exists(Path.Combine(DotnetRoot(), "dotnet.exe")) ? Path.Combine(DotnetRoot(), "dotnet.exe") : "dotnet";

    /// <summary>
    /// Runs a program in <paramref name="directory"/> and throws when it fails. Its output goes to the console, or is
    /// returned with <paramref name="capture"/>. Child processes look for .NET where this one runs, not in the machine's
    /// own install, which may lack this version.
    /// </summary>
    private static string Run(string program, string[] args, string directory, bool capture = false)
    {
        var startInfo = new ProcessStartInfo(program, args) { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = capture };
        startInfo.Environment["DOTNET_ROOT"] = DotnetRoot();

        using var process = Process.Start(startInfo) ?? throw new VerifyException($"{program} did not start.");
        var output = capture ? process.StandardOutput.ReadToEnd() : "";
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new VerifyException($"{Path.GetFileName(program)} {string.Join(' ', args)} failed (exit {process.ExitCode}).");

        return output;
    }

    /// <summary>The .NET install this process runs on: the runtime's folder is shared/Microsoft.NETCore.App/&lt;version&gt; in it.</summary>
    private static string DotnetRoot() =>
        Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));

    /// <summary>The checkout this tfcperf was built from: the first folder above it with the solution in it.</summary>
    private static string FindRepo()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TinyFanControl.slnx"))) return directory.FullName;
        }

        throw new UsageException("tfcperf isn't inside a tinyfancontrol checkout.");
    }

    /// <summary>The name of a machine's baseline: its CPU, such as amd-ryzen-5-5600-6-core-processor.</summary>
    private static string MachineKey(string cpu) =>
        string.Join('-', NotAlphanumeric().Split(Trademark().Replace(cpu.ToLowerInvariant(), "")).Where(part => part.Length > 0)) is { Length: > 0 } key
            ? key
            : "unknown-cpu";

    /// <summary>The most recently measured baseline of any machine, if there is one.</summary>
    private static string? NewestBaseline(string baselines) =>
        Directory.Exists(baselines)
            ? Directory.EnumerateFiles(baselines, "*.json").MaxBy(path =>
            {
                using var baseline = Read(path);
                return Text(baseline.RootElement, "date");
            }, StringComparer.Ordinal)
            : null;

    private static string CpuName() =>
        (Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string ?? "").Trim();

    private static string PowerPlan(string repo) =>
        PlanName().Match(Run("powercfg", ["/getactivescheme"], repo, capture: true)) is { Success: true } match ? match.Groups[1].Value : "";

    /// <summary>The middle value, or the mean of the two middle ones.</summary>
    private static decimal Median(List<decimal> values)
    {
        var sorted = values.Order().ToArray();
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }

    private static string Format(decimal value) => value.ToString(Invariant);

    private static JsonDocument Read(string path) => JsonDocument.Parse(File.ReadAllText(path));

    private static string Text(JsonElement root, params string[] path) =>
        path.Aggregate(root, (element, name) => element.GetProperty(name)).GetString() ?? "";

    private static bool Flag(JsonElement root, params string[] path)
    {
        var element = root;
        foreach (var name in path)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element)) return false;
        }

        return element.ValueKind == JsonValueKind.True;
    }

    [GeneratedRegex(@"^[\w.-]+$")]
    private static partial Regex LabelPattern();

    [GeneratedRegex(@"\((.*)\)")]
    private static partial Regex PlanName();

    [GeneratedRegex(@"\((r|tm)\)")]
    private static partial Regex Trademark();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotAlphanumeric();

    private sealed class VerifyException(string message) : Exception(message);
}
