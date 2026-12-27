using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Ec.Discovery;
using TinyFanControl.Hardware.Ec.Firmware;
using TinyFanControl.Hardware.Ec.Profiles;
using TinyFanControl.Hardware.Ec;
using TinyFanControl.Hardware.Platform;
using TinyFanControl.Hardware.Tests.Lhm;
using TinyFanControl.Persistence;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Ec;

/// <summary>
/// Reads this machine's own ACPI tables, so runs only with <c>TINYFANCONTROL_HARDWARE_TESTS=1</c>. Needs no elevation, and
/// never reaches the embedded controller.
/// </summary>
public sealed class RealFirmwareTests
{
    public RealFirmwareTests()
    {
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable(RealHardware.OptInVariable) == "1",
            $"Set {RealHardware.OptInVariable}=1 to read this machine's firmware.");
    }

    [Fact]
    public void ReadDsdt_GivesThisMachinesTable()
    {
        var dsdt = AcpiTables.Read("DSDT");

        Assert.NotNull(dsdt);
        Assert.Equal("DSDT"u8.ToArray(), dsdt[..4]);
    }

    [Fact]
    public void AThinkPadsFirmware_DeclaresItsFanWhereTheBuiltInProfileLooks()
    {
        var machine = MachineIdentity.Current();
        Assert.SkipUnless(machine.SystemFamily.StartsWith("ThinkPad", StringComparison.OrdinalIgnoreCase), "This machine is not a ThinkPad.");

        var fields = Assert.IsType<EcFirmware>(EcFirmware.OfThisMachine()).Fields;

        Assert.True(fields.Has("HFSP", 0x2F, 8), "HFSP is not at 0x2F.");
        Assert.True(fields.Has("HSPD", 0x84, 16), "HSPD is not at 0x84.");
        var (_, profile, _) = Assert.NotNull(BuiltInProfiles.Match(BuiltInProfiles.All, machine, fields));
        Assert.NotEmpty(profile.Temperatures);
    }

    [Fact]
    public void AThinkPadsOwnCode_RanksItsFanModeFirst()
    {
        var machine = MachineIdentity.Current();
        Assert.SkipUnless(machine.SystemFamily.StartsWith("ThinkPad", StringComparison.OrdinalIgnoreCase), "This machine is not a ThinkPad.");
        var candidates = Assert.IsType<EcFirmware>(EcFirmware.OfThisMachine()).Controls;

        foreach (var candidate in candidates)
            TestContext.Current.TestOutputHelper?.WriteLine($"{candidate.Score} {candidate.Pattern} {candidate.Field.Name}: {candidate.Evidence}");

        var top = Assert.IsType<ControlCandidate>(candidates.FirstOrDefault(), exactMatch: true);
        Assert.Equal(("HFSP", 0x2F, "mode byte"), (top.Field.Name, top.Field.Offset, top.Pattern));
        var control = Assert.IsType<EcFanControl>(top.Control, exactMatch: true);
        Assert.Equal((0x80, (byte?)0x40), (control.AutoValue, control.FullValue));
    }

    [Fact]
    public void Probe_KeepsThisUnvalidatedThinkPadClosedWithoutReachingTheController()
    {
        var machine = MachineIdentity.Current();
        Assert.SkipUnless(machine.SystemFamily.StartsWith("ThinkPad", StringComparison.OrdinalIgnoreCase), "This machine is not a ThinkPad.");
        var folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var opened = false;
        var backend = new EcBackend(
            new ExperimentalOptions(),
            Path.Combine(folder, "ec.driven"),
            new EcStore(Path.Combine(folder, "ec-profile.json")),
            machine,
            EcFirmware.OfThisMachine,
            _ =>
            {
                opened = true;
                return null;
            },
            BuiltInProfiles.All);

        var probe = backend.Probe();

        Assert.Equal(ProbeResult.Unsupported, probe.Result);
        Assert.Contains("Not validated", probe.Reason);
        Assert.False(opened);
    }
    [Fact]
    public void AThinkPadsReadPlan_KeepsTheFanAndLeavesOutItsWindowsAndCommands()
    {
        var machine = MachineIdentity.Current();
        Assert.SkipUnless(machine.SystemFamily.StartsWith("ThinkPad", StringComparison.OrdinalIgnoreCase), "This machine is not a ThinkPad.");

        var plan = Assert.IsType<EcFirmware>(EcFirmware.OfThisMachine()).ReadPlan;

        foreach (var field in plan.Fields)
            TestContext.Current.TestOutputHelper?.WriteLine($"read {field.Name} 0x{field.Register:X2}/{field.Width}");
        foreach (var field in plan.Skipped)
            TestContext.Current.TestOutputHelper?.WriteLine($"skip {field.Name} 0x{field.Offset:X2}: {field.Reason}");

        var read = plan.Fields.Select(field => field.Name).ToHashSet();
        Assert.Superset(new HashSet<string> { "HFSP", "HSPD", "TMP0" }, read);
        Assert.DoesNotContain("HIID", read);
        Assert.DoesNotContain(read, name => name.StartsWith("SB", StringComparison.Ordinal));
    }
}
