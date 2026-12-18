using System.Text.Json.Serialization;

namespace TinyFanControl.WinUI3.Services;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppSettingsStore.StoredSettings))]
[JsonSerializable(typeof(MachineProfileStore.StoredMachine))]
internal sealed partial class AppStoreContext : JsonSerializerContext;
