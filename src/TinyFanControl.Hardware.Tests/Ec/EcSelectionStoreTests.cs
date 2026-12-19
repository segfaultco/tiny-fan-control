using TinyFanControl.Hardware.Ec.Firmware;
using TinyFanControl.Hardware.Ec.Profiles;
using TinyFanControl.Persistence;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Ec;

public sealed class EcSelectionStoreTests : IDisposable
{
    /// <summary>What an earlier version saved: a whole profile, registers included, that discovery found.</summary>
    internal const string LegacyProfile = """
        {
          "name": "Contoso Book 14",
          "source": "Discovered",
          "tested": true,
          "fan": {
            "control": { "register": 147, "autoValue": 4, "fullValue": 2, "levels": [ { "label": "High", "value": 2, "percentage": 100 } ] },
            "rpmRegister": 149,
            "rpmWidth": 16,
            "rpmBigEndian": true
          },
          "temperatures": [ { "register": 96, "name": "CPU" } ]
        }
        """;

    private readonly string folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    private string FilePath => Path.Combine(folder, "ec-profile.json");

    public void Dispose()
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public void Load_GivesNothingAndNoProblemWithoutAFile()
    {
        Assert.Equal((null, null), new EcStore(FilePath).RehydrateSelection());
    }

    [Fact]
    public void Save_ThenLoad_GivesTheSameChoice()
    {
        var store = new EcStore(FilePath);

        store.PersistSelection(Validated.OptIn());

        Assert.Equal((Validated.OptIn(), null), store.RehydrateSelection());
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Theory]
    [InlineData(LegacyProfile)]
    [InlineData("{ not json")]
    [InlineData("[]")]
    public void Load_IgnoresAFileFromAnEarlierVersionOrBroken(string content)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(FilePath, content);

        var (selection, problem) = new EcStore(FilePath).RehydrateSelection();

        Assert.Null(selection);
        Assert.Contains("grants nothing", problem);
    }

    [Fact]
    public void Load_SaysThatAFileHeldOpenCouldNotBeOpened_AndLeavesItAlone()
    {
        var store = new EcStore(FilePath);
        store.PersistSelection(Validated.OptIn());

        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var (selection, problem) = store.RehydrateSelection();

            Assert.Null(selection);
            Assert.Contains("couldn't be opened", problem);
        }

        Assert.Equal((Validated.OptIn(), null), store.RehydrateSelection());
    }

    [Fact]
    public void Fits_OnlyTheProfileVersionMachineAndFirmwareItWasMadeFor()
    {
        var source = Assert.IsType<EcSource.BuiltIn>(Assert.IsType<EcAuthority>(EcPolicy.Authorize(FakeEc.ThinkPad, EcFirmware.Of(SyntheticAml.ThinkPad()), Validated.Control, null, null).Authority).Source);
        var selection = Validated.OptIn();

        Assert.True(selection.Fits(source, FakeEc.ThinkPad));
        Assert.False(selection.Fits(source with { Version = 2 }, FakeEc.ThinkPad));
        Assert.False(selection.Fits(source with { Id = "other" }, FakeEc.ThinkPad));
        Assert.False(selection.Fits(source, FakeEc.ThinkPad with { BiosVersion = "N2WET60W (1.50 )" }));
    }
}
