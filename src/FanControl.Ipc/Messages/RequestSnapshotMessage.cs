namespace FanControl.Ipc;

public sealed record RequestSnapshotMessage : IMessage
{
    public IMessage.IpcMessageType Identifier { get; init; } = IMessage.IpcMessageType.RequestSnapshot;

    public Task<IMessage> ReadPayloadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        return Task.FromResult<IMessage>(new RequestSnapshotMessage());
    }

    public Task WritePayloadAsync(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        return Task.CompletedTask;
    }
}
