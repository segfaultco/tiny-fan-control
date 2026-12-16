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
public sealed record DiscoveryProgressDto(string Phase, float Fraction, string Text, bool Writing);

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
    bool TestPassed);

/// <param name="Label">The level, as the candidate calls it.</param>
/// <param name="Rpm">The speed it gave, or null when it couldn't be read.</param>
public sealed record DiscoveryLevelSpeedDto(string Label, float? Rpm);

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
    bool HandedBack);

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
    string? Error)
{
    /// <summary>Reads a discovery written by <see cref="WriteNullable"/>, or null when the service can't look.</summary>
    internal static DiscoveryDto? ReadNullable(BinaryReader reader)
    {
        if (!reader.ReadBoolean())
            return null;

        var state = (DiscoveryStateDto)reader.ReadByte();
        DiscoveryProgressDto? progress = null;
        if (reader.ReadBoolean())
        {
            var phase = reader.ReadString();
            var fraction = reader.ReadSingle();
            var text = reader.ReadString();
            var writing = reader.ReadBoolean();
            progress = new DiscoveryProgressDto(phase, fraction, text, writing);
        }

        var candidates = new DiscoveryCandidateDto[WireFormat.ReadCount(reader, "candidate")];
        for (var i = 0; i < candidates.Length; i++)
        {
            var index = reader.ReadInt32();
            var summary = reader.ReadString();
            var kind = reader.ReadString();
            var explanation = reader.ReadString();
            var evidence = WireFormat.ReadStrings(reader);
            var steps = WireFormat.ReadStrings(reader);
            var caution = reader.ReadString();
            var onAccept = reader.ReadString();
            var testPassed = reader.ReadBoolean();
            candidates[i] = new DiscoveryCandidateDto(index, summary, kind, explanation, evidence, steps, caution, onAccept, testPassed);
        }

        var notes = WireFormat.ReadStrings(reader);
        DiscoveryTestDto? lastTest = null;
        if (reader.ReadBoolean())
        {
            var candidate = reader.ReadInt32();
            var passed = reader.ReadBoolean();
            var summary = reader.ReadString();
            var levels = new DiscoveryLevelSpeedDto[WireFormat.ReadCount(reader, "level")];
            for (var i = 0; i < levels.Length; i++)
            {
                var label = reader.ReadString();
                var rpm = WireFormat.ReadNullableSingle(reader);
                levels[i] = new DiscoveryLevelSpeedDto(label, rpm);
            }

            var handedBack = reader.ReadBoolean();
            lastTest = new DiscoveryTestDto(candidate, passed, summary, levels, handedBack);
        }

        var acceptedCandidate = WireFormat.ReadNullableInt32(reader);
        var error = WireFormat.ReadNullableString(reader);
        return new DiscoveryDto(state, progress, candidates, notes, lastTest, acceptedCandidate, error);
    }

    internal static void WriteNullable(BinaryWriter writer, DiscoveryDto? discovery)
    {
        writer.Write(discovery is not null);
        if (discovery is null)
            return;

        writer.Write((byte)discovery.State);
        writer.Write(discovery.Progress is not null);
        if (discovery.Progress is { } progress)
        {
            writer.Write(progress.Phase);
            writer.Write(progress.Fraction);
            writer.Write(progress.Text);
            writer.Write(progress.Writing);
        }

        writer.Write(discovery.Candidates.Count);
        foreach (var candidate in discovery.Candidates)
        {
            writer.Write(candidate.Index);
            writer.Write(candidate.Summary);
            writer.Write(candidate.Kind);
            writer.Write(candidate.Explanation);
            WireFormat.WriteStrings(writer, candidate.Evidence);
            WireFormat.WriteStrings(writer, candidate.TestSteps);
            writer.Write(candidate.Caution);
            writer.Write(candidate.OnAccept);
            writer.Write(candidate.TestPassed);
        }

        WireFormat.WriteStrings(writer, discovery.Notes);
        writer.Write(discovery.LastTest is not null);
        if (discovery.LastTest is { } test)
        {
            writer.Write(test.Candidate);
            writer.Write(test.Passed);
            writer.Write(test.Summary);
            writer.Write(test.Levels.Count);
            foreach (var level in test.Levels)
            {
                writer.Write(level.Label);
                WireFormat.WriteNullableSingle(writer, level.Rpm);
            }

            writer.Write(test.HandedBack);
        }

        WireFormat.WriteNullableInt32(writer, discovery.AcceptedCandidate);
        WireFormat.WriteNullableString(writer, discovery.Error);
    }
}
