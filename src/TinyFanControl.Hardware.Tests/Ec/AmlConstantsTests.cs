using TinyFanControl.Hardware.Ec.Firmware;
using TinyFanControl.Hardware.Ec;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Ec;

public sealed class AmlConstantsTests
{
    private static SyntheticAml Fan() => new SyntheticAml()
        .Region("ECOR", space: 0x03, offset: 0)
        .Field("ECOR", (null, 0x2F * 8), ("HFSP", 8), (null, (0x84 - 0x30) * 8), ("HSPD", 16));

    private static IReadOnlyDictionary<string, EcFieldConstants> Uses(byte[] table) =>
        Aml.FindUses(table, Aml.MapEmbeddedControllerFields(table)).Constants;

    [Fact]
    public void FindUses_GetsWhatTheCodeStoresAndCompares()
    {
        var table = Fan()
            .Store(0x80, @"\_SB.PCI0.LPCB.EC.HFSP")
            .Store(0, "HFSP")
            .Store(7, "^EC.HFSP")
            .Compare("HFSP", 0x40)
            .Build();

        var hfsp = Uses(table)["HFSP"];

        Assert.Equal([0L, 7L, 0x80L], hfsp.Written.Order());
        Assert.Equal([0x40L], hfsp.Compared);
        Assert.Equal(0x2F, hfsp.Field.Offset);
    }

    [Fact]
    public void FindUses_TakesAComparisonEitherWayRound()
    {
        var table = Fan().Compare("HFSP", 0x40, constantFirst: true).Build();

        Assert.Equal([0x40L], Uses(table)["HFSP"].Compared);
    }

    [Fact]
    public void FindUses_KeepsOfOnesWhatTheFieldHolds()
    {
        var table = Fan().Store(-1, "HFSP").Store(-1, "HSPD").Build();

        var uses = Uses(table);

        Assert.Equal([0xFFL], uses["HFSP"].Written);
        Assert.Equal([0xFFFFL], uses["HSPD"].Written);
    }

    [Fact]
    public void FindUses_IgnoresNamesThatAreNoFieldOfTheController()
    {
        var table = Fan().Store(0x80, "OTHR").Store(1, @"\_SB.PCI0.XHFS").Build();

        Assert.Empty(Uses(table));
    }

    [Fact]
    public void FindUses_LeavesOutFieldsTheCodeNeverUsesWithAConstant()
    {
        var table = Fan().Store(0x80, "HFSP").Build();

        Assert.Equal(["HFSP"], Uses(table).Keys);
    }

    [Fact]
    public void FindUses_DoesNotReadAFieldListAsCode()
    {
        // A field of no bits, its length encoded 0x70 0x00, then HFSP: the bytes of Store (Zero, HFSP).
        var table = new SyntheticAml()
            .Region("ECOR", space: 0x03, offset: 0)
            .FieldBytes("ECOR", [.. "ABCD"u8, 0x70, 0x00, .. "HFSP"u8, 0x08])
            .Build();

        var fields = Aml.MapEmbeddedControllerFields(table);
        Assert.NotNull(fields["HFSP"]);

        var uses = Aml.FindUses(table, fields);

        Assert.Empty(uses.Constants);
        Assert.Empty(uses.Stored);
    }

    [Fact]
    public void FindUses_FindsNothingWithoutFields()
    {
        var table = new SyntheticAml().Store(0x80, "HFSP").Build();

        Assert.Empty(Uses(table));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(37)]
    [InlineData(64)]
    public void FindUses_NeverThrowsOnATableCutShort(int cut)
    {
        var table = Fan().Store(0x80, @"\_SB.PCI0.LPCB.EC.HFSP").Compare("HFSP", 0x40).Build();

        var shortened = table[..Math.Max(0, table.Length - cut)];

        Assert.NotNull(Uses(shortened));
    }

    [Fact]
    public void FindUses_NeverThrowsOnGarbage()
    {
        var random = new Random(7);
        var fields = Aml.MapEmbeddedControllerFields(Fan().Build());
        for (var run = 0; run < 200; run++)
        {
            var table = new byte[random.Next(0, 400)];
            random.NextBytes(table);

            Assert.NotNull(Aml.FindUses(table, fields));
        }
    }
}
