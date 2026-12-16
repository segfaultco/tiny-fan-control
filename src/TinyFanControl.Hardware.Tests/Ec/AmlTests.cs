using TinyFanControl.Hardware.Ec.Firmware;
using TinyFanControl.Hardware.Ec;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Ec;

public sealed class AmlTests
{
    [Fact]
    public void MapEmbeddedControllerFields_PlacesEachFieldAfterTheOnesBeforeIt()
    {
        var map = Aml.MapEmbeddedControllerFields(SyntheticAml.ThinkPad());

        Assert.Equal(new EcField("HFSP", 0x2F, 0, 8), map["HFSP"]);
        Assert.Equal(new EcField("HSPD", 0x84, 0, 16), map["HSPD"]);
        Assert.Equal([0x78, 0x79, 0x7A, 0x7C, 0x7D, 0x7E], Enumerable.Range(0, 6).Select(index => map[$"TMP{index}"]!.Offset));
    }

    [Fact]
    public void MapEmbeddedControllerFields_PlacesBitsWithinTheirByte()
    {
        var table = new SyntheticAml()
            .Region("ECOR", space: 0x03, offset: 0)
            .Field("ECOR", (null, 0x35 * 8 + 4), ("FANE", 1), (null, 3), ("WIDE", 12))
            .Build();

        var map = Aml.MapEmbeddedControllerFields(table);

        Assert.Equal(new EcField("FANE", 0x35, 4, 1), map["FANE"]);
        Assert.Equal(new EcField("WIDE", 0x36, 0, 12), map["WIDE"]);
    }

    [Fact]
    public void MapEmbeddedControllerFields_CountsFromTheRegionsOffset()
    {
        var table = new SyntheticAml()
            .Region("ECRM", space: 0x03, offset: 0x40)
            .Field("ECRM", (null, 8), ("FSPD", 8))
            .Build();

        Assert.Equal(0x41, Aml.MapEmbeddedControllerFields(table)["FSPD"]!.Offset);
    }

    [Fact]
    public void MapEmbeddedControllerFields_FindsTheRegionByAPath()
    {
        var table = new SyntheticAml()
            .Region("ECOR", space: 0x03, offset: 0)
            .Field(@"\_SB.PCI0.LPCB.EC.ECOR", (null, 0x10), ("HFSP", 8))
            .Build();

        Assert.Equal(2, Aml.MapEmbeddedControllerFields(table)["HFSP"]!.Offset);
    }

    [Fact]
    public void MapEmbeddedControllerFields_LeavesOutRegionsInOtherSpaces()
    {
        var table = new SyntheticAml()
            .Region("SIOR", space: 0x01, offset: 0)
            .Field("SIOR", ("HFSP", 8))
            .Build();

        Assert.Empty(Aml.MapEmbeddedControllerFields(table).Fields);
    }

    [Fact]
    public void MapEmbeddedControllerFields_DistrustsANameTwoSpacesShare()
    {
        var table = new SyntheticAml()
            .Region("ECOR", space: 0x03, offset: 0)
            .Region("ECOR", space: 0x00, offset: 0)
            .Field("ECOR", ("HFSP", 8))
            .Build();

        Assert.Empty(Aml.MapEmbeddedControllerFields(table).Fields);
    }

    [Fact]
    public void MapEmbeddedControllerFields_SkipsAccessElements()
    {
        // AccessField (AnyAcc, no attribute), then ExtendedAccessField, then a field.
        var table = new SyntheticAml()
            .Region("ECOR", space: 0x03, offset: 0)
            .FieldBytes("ECOR", [0x01, 0x00, 0x00, 0x03, 0x01, 0x0B, 0x04, .. "HFSP"u8, 0x08])
            .Build();

        Assert.Equal(new EcField("HFSP", 0, 0, 8), Aml.MapEmbeddedControllerFields(table)["HFSP"]);
    }

    [Fact]
    public void MapEmbeddedControllerFields_StopsAtAConnection()
    {
        var table = new SyntheticAml()
            .Region("ECOR", space: 0x03, offset: 0)
            .FieldBytes("ECOR", [.. "FRST"u8, 0x08, 0x02, .. "CONN"u8, .. "LOST"u8, 0x08])
            .Build();

        var map = Aml.MapEmbeddedControllerFields(table);

        Assert.NotNull(map["FRST"]);
        Assert.Null(map["LOST"]);
    }

    [Fact]
    public void MapEmbeddedControllerFields_KeepsTheFirstOfTwoFieldsWithOneName()
    {
        var table = new SyntheticAml()
            .Region("ECOR", space: 0x03, offset: 0)
            .Field("ECOR", (null, 0xA0 * 8), ("SBRC", 16))
            .Field("ECOR", (null, 0xA2 * 8), ("SBRC", 16))
            .Build();

        Assert.Equal(0xA0, Aml.MapEmbeddedControllerFields(table)["SBRC"]!.Offset);
    }

    [Fact]
    public void MapEmbeddedControllerFields_GivesNothingForATableWithoutRegions()
    {
        Assert.Empty(Aml.MapEmbeddedControllerFields([]).Fields);
        Assert.Empty(Aml.MapEmbeddedControllerFields(new SyntheticAml().Raw(0x10, 0x20, 0x5B).Build()).Fields);
    }

    [Fact]
    public void MapEmbeddedControllerFields_NeverThrowsOnATableCutShort()
    {
        var table = SyntheticAml.ThinkPad();

        for (var length = 0; length <= table.Length; length++)
        {
            _ = Aml.MapEmbeddedControllerFields(table.AsSpan(0, length));
        }
    }

    [Fact]
    public void MapEmbeddedControllerFields_NeverThrowsOnGarbage()
    {
        var random = new Random(20261212);
        var table = SyntheticAml.ThinkPad();

        for (var round = 0; round < 500; round++)
        {
            var garbled = (byte[])table.Clone();
            for (var flips = 0; flips < 8; flips++)
                garbled[random.Next(36, garbled.Length)] = (byte)random.Next(256);

            _ = Aml.MapEmbeddedControllerFields(garbled);
        }

        var noise = new byte[4096];
        random.NextBytes(noise);
        _ = Aml.MapEmbeddedControllerFields(noise);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0x3F)]
    [InlineData(0x40)]
    [InlineData(0xFFF)]
    [InlineData(0x1000)]
    [InlineData(0xFFFFF)]
    [InlineData(0x100000)]
    public void TryReadPkgLength_ReadsEveryEncodedLength(int length)
    {
        var encoded = SyntheticAml.PkgLength(length);

        Assert.True(Aml.TryReadPkgLength(encoded, 0, out var read, out var next));
        Assert.Equal((length, encoded.Length), (read, next));
    }
}
