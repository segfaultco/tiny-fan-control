using System.Text;

namespace FanControl.Ipc;

/// <summary>Switches the firmware to a thermal profile. Answered with a snapshot.</summary>
public sealed record SetThermalProfileMessage(string ProfileId) : IMessage
{
    public IMessage.IpcMessageType Identifier { get; init; } = IMessage.IpcMessageType.SetThermalProfile;

    public Task<IMessage> ReadPayloadAsync(Stream stream) => ReadAsync(stream);

    public static Task<IMessage> ReadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        return Task.FromResult<IMessage>(new SetThermalProfileMessage(reader.ReadString()));
    }

    public Task WritePayloadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        writer.Write(ProfileId);
        writer.Flush();
        return Task.CompletedTask;
    }
}
