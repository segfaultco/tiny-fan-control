namespace FanControl.Ipc;

public interface IMessage
{
    public enum IpcMessageType : byte
    {
        CurrentSnapshot = 0,
        RequestSnapshot = 1,
        // 2 and 3 carried per-fan curve attach/detach before curves had names; kept unused so an old peer fails loudly.
        SaveFanCurve = 4,
        DeleteFanCurve = 5,
        Hello = 6,
        SetFanMode = 7,
        SetThermalProfile = 8,
        IdentifyFan = 9,
        RequestFailed = 10,
        RequestDiagnostics = 11,
        Diagnostics = 12,
        CheckForUpdates = 13,
        InstallUpdate = 14,
        SetUpdateChecks = 15,
        StartDiscovery = 16,
        TestDiscoveryCandidate = 17,
        AcceptDiscoveryCandidate = 18,
        CancelDiscovery = 19,
    }

    IpcMessageType Identifier { get; }

    /// <summary>Writes the message's fields, in the order its own <c>ReadPayload</c> takes them.</summary>
    void WritePayload(BinaryWriter writer);
}
