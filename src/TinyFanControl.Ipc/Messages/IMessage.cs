namespace TinyFanControl.Ipc;

public interface IMessage
{
    /// <summary>
    /// The byte that opens every message. <see cref="Hello"/> is 0 in every version, so that each end can always read the
    /// other's version; the others may only change along with <see cref="StreamProtocol.Version"/>.
    /// </summary>
    public enum IpcMessageType : byte
    {
        Hello = 0,
        RequestSnapshot = 1,
        CurrentSnapshot = 2,
        RequestFailed = 3,
        SaveFanCurve = 4,
        DeleteFanCurve = 5,
        SetFanMode = 6,
        SetThermalProfile = 7,
        IdentifyFan = 8,
        RequestDiagnostics = 9,
        Diagnostics = 10,
        CheckForUpdates = 11,
        InstallUpdate = 12,
        SetUpdateChecks = 13,
        StartDiscovery = 14,
        TestDiscoveryCandidate = 15,
        AcceptDiscoveryCandidate = 16,
        CancelDiscovery = 17,
        StartHeaderCheck = 18,
        CancelHeaderCheck = 19,
    }

    IpcMessageType Identifier { get; }

    /// <summary>Writes the message's fields, in the order its own <c>ReadPayload</c> takes them.</summary>
    void WritePayload(BinaryWriter writer);
}
