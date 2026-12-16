using System.Text.Json;
using System.Text.Json.Serialization;
using TinyFanControl.Ipc;

namespace TinyFanControl.Diagnostics;

internal sealed record RecordedSnapshot(DateTime Time, CurrentSnapshotMessage? Snapshot, string? Error);

// Generated, not by reflection: the command line is trimmed. Hardware can read NaN, which plain JSON can't hold.
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(CurrentSnapshotMessage))]
[JsonSerializable(typeof(RecordedSnapshot))]
internal sealed partial class SnapshotJson : JsonSerializerContext
{
    public static SnapshotJson Indented => new(new JsonSerializerOptions(Default.Options) { WriteIndented = true });
}
