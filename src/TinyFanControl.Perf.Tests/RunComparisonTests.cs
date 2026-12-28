using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace TinyFanControl.Perf.Tests;

public sealed class RunComparisonTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();

    public void Dispose() => directory.Delete(recursive: true);

    private const string Sample = """
        {
          "label": "test", "commit": "abc", "dirty": false,
          "machine": {
            "cpu": "Example", "cores": 8, "powerPlan": "Balanced", "elevated": false,
            "benchmarkId": "11111111-1111-4111-8111-111111111111"
          },
          "runs": { "warmupSeconds": 60, "windowSeconds": 60, "watchedUsesAppClient": true },
          "tests": { "passed": 1, "skipped": 0 },
          "metrics": { "service.private_mb": 10, "sim-tick.alloc_bytes_per_tick": 0 }
        }
        """;

    [Theory]
    [InlineData("warmupSeconds", "15", "warm-up duration changed")]
    [InlineData("windowSeconds", "10", "measurement window changed")]
    [InlineData("windowSeconds", "null", "measurement window unknown")]
    [InlineData("powerPlan", "\"Saver\"", "power plan changed")]
    [InlineData("powerPlan", "\"\"", "power plan unknown")]
    [InlineData("cores", "4", "processor count changed")]
    [InlineData("cpu", "\"Other\"", "CPU changed")]
    [InlineData("benchmarkId", "\"22222222-2222-4222-8222-222222222222\"", "benchmark ID changed")]
    [InlineData("benchmarkId", null, "benchmark ID unknown")]
    public void IncompatibleRunsStillCompareSimulatedAllocations(string key, string? value, string reason)
    {
        var comparison = Comparison(key, value);
        Assert.Equal(reason, comparison.SkipReason("service.cpu_mcycles_per_tick"));
        Assert.Equal(reason, comparison.SkipReason("full-app.app.private_mb"));
        Assert.Equal(reason, comparison.SkipReason("idle-tick.alloc_bytes_per_tick"));
        Assert.Null(comparison.SkipReason("sim-tick.alloc_bytes_per_tick"));
        Assert.Null(comparison.SkipReason("sim-tick-watched.alloc_bytes_per_tick"));
    }

    [Fact]
    public void OnlyAffectedScenariosSkip()
    {
        var shorter = Comparison("windowSeconds", "10");
        Assert.Null(shorter.SkipReason("window-cycles.handles_per_cycle"));
        Assert.Null(shorter.SkipReason("sim-tick.ticks"));
        var elevated = Comparison("elevated", "true");
        Assert.Equal("elevation changed", elevated.SkipReason("idle-tick.private_mb"));
        Assert.Null(elevated.SkipReason("service.private_mb"));
        var legacy = Comparison("watchedUsesAppClient", null);
        Assert.Equal("polling changed", legacy.SkipReason("service-watched.handles"));
        Assert.Null(legacy.SkipReason("service.handles"));
    }

    [Fact]
    public void SummaryCountsOnlyComparableRegressions()
    {
        var baseline = Path.Combine(directory.FullName, "baseline.json");
        var result = Path.Combine(directory.FullName, "result.json");
        File.WriteAllText(baseline, Sample);
        var worse = Sample.Replace("private_mb\": 10", "private_mb\": 20").Replace("per_tick\": 0", "per_tick\": 32");
        File.WriteAllText(result, worse);
        Assert.Equal(2, Verify.Compare(result, baseline));
        File.WriteAllText(result, worse.Replace("Balanced", "Saver"));
        Assert.Equal(1, Verify.Compare(result, baseline));
        var summary = File.ReadAllText(Path.Combine(directory.FullName, "summary.md"));
        Assert.Contains("| service.private_mb | | 20 | | skipped (power plan changed) |", summary);
        Assert.Contains("| sim-tick.alloc_bytes_per_tick | 0 | 32 | +32 | **regressed** |", summary);
    }

    [Fact]
    public void BenchmarkIdIsLocalAndStable()
    {
        var id = Verify.BenchmarkId(directory.FullName);
        Assert.Equal(id, Verify.BenchmarkId(directory.FullName));
        Assert.NotEqual(id, Verify.BenchmarkId(Path.Combine(directory.FullName, "other")));
    }

    private static RunComparison Comparison(string key, string? value)
    {
        var baseline = JsonNode.Parse(Sample)!;
        var group = (baseline["machine"]![key] is null ? baseline["runs"] : baseline["machine"])!.AsObject();
        if (value is null) group.Remove(key);
        else group[key] = JsonNode.Parse(value);
        return new RunComparison(JsonElement.Parse(baseline.ToJsonString()), JsonElement.Parse(Sample));
    }
}
