using System.Text.Json;

namespace TinyFanControl.Perf;

internal sealed class RunComparison(JsonElement baseline, JsonElement result)
{
    public string? SkipReason(string metric)
    {
        if (metric is "sim-tick.alloc_bytes_per_tick" or "sim-tick-watched.alloc_bytes_per_tick") return null;

        var scenario = metric.Split('.')[0];
        // Older runs opened a new pipe per poll, charging the service for a handshake every tick.
        if (scenario == "service-watched" && UsesAppClient(baseline) != UsesAppClient(result))
            return "polling changed";

        var machine = Difference("machine", "cpu", "CPU")
            ?? Difference("machine", "cores", "processor count")
            ?? Difference("machine", "benchmarkId", "benchmark ID")
            ?? Difference("machine", "powerPlan", "power plan");
        if (machine is not null) return machine;

        if (scenario == "idle-tick" && Difference("machine", "elevated", "elevation") is { } elevation)
            return elevation;

        // These scenarios do a fixed amount of work regardless of --warmup-s and --seconds.
        if (scenario is "sim-tick" or "sim-tick-watched" or "window-cycles") return null;

        return Difference("runs", "warmupSeconds", "warm-up duration")
            ?? Difference("runs", "windowSeconds", "measurement window");
    }

    private string? Difference(string section, string key, string label)
    {
        var before = Field(baseline, section, key);
        var now = Field(result, section, key);
        if (!Known(before) || !Known(now)) return $"{label} unknown";
        return JsonElement.DeepEquals(before, now) ? null : $"{label} changed";

        bool Known(JsonElement value) => key switch
        {
            "elevated" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "cores" or "warmupSeconds" or "windowSeconds" =>
                value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) && n > 0,
            "benchmarkId" => value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id) && id != Guid.Empty,
            _ => value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()),
        };
    }

    private static bool UsesAppClient(JsonElement root) =>
        Field(root, "runs", "watchedUsesAppClient").ValueKind == JsonValueKind.True;

    private static JsonElement Field(JsonElement root, string section, string key) =>
        root.TryGetProperty(section, out var group) && group.ValueKind == JsonValueKind.Object && group.TryGetProperty(key, out var value)
            ? value
            : default;
}
