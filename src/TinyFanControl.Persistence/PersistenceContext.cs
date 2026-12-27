using System.Text.Json;
using System.Text.Json.Serialization;
using TinyFanControl.App;
using TinyFanControl.Hardware.Ec;
using TinyFanControl.Hardware.Ec.Profiles;
using TinyFanControl.Update;

namespace TinyFanControl.Persistence;

internal sealed class FanModeConverter() : JsonStringEnumConverter<FanMode>(JsonNamingPolicy.CamelCase);

/// <summary>Refuses null, which <see cref="JsonSourceGenerationOptionsAttribute.RespectNullableAnnotations"/> lets through inside a collection.</summary>
internal sealed class NonNullStringConverter : JsonConverter<string>
{
    public override bool HandleNull => true;

    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.GetString() ?? throw new JsonException("There is a null where a text should be.");

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}

/// <summary>
/// Reads one saved curve, and refuses it unless all of it is there. Apart from <see cref="PersistenceContext"/>, so that
/// the other stores' files load as before.
/// </summary>
[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    RespectNullableAnnotations = true,
    Converters = [typeof(NonNullStringConverter)])]
[JsonSerializable(typeof(PersistedCurve))]
[JsonSerializable(typeof(PersistedCurveId))]
internal sealed partial class PersistedCurveContext : JsonSerializerContext;

/// <summary>AOT serialization context for every store the service writes.</summary>
[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    WriteIndented = true,
    RespectRequiredConstructorParameters = true,
    Converters = [typeof(FanModeConverter)])]
[JsonSerializable(typeof(PersistedAppState))]
[JsonSerializable(typeof(EcDeviceProfile))]
[JsonSerializable(typeof(EcSelection))]
[JsonSerializable(typeof(EcTestMark))]
[JsonSerializable(typeof(UpdateState))]
internal sealed partial class PersistenceContext : JsonSerializerContext;
