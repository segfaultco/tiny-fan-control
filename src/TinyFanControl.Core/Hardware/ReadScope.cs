namespace TinyFanControl.Core.Hardware;

/// <summary>The devices a tick needs fresh readings for: all of them, or only some.</summary>
public readonly struct ReadScope
{
    private readonly IReadOnlySet<string>? deviceIds;

    private ReadScope(IReadOnlySet<string> deviceIds) => this.deviceIds = deviceIds;

    public static ReadScope All => default;

    public static ReadScope Only(IReadOnlySet<string> deviceIds) => new(deviceIds);

    public bool IsAll => deviceIds is null;

    public IReadOnlySet<string>? DeviceIds => deviceIds;

    public bool Includes(string deviceId) => deviceIds is null || deviceIds.Contains(deviceId);
}
