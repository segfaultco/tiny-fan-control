namespace TinyFanControl.Ipc;

/// <summary>What finding the machine's fan controls is doing. Values match <c>TinyFanControl.App.DiscoveryState</c>.</summary>
public enum DiscoveryStateDto : byte
{
    Idle = 0,
    Discovering = 1,
    Ready = 2,
    Testing = 3,
    Failed = 4,
}

/// <param name="Phase">The step, e.g. "Firmware", "Idle", "Load", "Cool-down" or "Test".</param>
/// <param name="Fraction">How much of the search or the test is done, from 0 to 1.</param>
/// <param name="Text">One line for people.</param>
/// <param name="Writing">Whether it writes to the fan's control now; until then a test only reads.</param>
public sealed record DiscoveryProgressDto(string Phase, float Fraction, string Text, bool Writing) : IWireItem<DiscoveryProgressDto>
{
    static DiscoveryProgressDto IWireItem<DiscoveryProgressDto>.Read(BinaryReader reader) => new(
        Phase: reader.ReadString(),
        Fraction: reader.ReadSingle(),
        Text: reader.ReadString(),
        Writing: reader.ReadBoolean());

    void IWireItem<DiscoveryProgressDto>.Write(BinaryWriter writer)
    {
        writer.Write(Phase);
        writer.Write(Fraction);
        writer.Write(Text);
        writer.Write(Writing);
    }
}

/// <summary>A fan control that may be tested, and used once its test passed. Only its index goes back to the service.</summary>
/// <param name="Index">What <see cref="TestDiscoveryCandidateMessage"/> and <see cref="AcceptDiscoveryCandidateMessage"/> take.</param>
/// <param name="Summary">One line that names it.</param>
/// <param name="Kind">Where it comes from, in two or three words.</param>
/// <param name="Explanation">What testing it means, before its test passed.</param>
/// <param name="Evidence">Why it is proposed, one fact a line.</param>
/// <param name="TestSteps">What its test does, in order, for people to agree to before it runs.</param>
/// <param name="Caution">What the test risks, and what to do if the firmware doesn't take the fan back.</param>
/// <param name="OnAccept">What using it does, once its test passed.</param>
/// <param name="TestPassed">Whether a test of it passed since the search, so that it can be accepted.</param>
public sealed record DiscoveryCandidateDto(
    int Index,
    string Summary,
    string Kind,
    string Explanation,
    IReadOnlyList<string> Evidence,
    IReadOnlyList<string> TestSteps,
    string Caution,
    string OnAccept,
    bool TestPassed) : IWireItem<DiscoveryCandidateDto>
{
    static DiscoveryCandidateDto IWireItem<DiscoveryCandidateDto>.Read(BinaryReader reader) => new(
        Index: reader.ReadInt32(),
        Summary: reader.ReadString(),
        Kind: reader.ReadString(),
        Explanation: reader.ReadString(),
        Evidence: WireFormat.ReadStrings(reader),
        TestSteps: WireFormat.ReadStrings(reader),
        Caution: reader.ReadString(),
        OnAccept: reader.ReadString(),
        TestPassed: reader.ReadBoolean());

    void IWireItem<DiscoveryCandidateDto>.Write(BinaryWriter writer)
    {
        writer.Write(Index);
        writer.Write(Summary);
        writer.Write(Kind);
        writer.Write(Explanation);
        WireFormat.WriteStrings(writer, Evidence);
        WireFormat.WriteStrings(writer, TestSteps);
        writer.Write(Caution);
        writer.Write(OnAccept);
        writer.Write(TestPassed);
    }
}

/// <param name="Label">The level, as the candidate calls it.</param>
/// <param name="Rpm">The speed it gave, or null when it couldn't be read.</param>
public sealed record DiscoveryLevelSpeedDto(string Label, float? Rpm) : IWireItem<DiscoveryLevelSpeedDto>
{
    static DiscoveryLevelSpeedDto IWireItem<DiscoveryLevelSpeedDto>.Read(BinaryReader reader) => new(
        Label: reader.ReadString(),
        Rpm: WireFormat.ReadNullableSingle(reader));

    void IWireItem<DiscoveryLevelSpeedDto>.Write(BinaryWriter writer)
    {
        writer.Write(Label);
        WireFormat.WriteNullableSingle(writer, Rpm);
    }
}

/// <summary>How a test went.</summary>
/// <param name="Candidate">The candidate tested.</param>
/// <param name="Passed">Whether the fan's speed followed the control.</param>
/// <param name="Summary">What happened, for people.</param>
/// <param name="Levels">The speed measured at each level written, in the order written.</param>
/// <param name="HandedBack">Whether the fan was seen back under the firmware's control at the end.</param>
public sealed record DiscoveryTestDto(
    int Candidate,
    bool Passed,
    string Summary,
    IReadOnlyList<DiscoveryLevelSpeedDto> Levels,
    bool HandedBack) : IWireItem<DiscoveryTestDto>
{
    static DiscoveryTestDto IWireItem<DiscoveryTestDto>.Read(BinaryReader reader) => new(
        Candidate: reader.ReadInt32(),
        Passed: reader.ReadBoolean(),
        Summary: reader.ReadString(),
        Levels: WireFormat.ReadList<DiscoveryLevelSpeedDto>(reader, "level"),
        HandedBack: reader.ReadBoolean());

    void IWireItem<DiscoveryTestDto>.Write(BinaryWriter writer)
    {
        writer.Write(Candidate);
        writer.Write(Passed);
        writer.Write(Summary);
        WireFormat.WriteList(writer, Levels);
        writer.Write(HandedBack);
    }
}

/// <summary>What finding the machine's fan controls is doing, and what it found.</summary>
/// <param name="State">What it is doing.</param>
/// <param name="Progress">How far the search or the test is, while one runs.</param>
/// <param name="Candidates">What the last search found, best first.</param>
/// <param name="Notes">What the last search saw that no candidate shows, such as why it found none.</param>
/// <param name="LastTest">How the last test went, or null when none ran since the search.</param>
/// <param name="AcceptedCandidate">The candidate accepted since the search, or null.</param>
/// <param name="Error">Why the last search or test failed, or null.</param>
public sealed record DiscoveryDto(
    DiscoveryStateDto State,
    DiscoveryProgressDto? Progress,
    IReadOnlyList<DiscoveryCandidateDto> Candidates,
    IReadOnlyList<string> Notes,
    DiscoveryTestDto? LastTest,
    int? AcceptedCandidate,
    string? Error) : IWireItem<DiscoveryDto>
{
    static DiscoveryDto IWireItem<DiscoveryDto>.Read(BinaryReader reader) => new(
        State: (DiscoveryStateDto)reader.ReadByte(),
        Progress: WireFormat.ReadNullable<DiscoveryProgressDto>(reader),
        Candidates: WireFormat.ReadList<DiscoveryCandidateDto>(reader, "candidate"),
        Notes: WireFormat.ReadStrings(reader),
        LastTest: WireFormat.ReadNullable<DiscoveryTestDto>(reader),
        AcceptedCandidate: WireFormat.ReadNullableInt32(reader),
        Error: WireFormat.ReadNullableString(reader));

    void IWireItem<DiscoveryDto>.Write(BinaryWriter writer)
    {
        writer.Write((byte)State);
        WireFormat.WriteNullable(writer, Progress);
        WireFormat.WriteList(writer, Candidates);
        WireFormat.WriteStrings(writer, Notes);
        WireFormat.WriteNullable(writer, LastTest);
        WireFormat.WriteNullableInt32(writer, AcceptedCandidate);
        WireFormat.WriteNullableString(writer, Error);
    }
}
