namespace TinyFanControl.Ipc;

/// <summary>
/// Starts testing a candidate's control, in the background: every fan goes back to its firmware, the candidate's fan
/// runs at full speed and then at each of its levels, and goes back to its firmware too, within twelve minutes. Answered
/// with a snapshot.
/// </summary>
/// <param name="Candidate">The candidate's <see cref="DiscoveryCandidateDto.Index"/>.</param>
public sealed record TestDiscoveryCandidateMessage(int Candidate) : IMessage
{
    public IMessage.IpcMessageType Identifier => IMessage.IpcMessageType.TestDiscoveryCandidate;

    internal static TestDiscoveryCandidateMessage ReadPayload(BinaryReader reader) => new(reader.ReadInt32());

    public void WritePayload(BinaryWriter writer) => writer.Write(Candidate);
}
