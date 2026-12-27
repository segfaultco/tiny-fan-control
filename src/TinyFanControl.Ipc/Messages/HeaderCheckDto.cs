namespace TinyFanControl.Ipc;

/// <summary>What checking the fan headers is doing. Values match <c>TinyFanControl.App.HeaderCheckState</c>.</summary>
public enum HeaderCheckStateDto : byte
{
    Idle = 0,
    Checking = 1,
    Done = 2,
}

/// <summary>What the check found on one header. Values match <c>TinyFanControl.App.HeaderCheckOutcome</c>.</summary>
public enum HeaderCheckOutcomeDto : byte
{
    /// <summary>Its turn hasn't come.</summary>
    Waiting = 0,

    /// <summary>It runs at full speed now.</summary>
    Checking = 1,

    /// <summary>It reported a speed once driven: a fan that had stopped.</summary>
    Spins = 2,

    /// <summary>It reported no speed at full duty: nothing on it reports one, or its firmware keeps the duty.</summary>
    NoSpeedSignal = 3,

    /// <summary>The check stopped before or while it ran, failed on it, or gave its fan to one being identified.</summary>
    NotChecked = 4,
}

/// <param name="FanId">The fan checked.</param>
/// <param name="Outcome">What the check found.</param>
public sealed record HeaderCheckFanDto(string FanId, HeaderCheckOutcomeDto Outcome) : IWireItem<HeaderCheckFanDto>
{
    static HeaderCheckFanDto IWireItem<HeaderCheckFanDto>.Read(BinaryReader reader) => new(
        FanId: reader.ReadString(),
        Outcome: (HeaderCheckOutcomeDto)reader.ReadByte());

    void IWireItem<HeaderCheckFanDto>.Write(BinaryWriter writer)
    {
        writer.Write(FanId);
        writer.Write((byte)Outcome);
    }
}

/// <summary>What checking the fan headers is doing, and what it found.</summary>
/// <param name="State">What it is doing.</param>
/// <param name="Fans">The fans it checks or checked, in order; empty when every fan that can be driven turned.</param>
public sealed record HeaderCheckDto(HeaderCheckStateDto State, IReadOnlyList<HeaderCheckFanDto> Fans) : IWireItem<HeaderCheckDto>
{
    static HeaderCheckDto IWireItem<HeaderCheckDto>.Read(BinaryReader reader) => new(
        State: (HeaderCheckStateDto)reader.ReadByte(),
        Fans: WireFormat.ReadList<HeaderCheckFanDto>(reader, "checked fan"));

    void IWireItem<HeaderCheckDto>.Write(BinaryWriter writer)
    {
        writer.Write((byte)State);
        WireFormat.WriteList(writer, Fans);
    }
}
