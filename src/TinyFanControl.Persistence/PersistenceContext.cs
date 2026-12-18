using System.Text.Json;
using System.Text.Json.Serialization;
using TinyFanControl.App;
using TinyFanControl.Hardware.Ec;
using TinyFanControl.Hardware.Ec.Profiles;
using TinyFanControl.Update;

namespace TinyFanControl.Persistence;

internal sealed class FanModeConverter() : JsonStringEnumConverter<FanMode>(JsonNamingPolicy.CamelCase);

/// <summary>Single AOT serialization context for every store the service writes.</summary>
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
