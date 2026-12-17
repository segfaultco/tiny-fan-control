using System.Text.Json;
using System.Text.Json.Serialization;
using TinyFanControl.Hardware.Ec.Profiles;

namespace TinyFanControl.Hardware.Ec;

/// <summary>Web casing, indented for people who look, and a missing required value fails the read.</summary>
[JsonSourceGenerationOptions(
    JsonSerializerDefaults.Web,
    WriteIndented = true,
    RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(EcTestMark.Record))]
[JsonSerializable(typeof(EcDeviceProfile))]
[JsonSerializable(typeof(EcSelection))]
internal sealed partial class EcJsonContext : JsonSerializerContext;
