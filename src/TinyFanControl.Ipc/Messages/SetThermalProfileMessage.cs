namespace TinyFanControl.Ipc;

/// <summary>Switches the firmware to a thermal profile. Answered with a snapshot.</summary>
public sealed record SetThermalProfileMessage(string ProfileId) : IMessage
{
    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.SetThermalProfile;

    internal static SetThermalProfileMessage ReadPayload(BinaryReader reader) => new(reader.ReadString());

    public void WritePayload(BinaryWriter writer) => writer.Write(ProfileId);
}
