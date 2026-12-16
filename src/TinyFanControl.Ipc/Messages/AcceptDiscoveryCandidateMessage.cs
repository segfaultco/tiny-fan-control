namespace TinyFanControl.Ipc;

/// <summary>
/// Saves a candidate, a control only once its test passed, and opens its backend again so that its fan appears. Answered
/// with a snapshot.
/// </summary>
/// <param name="Candidate">The candidate's <see cref="DiscoveryCandidateDto.Index"/>.</param>
public sealed record AcceptDiscoveryCandidateMessage(int Candidate) : IMessage
{
    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.AcceptDiscoveryCandidate;

    internal static AcceptDiscoveryCandidateMessage ReadPayload(BinaryReader reader) => new(reader.ReadInt32());

    public void WritePayload(BinaryWriter writer) => writer.Write(Candidate);
}
