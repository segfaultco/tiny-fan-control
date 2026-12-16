using System.Text.Json;
using System.Text.Json.Serialization;
using TinyFanControl.Update;

namespace TinyFanControl.Service.Updates;

internal sealed class JsonUpdateStateStore(string path) : IUpdateStateStore
{
    public UpdateState Load()
    {
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllBytes(path), UpdateStateJson.Default.UpdateState) ?? new UpdateState();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new UpdateState();
        }
    }

    /// <summary>Writes beside the file and swaps it in, so that a crash or a power cut never leaves half of it.</summary>
    public void Save(UpdateState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var temporary = path + ".tmp";
        using (var file = File.Create(temporary))
        {
            JsonSerializer.Serialize(file, state, UpdateStateJson.Default.UpdateState);
            file.Flush(flushToDisk: true);
        }

        File.Move(temporary, path, overwrite: true);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(UpdateState))]
internal sealed partial class UpdateStateJson : JsonSerializerContext;
