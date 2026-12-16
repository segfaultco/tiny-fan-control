using TinyFanControl.Hardware.Ec.Transport;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Ec;

/// <summary>Which ports reach the controller, and the 16-bit value read every tick.</summary>
public sealed class EcTransportTests
{
    private readonly FakeEc thinkPad = new();
    private readonly FakeEc standard = new();

    [Fact]
    public void Choose_TakesTheThinkPadsOwnPorts()
    {
        Assert.Same(thinkPad, PawnIoEmbeddedController.Choose(thinkPad, standard, FakeEc.FanSpeed));
        Assert.Equal((false, true), (thinkPad.IsDisposed, standard.IsDisposed));
    }

    [Fact]
    public void Choose_TakesWhicheverAnswers()
    {
        Assert.Same(standard, PawnIoEmbeddedController.Choose(null, standard, FakeEc.FanSpeed));
        Assert.Same(thinkPad, PawnIoEmbeddedController.Choose(thinkPad, null, FakeEc.FanSpeed));
        Assert.Null(PawnIoEmbeddedController.Choose(null, null, FakeEc.FanSpeed));
    }

    [Fact]
    public void Choose_TakesTheStandardPorts_WhenTheOthersReadSomethingElse()
    {
        thinkPad.Registers[FakeEc.FanControl] = 0x00;

        Assert.Same(standard, PawnIoEmbeddedController.Choose(thinkPad, standard, FakeEc.FanControl));
        Assert.Equal((true, false), (thinkPad.IsDisposed, standard.IsDisposed));
    }

    [Fact]
    public void Choose_ComparesAgain_WhenTheRegisterChangedInBetween()
    {
        thinkPad.FixedRpm = 2600;
        standard.FixedRpm = 2601;
        standard.BeforeRead = _ => thinkPad.FixedRpm = 2601;

        Assert.Same(thinkPad, PawnIoEmbeddedController.Choose(thinkPad, standard, FakeEc.FanSpeed));
    }

    [Theory]
    [InlineData(0x0AFF, 0x0B00)]
    [InlineData(0x0B00, 0x0AFF)]
    public void TryReadWord_RepeatsAllThreeReads_WhenTheHighBytesDisagree(int before, int after)
    {
        for (var readsBefore = 1; readsBefore <= 2; readsBefore++)
        {
            var ec = new FakeEc();
            ec.BeforeRead = _ => ec.FixedRpm = ec.Reads < readsBefore ? before : after;

            Assert.Equal(after, EcRegisters.TryReadWord(ec, FakeEc.FanSpeed, bigEndian: false));
            Assert.Equal(6, ec.Reads);
        }
    }

    [Fact]
    public void TryReadWord_IsMissing_WhenTheHighBytesNeverAgree()
    {
        standard.BeforeRead = _ => standard.FixedRpm = standard.Reads % 3 == 2 ? 0x0B00 : 0x0AFF;

        Assert.Null(EcRegisters.TryReadWord(standard, FakeEc.FanSpeed, bigEndian: false));
        Assert.Equal(9, standard.Reads);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void TryReadWord_IgnoresAHighByteMeantForAnotherReader(int stray)
    {
        standard.BeforeRead = _ => standard.FixedRpm = standard.Reads == stray ? 0x2A40 : 0x0A40;

        Assert.Equal(0x0A40, EcRegisters.TryReadWord(standard, FakeEc.FanSpeed, bigEndian: false));
    }

    [Fact]
    public void TryReadWord_IsMissing_WhenTheControllerDoesNotAnswer()
    {
        standard.IsSilent = true;

        Assert.Null(EcRegisters.TryReadWord(standard, FakeEc.FanSpeed, bigEndian: false));
    }

    [Theory]
    [InlineData(PawnIoEcPorts.StandardModule)]
    [InlineData(PawnIoEcPorts.ThinkPadModule)]
    public void EachSetOfPorts_HasItsModuleEmbedded(string module) =>
        Assert.Contains(module, typeof(PawnIoEcPorts).Assembly.GetManifestResourceNames());
}
