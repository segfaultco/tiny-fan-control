using FanControl.Hardware.Ec.Transport;
using Xunit;

namespace FanControl.Hardware.Tests.Ec;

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

    [Fact]
    public void TryReadWord_ReadsTwoRegisters_WhileTheHighByteStaysAsItWas()
    {
        standard.FixedRpm = 0x0A40;

        Assert.Equal(0x0A40, EcRegisters.TryReadWord(standard, FakeEc.FanSpeed, bigEndian: false, last: 0x0A10));
        Assert.Equal(2, standard.Reads);
    }

    [Fact]
    public void TryReadWord_ReadsFourRegisters_WhenTheHighByteChangedSinceLastTime()
    {
        standard.FixedRpm = 0x0B40;

        Assert.Equal(0x0B40, EcRegisters.TryReadWord(standard, FakeEc.FanSpeed, bigEndian: false, last: 0x0A10));
        Assert.Equal(4, standard.Reads);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0x0AF0)]
    [InlineData(0x09F0)]
    public void TryReadWord_NeverMixesTwoValues(int? last)
    {
        // The value goes from 0x0AFF to 0x0B00 between any two reads: 0x0BFF and 0x0A00 would be neither.
        for (var readsBefore = 0; readsBefore < 5; readsBefore++)
        {
            var ec = new FakeEc { FixedRpm = 0x0AFF };
            ec.BeforeRead = _ => ec.FixedRpm = ec.Reads < readsBefore ? 0x0AFF : 0x0B00;

            Assert.Contains(EcRegisters.TryReadWord(ec, FakeEc.FanSpeed, bigEndian: false, last), new int?[] { 0x0AFF, 0x0B00 });
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0x0A10)]
    public void TryReadWord_IgnoresAHighByteMeantForAnotherReader(int? last)
    {
        for (var stray = 0; stray < 3; stray++)
        {
            var ec = new FakeEc();
            ec.BeforeRead = register => ec.FixedRpm = ec.Reads == stray && register == FakeEc.FanSpeed + 1 ? 0x2A40 : 0x0A40;

            Assert.Equal(0x0A40, EcRegisters.TryReadWord(ec, FakeEc.FanSpeed, bigEndian: false, last));
        }
    }

    [Fact]
    public void TryReadWord_IsMissing_WhenTheControllerDoesNotAnswer()
    {
        standard.IsSilent = true;

        Assert.Null(EcRegisters.TryReadWord(standard, FakeEc.FanSpeed, bigEndian: false, last: 0x0A10));
        Assert.Null(EcRegisters.TryReadWord(standard, FakeEc.FanSpeed, bigEndian: false, last: null));
    }

    [Theory]
    [InlineData(PawnIoEcPorts.StandardModule)]
    [InlineData(PawnIoEcPorts.ThinkPadModule)]
    public void EachSetOfPorts_HasItsModuleEmbedded(string module) =>
        Assert.Contains(module, typeof(PawnIoEcPorts).Assembly.GetManifestResourceNames());
}
