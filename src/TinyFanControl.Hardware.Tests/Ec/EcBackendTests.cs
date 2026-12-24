using TinyFanControl.Core.Hardware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Ec.Profiles;
using TinyFanControl.Hardware.Ec;
using TinyFanControl.Hardware.Ec.Firmware;
using TinyFanControl.Hardware.Platform;
using TinyFanControl.Persistence;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Ec;

public sealed class EcBackendTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly FakeEc device = new();
    private readonly List<byte> openedWith = [];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string MarkPath => Path.Combine(folder, "ec.driven");

    private string ProfilePath => Path.Combine(folder, "ec-profile.json");

    public void Dispose()
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public void Probe_FindsAValidatedThinkPadByItsFirmware()
    {
        var probe = Backend().Probe();

        Assert.Equal(ProbeResult.Supported, probe.Result);
        Assert.Contains("ThinkPad X1 Carbon Gen 8", probe.Reason);
    }

    [Fact]
    public void Probe_ReadsOnlyTheFansSpeedToTellTheControllerAnswers()
    {
        _ = Backend().Probe();

        Assert.Equal([FakeEc.FanSpeed], openedWith);
        Assert.Equal(0, device.Writes);
    }

    [Fact]
    public async Task Probe_OfTheShippedProfiles_KeepsThisThinkPadClosed()
    {
        var backend = Backend(profiles: BuiltInProfiles.All);

        var probe = backend.Probe();

        Assert.Equal(ProbeResult.Unsupported, probe.Result);
        Assert.Contains("Not validated on a ThinkPad X1 Carbon Gen 8, firmware N2WET52W (1.42 )", probe.Reason);
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.OpenAsync(Token));
        Assert.Empty(openedWith);
    }

    [Fact]
    public async Task Probe_OfAProfileValidatedOnAnotherFirmware_NeverOpensTheController()
    {
        var backend = Backend(profiles: Validated.OtherFirmware);

        Assert.Equal(ProbeResult.Unsupported, backend.Probe().Result);
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.OpenAsync(Token));
        Assert.Empty(openedWith);
    }

    [Fact]
    public void Probe_TheExperimentalOptionGrantsNothing()
    {
        var probe = Backend(profiles: BuiltInProfiles.All, experimental: true).Probe();

        Assert.Equal(ProbeResult.Unsupported, probe.Result);
        Assert.Empty(openedWith);
    }

    [Fact]
    public void Probe_IgnoresAMachineThatIsNotALenovo()
    {
        var dell = new MachineIdentity("Dell Inc.", "XPS 15 9500", "05XYW7", "1.40.0", "XPS");

        Assert.Equal(ProbeResult.Unsupported, Backend(machine: dell).Probe().Result);
        Assert.Empty(openedWith);
    }

    [Fact]
    public void Probe_IgnoresALenovoThatIsNotAThinkPad()
    {
        var legion = FakeEc.ThinkPad with { SystemFamily = "Legion 5 15ACH6H" };

        Assert.Equal(ProbeResult.Unsupported, Backend(machine: legion).Probe().Result);
        Assert.Empty(openedWith);
    }

    [Fact]
    public void Probe_IgnoresAThinkPadWhoseFirmwareDeclaresTheFanElsewhere()
    {
        var table = new SyntheticAml()
            .Region("ECOR", space: 0x03, offset: 0)
            .Field("ECOR", (null, 0x2F * 8), ("HFSP", 8), (null, (0x86 - 0x30) * 8), ("HSPD", 16))
            .Build();

        var probe = Backend(dsdt: table).Probe();

        Assert.Equal(ProbeResult.Unsupported, probe.Result);
        Assert.Contains("No fan profile fits", probe.Reason);
        Assert.Empty(openedWith);
    }

    [Fact]
    public void Probe_SaysSoWhenWindowsGivesNoTables()
    {
        var probe = Backend(dsdt: null).Probe();

        Assert.Equal(ProbeResult.Unsupported, probe.Result);
        Assert.Contains("ACPI tables", probe.Reason);
        Assert.Empty(openedWith);
    }

    [Fact]
    public void Probe_SaysSoWhenTheControllerCantBeReached()
    {
        var backend = new EcBackend(new ExperimentalOptions(), MarkPath, new EcStore(ProfilePath), FakeEc.ThinkPad, SyntheticAml.Firmware(SyntheticAml.ThinkPad), _ => null, Validated.Control);

        Assert.Equal(ProbeResult.Unsupported, backend.Probe().Result);
    }

    [Fact]
    public async Task Probe_OfAnUnknownMachineWithAnEarlierVersionsProfile_NeverOpensTheController()
    {
        WriteLegacyProfile();
        var backend = Backend(machine: new MachineIdentity("Contoso", "Book 14", "B14", "1.0"), optIn: false);

        var probe = backend.Probe();

        Assert.Equal(ProbeResult.Unsupported, probe.Result);
        Assert.StartsWith("The saved fan choice", probe.Reason);
        await Assert.ThrowsAsync<InvalidOperationException>(() => backend.OpenAsync(Token));
        Assert.Empty(openedWith);
    }

    [Fact]
    public async Task Open_WithAnEarlierVersionsProfile_OnlyMonitors()
    {
        WriteLegacyProfile();

        using var session = await Backend(optIn: false).OpenAsync(Token);

        Assert.Empty(session.FanControllers);
        Assert.False(session.Fans[0].IsControllable);
    }

    [Fact]
    public async Task Open_WithoutTheUsersOptIn_OnlyMonitors()
    {
        using var session = await Backend(optIn: false).OpenAsync(Token);

        Assert.Empty(session.FanControllers);
        Assert.Contains("monitored only", session.Describe());
    }

    [Fact]
    public async Task Open_WithAnOptInForAnotherFirmware_OnlyMonitors()
    {
        new EcStore(ProfilePath).PersistSelection(Validated.OptIn(FakeEc.ThinkPad with { BiosVersion = "N2WET50W (1.40 )" }));

        using var session = await Backend(optIn: false).OpenAsync(Token);

        Assert.Empty(session.FanControllers);
    }

    [Fact]
    public async Task Open_OfAProfileValidatedForMonitoring_NeverControls()
    {
        using var session = await Backend(profiles: Validated.MonitorOnly).OpenAsync(Token);

        await session.UpdateAsync(ReadScope.All, Token);
        var fan = Assert.Single(session.Fans);
        await fan.Refresh(Token);

        Assert.False(fan.IsControllable);
        Assert.Empty(session.FanControllers);
        Assert.Equal(2600f, fan.CurrentSpeed);
        Assert.Throws<InvalidOperationException>(() => ((EcSession)session).WriteControl(0x00));
        Assert.Equal(0, device.Writes);
    }


    [Fact]
    public async Task Session_NamesTheFanAndTheTemperaturesThatRead()
    {
        using var session = await Backend().OpenAsync(Token);

        var fan = Assert.Single(session.Fans);
        Assert.Equal(("ec:fan/0", "ThinkPad X1 Carbon Gen 8 - Fan"), (fan.Id, fan.Name));
        Assert.Equal(["ec:temperature/78", "ec:temperature/79", "ec:temperature/7D", "ec:temperature/7E"], session.TemperatureSensors.Select(sensor => sensor.Id));
        Assert.Equal("ThinkPad X1 Carbon Gen 8 - EC TMP0", session.TemperatureSensors[0].Name);
    }

    [Fact]
    public async Task Session_OffersEveryLevelAndFullSpeed()
    {
        using var session = await Backend().OpenAsync(Token);

        var controller = Assert.IsType<LevelController>(Assert.Single(session.FanControllers));
        Assert.Equal(["0", "1", "2", "3", "4", "5", "6", "7", "Full"], controller.Levels.Select(level => level.Label));
    }

    [Fact]
    public async Task Acquire_RunsTheFanAtFullSpeed()
    {
        using var session = await Backend().OpenAsync(Token);

        await session.FanControllers[0].AcquireAsync(Token);

        Assert.Equal(0x40, device.Registers[FakeEc.FanControl]);
        Assert.True(File.Exists(MarkPath));
    }

    [Fact]
    public async Task SetLevel_WritesTheLevelsValue()
    {
        using var session = await Backend().OpenAsync(Token);
        var controller = (LevelController)session.FanControllers[0];
        await controller.AcquireAsync(Token);

        await controller.SetLevelAsync(3, Token);
        await session.UpdateAsync(ReadScope.All, Token);
        await session.Fans[0].Refresh(Token);

        Assert.Equal(3, device.Registers[FakeEc.FanControl]);
        Assert.Equal(1800f, session.Fans[0].CurrentSpeed);
    }

    [Fact]
    public async Task Release_WritesTheAutomaticValueAndForgetsTheMark()
    {
        using var session = await Backend().OpenAsync(Token);
        var controller = (LevelController)session.FanControllers[0];
        await controller.AcquireAsync(Token);
        await controller.SetLevelAsync(2, Token);

        await controller.ReleaseAsync(Token);

        Assert.Equal(0x80, device.Registers[FakeEc.FanControl]);
        Assert.False(File.Exists(MarkPath));
    }

    [Fact]
    public async Task Release_HandsBackAFanThatACrashLeftDriven()
    {
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(MarkPath, []);
        device.Registers[FakeEc.FanControl] = 0x00;

        using var session = await Backend().OpenAsync(Token);
        await FanController.ReleaseAllAsync(session.FanControllers, Token);

        Assert.Equal(0x80, device.Registers[FakeEc.FanControl]);
        Assert.False(File.Exists(MarkPath));
    }

    [Fact]
    public async Task Release_LeavesAFanNobodyDroveToTheController()
    {
        device.Registers[FakeEc.FanControl] = 0x05;
        using var session = await Backend().OpenAsync(Token);

        await FanController.ReleaseAllAsync(session.FanControllers, Token);

        Assert.Equal(0, device.Writes);
    }

    [Fact]
    public async Task SetLevel_WritesAgainWhenTheControllerLostTheFirstWrite()
    {
        using var session = await Backend().OpenAsync(Token);
        var controller = (LevelController)session.FanControllers[0];
        await controller.AcquireAsync(Token);
        device.WritesToLose = 1;

        await controller.SetLevelAsync(4, Token);

        Assert.Equal(4, device.Registers[FakeEc.FanControl]);
    }

    [Fact]
    public async Task SetLevel_FailsWhenTheControllerKeepsSomethingElse()
    {
        using var session = await Backend().OpenAsync(Token);
        var controller = (LevelController)session.FanControllers[0];
        await controller.AcquireAsync(Token);
        device.GarblesWrites = true;
        var writesBefore = device.Writes;

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.SetLevelAsync(4, Token));

        Assert.Contains("kept 0x05", exception.Message);
        Assert.Equal(2, device.Writes - writesBefore);
    }

    [Theory]
    [InlineData((byte)0x41)]
    [InlineData((byte)0x08)]
    [InlineData((byte)0xFF)]
    public async Task WriteControl_RefusesAValueTheProfileDoesNotName(byte value)
    {
        using var session = (EcSession)await Backend().OpenAsync(Token);

        Assert.Throws<InvalidOperationException>(() => session.WriteControl(value));
        Assert.Equal(0, device.Writes);
    }

    [Fact]
    public async Task UpdateAsync_ReadsOnlyTheDevicesInScope()
    {
        using var session = await Backend().OpenAsync(Token);
        var readsBefore = device.Reads;

        await session.UpdateAsync(ReadScope.Only(new HashSet<string> { "ec:temperature/79" }), Token);
        await session.TemperatureSensors[1].Refresh(Token);

        Assert.Equal(1, device.Reads - readsBefore);
        Assert.Equal(45f, session.TemperatureSensors[1].CurrentTemperature);
    }

    [Fact]
    public async Task UpdateAsync_GivesNoTemperatureForARegisterThatStopsReadingOne()
    {
        using var session = await Backend().OpenAsync(Token);
        device.Registers[0x78] = 0x80;

        await session.UpdateAsync(ReadScope.All, Token);
        await session.TemperatureSensors[0].Refresh(Token);

        Assert.Null(session.TemperatureSensors[0].CurrentTemperature);
    }

    [Fact]
    public async Task UpdateAsync_GivesEachSensorItsOwnReading_WhenSomeAreOutOfScopeOrDoNotAnswer()
    {
        using var session = await Backend().OpenAsync(Token);
        device.BeforeRead = register =>
        {
            if (register == 0x7D)
                throw new TimeoutException("This register lost its answer.");
        };

        await session.UpdateAsync(ReadScope.Only(new HashSet<string> { "ec:temperature/79", "ec:temperature/7D", "ec:temperature/7E" }), Token);
        foreach (var sensor in session.TemperatureSensors)
            await sensor.Refresh(Token);

        Assert.Equal([null, 45f, null, 36f], session.TemperatureSensors.Select(sensor => sensor.CurrentTemperature));
    }

    [Fact]
    public async Task UpdateAsync_DoesNotTearASpeedThatChangesBetweenItsBytes()
    {
        using var session = await Backend().OpenAsync(Token);
        device.FixedRpm = 0x01FF;
        var asked = new List<byte>();
        device.BeforeRead = register =>
        {
            asked.Add(register);
            if (register == FakeEc.FanSpeed)
                device.FixedRpm = 0x0200;
        };

        await session.UpdateAsync(ReadScope.All, Token);

        Assert.Equal([0x85, 0x84, 0x85, 0x78, 0x79, 0x7D, 0x7E, 0x85, 0x84, 0x85], asked);
        Assert.Equal((0x0200 * 1f, "48 45 38 36"), await ReadingsAsync(session));
    }

    [Theory]
    [InlineData(0x0B10, 0x0AFF, 0x0B00)]
    [InlineData(0x0AF0, 0x0B00, 0x0AFF)]
    public async Task UpdateAsync_RechecksTheHighByte_WhenTheSpeedCrossesBackIntoItsPreviousRange(int previous, int before, int after)
    {
        using var session = await Backend().OpenAsync(Token);
        device.FixedRpm = previous;
        await session.UpdateAsync(ReadScope.All, Token);

        // The speed crosses a byte boundary just after the low byte, back to the high byte of the previous update.
        device.FixedRpm = before;
        var tookLow = false;
        device.BeforeRead = register =>
        {
            if (tookLow)
                device.FixedRpm = after;
            if (register == FakeEc.FanSpeed)
                tookLow = true;
        };

        await session.UpdateAsync(ReadScope.All, Token);
        await session.Fans[0].Refresh(Token);

        Assert.Equal((float)after, session.Fans[0].CurrentSpeed);
    }

    /// <param name="answered">How many reads the controller answers before one gets lost.</param>
    /// <param name="read">The registers the update asks for, in order, the lost one included.</param>
    [Theory]
    [InlineData(0, new byte[] { 0x85, 0x85, 0x84, 0x85, 0x78, 0x79, 0x7D, 0x7E })]
    [InlineData(1, new byte[] { 0x85, 0x84, 0x85, 0x84, 0x85, 0x78, 0x79, 0x7D, 0x7E })]
    [InlineData(2, new byte[] { 0x85, 0x84, 0x85, 0x85, 0x84, 0x85, 0x78, 0x79, 0x7D, 0x7E })]
    [InlineData(3, new byte[] { 0x85, 0x84, 0x85, 0x78, 0x78, 0x79, 0x7D, 0x7E })]
    [InlineData(4, new byte[] { 0x85, 0x84, 0x85, 0x78, 0x79, 0x79, 0x7D, 0x7E })]
    public async Task UpdateAsync_StartsTheSpeedOverButKeepsTheTemperatures_WhenAReadGetsLost(int answered, byte[] read)
    {
        using var session = await Backend().OpenAsync(Token);
        var asked = Record(answered);

        await session.UpdateAsync(ReadScope.All, Token);

        Assert.Equal(read, asked);
        Assert.Equal((2600f, "48 45 38 36"), await ReadingsAsync(session));
    }

    [Theory]
    [InlineData(null, 40f, new byte[] { 0x84, 0x78, 0x79 })]
    [InlineData(0, null, new byte[] { 0x84, 0x78, 0x79 })]
    [InlineData(1, 40f, new byte[] { 0x84, 0x78, 0x78, 0x79 })]
    public async Task UpdateAsync_ReadsASpeedOfOneByteOnce(int? answered, float? speed, byte[] read)
    {
        var profile = new EcProfile("Laptop", new EcFanProfile(Control: null, FakeEc.FanSpeed, RpmWidth: 8, RpmBigEndian: false), [new(0x78, "TMP0"), new(0x79, "TMP1")]);
        using var session = new EcSession(device, profile, Validated.Source, new DrivenMark(MarkPath), new EcStore(ProfilePath), "a test");
        device.FixedRpm = 40;
        var asked = Record(answered);

        await session.UpdateAsync(ReadScope.All, Token);

        Assert.Equal(read, asked);
        Assert.Equal((speed, "48 45"), await ReadingsAsync(session));
    }

    /// <summary>Lists the registers the controller is asked for from now on, and loses one answer after <paramref name="answered"/> reads.</summary>
    private List<byte> Record(int? answered)
    {
        var asked = new List<byte>();
        device.BeforeRead = register =>
        {
            asked.Add(register);
            if (asked.Count == answered + 1)
                throw new TimeoutException("This answer got lost.");
        };
        return asked;
    }

    private static async Task<(float? Speed, string Temperatures)> ReadingsAsync(IHardwareSession session)
    {
        await session.Fans[0].Refresh(Token);
        foreach (var sensor in session.TemperatureSensors)
            await sensor.Refresh(Token);

        return (session.Fans[0].CurrentSpeed, string.Join(' ', session.TemperatureSensors.Select(sensor => sensor.CurrentTemperature)));
    }

    [Fact]
    public async Task Describe_ShowsTheProfileAndTheRegisters()
    {
        using var session = await Backend().OpenAsync(Token);

        var text = session.Describe();

        Assert.Contains("ThinkPad X1 Carbon Gen 8, built-in profile 'thinkpad', version 1, controlled", text);
        Assert.Contains("HFSP 0x2F/8", text);
        Assert.Contains("control 0x2F = 0x80", text);
        Assert.Contains("TMP2: 0x7A = 0x80, left out", text);
        Assert.Equal(0, device.Writes);
    }


    [Fact]
    public async Task Acquire_WhileATestsHandBackIsUnconfirmed_IsRefused()
    {
        using var session = await Backend().OpenAsync(Token);
        var controller = (LevelController)session.FanControllers[0];
        SetTestMark();

        var acquire = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.AcquireAsync(Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.SetLevelAsync(3, Token));

        Assert.Contains("couldn't confirm", acquire.Message);
        Assert.Equal(0, device.Writes);
        Assert.False(File.Exists(MarkPath));
        Assert.Contains("hand-back is unconfirmed", session.Describe());
    }

    [Fact]
    public async Task Release_WhileATestsHandBackIsUnconfirmed_StillHandsTheFanBack()
    {
        using var session = await Backend().OpenAsync(Token);
        var controller = (LevelController)session.FanControllers[0];
        await controller.AcquireAsync(Token);
        SetTestMark();

        await controller.ReleaseAsync(Token);

        Assert.Equal(0x80, device.Registers[FakeEc.FanControl]);
    }

    private void SetTestMark()
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "ec-test.driven"), """{ "register": 47, "autoValue": 128 }""");
    }

    private void WriteLegacyProfile()
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(ProfilePath, EcSelectionStoreTests.LegacyProfile);
    }

    private EcBackend Backend(MachineIdentity? machine = null, IReadOnlyList<IBuiltInProfile>? profiles = null, bool experimental = false, bool optIn = true) =>
        Backend(SyntheticAml.ThinkPad(), machine, profiles, experimental, optIn);

    /// <param name="optIn">Whether the user accepted the validated control, unless a test saved another choice already.</param>
    private EcBackend Backend(
        byte[]? dsdt,
        MachineIdentity? machine = null,
        IReadOnlyList<IBuiltInProfile>? profiles = null,
        bool experimental = false,
        bool optIn = true)
    {
        var store = new EcStore(ProfilePath);
        if (optIn && !File.Exists(ProfilePath))
            store.PersistSelection(Validated.OptIn());

        return new(
            new ExperimentalOptions { Experimental = experimental },
            MarkPath,
            store,
            machine ?? FakeEc.ThinkPad,
            () => dsdt is null ? null : EcFirmware.Of(dsdt),
            register =>
            {
                openedWith.Add(register);
                return device;
            },
            profiles ?? Validated.Control);
    }
}
