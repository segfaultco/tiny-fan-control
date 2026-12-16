using TinyFanControl.Hardware.Ec.Discovery;
using TinyFanControl.Hardware.Ec.Firmware;
using TinyFanControl.Hardware.Ec.Profiles;
using TinyFanControl.Hardware.Ec;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Ec;

public sealed class ControlPatternsTests
{
    private static readonly EcField Mode = new("HFSP", 0x2F, 0, 8);

    private static IReadOnlyList<ControlCandidate> Rank(params EcFieldConstants[] uses) =>
        ControlPatterns.Rank(uses.ToDictionary(use => use.Field.Name));

    private static EcFieldConstants Use(EcField field, long[] written, long[]? compared = null) =>
        new(field, written.ToHashSet(), (compared ?? []).ToHashSet());

    [Fact]
    public void Rank_RecognizesAModeByteFromWhatTheFirmwareWritesAndTests()
    {
        var candidate = Assert.Single(Rank(Use(Mode, [0x00, 0x07, 0x80], [0x40])));

        Assert.Equal("mode byte", candidate.Pattern);
        var control = Assert.IsType<EcFanControl>(candidate.Control, exactMatch: true);
        Assert.Equal((0x2F, 0x80, (byte?)0x40), (control.Register, control.AutoValue, control.FullValue));
        Assert.Equal(["0", "1", "2", "3", "4", "5", "6", "7", "Full"], control.Levels.Select(level => level.Label));
        Assert.Null(control.Problem());
        Assert.Contains("0x80 hands the fan back", candidate.Evidence);
    }

    [Fact]
    public void Rank_GivesAModeByteWithoutFullSpeedOnlyItsLevels()
    {
        var control = Assert.Single(Rank(Use(Mode, [0x00, 0x07, 0x80]))).Control!;

        Assert.Null(control.FullValue);
        Assert.Equal(8, control.Levels.Count);
    }

    [Fact]
    public void Rank_NeedsAValueThatHandsAModeByteBack()
    {
        Assert.Empty(Rank(Use(Mode, [0x00, 0x07], [0x40])));
    }

    [Fact]
    public void Rank_TestsAPercentageOnlyWithAValueThatHandsItBack()
    {
        var withHandBack = Assert.Single(Rank(Use(new EcField("FDUT", 0x50, 0, 8), [0, 50, 100, 0xFF])));
        var without = Assert.Single(Rank(Use(new EcField("FDUT", 0x50, 0, 8), [0, 50, 100])));

        Assert.Equal(0xFF, withHandBack.Control!.AutoValue);
        Assert.Equal([0, 50, 100], withHandBack.Control.Levels.Select(level => (int)level.Value));
        Assert.Equal("percentage byte", without.Pattern);
        Assert.False(without.CanBeTested);
    }

    [Fact]
    public void Rank_DoesNotMistakeFlagsOrAmbiguousValuesForTestableFanControls()
    {
        Assert.False(Assert.Single(Rank(Use(Mode, [0, 0xFF]))).CanBeTested);
        Assert.False(Assert.Single(Rank(Use(Mode, [0, 0x80]))).CanBeTested);
        Assert.False(Assert.Single(Rank(Use(Mode, [0, 7, 0x22, 0x80]))).CanBeTested);
        Assert.False(Assert.Single(Rank(Use(Mode, [0, 100, 0xFF]))).CanBeTested);
        Assert.All(Rank(Use(Mode, [0, 7, 0x80, 0xFF])), candidate => Assert.False(candidate.CanBeTested));
    }

    [Fact]
    public void Rank_NeverTestsAPwmByte()
    {
        var pwm = Assert.Single(Rank(Use(new EcField("FPWM", 0x51, 0, 8), [0x00, 0x99, 0xFF])), candidate => candidate.Pattern == "PWM byte");

        Assert.False(pwm.CanBeTested);
        Assert.Contains("can't be tested", pwm.Evidence);
    }

    [Fact]
    public void Rank_PutsTheStrongestEvidenceFirst()
    {
        var weak = Use(new EcField("WEAK", 0x10, 0, 8), [0x00, 0x81, 0x22]);
        var strong = Use(Mode, [0x00, 0x07, 0x80], [0x40]);

        Assert.Equal(["HFSP", "WEAK"], Rank(weak, strong).Select(candidate => candidate.Field.Name));
    }

    [Fact]
    public void Rank_IgnoresFieldsThatAreNoByte()
    {
        Assert.Empty(Rank(
            Use(new EcField("FANE", 0x35, 4, 1), [0x00, 0x01]),
            Use(new EcField("HSPD", 0x84, 0, 16), [0x00, 0x07, 0x80])));
    }
}
