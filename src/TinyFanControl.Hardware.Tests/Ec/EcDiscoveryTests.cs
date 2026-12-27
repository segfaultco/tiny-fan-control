using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Ec.Firmware;
using TinyFanControl.Core.Models;
using TinyFanControl.Hardware.Ec.Discovery;
using TinyFanControl.Hardware.Ec.Profiles;
using TinyFanControl.Hardware.Ec.Transport;
using TinyFanControl.Hardware.Ec;
using TinyFanControl.Hardware.Platform;
using TinyFanControl.Persistence;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Ec;

public sealed class EcDiscoveryTests : IDisposable
{
    /// <summary>A machine no profile is built in for.</summary>
    private static readonly MachineIdentity Unknown = new("Contoso", "Book 14", "CB14", "1.0", "Contoso Book");

    private readonly string folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly AutoTime time = new();
    private readonly FakeEc device = new();
    private readonly FakeCpuLoad load = new();
    private readonly List<byte> openedWith = [];
    private int referenceReads;
    private float? cpuTemperature = 50f;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string ProfilePath => Path.Combine(folder, "ec-profile.json");

    private EcStore Store => new(ProfilePath);

    private string MarkPath => Path.Combine(folder, EcStore.TestMarkFileName);

    private string DevicePath => Path.Combine(folder, EcStore.DeviceProfileFileName);

    public void Dispose()
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    /// <summary>
    /// An unknown laptop's firmware: it declares two temperatures, a mode byte and a speed, and its code writes 0x80, 0 and
    /// 7 to the mode byte and tests it for 0x40.
    /// </summary>
    internal static byte[] UnknownLaptopDsdt() => new SyntheticAml()
        .Region("ECOR", space: 0x03, offset: 0)
        .Field("ECOR", (null, 0x60 * 8), ("TMP0", 8), ("TMP1", 8), (null, (0x93 - 0x62) * 8), ("FCTL", 8), (null, 8), ("FSPD", 16))
        .Store(0x80, @"\_SB.PCI0.LPCB.EC0.FCTL")
        .Store(0, "FCTL")
        .Store(7, "FCTL")
        .Compare("FCTL", 0x40)
        .Build();

    [Fact]
    public async Task Discover_OnAnUnknownMachine_OffersTheFirmwaresControlWithoutTheController()
    {
        var report = await Discovery(machine: Unknown, dsdt: UnknownLaptopDsdt).DiscoverAsync(null, Token);

        var candidate = Assert.Single(report.Candidates);
        Assert.Equal(("Found in the firmware", false), (candidate.Kind, candidate.TestPassed));
        Assert.Contains("FCTL (0x93)", candidate.Summary);
        Assert.Contains(candidate.TestSteps, line => line.Contains("makes the CPU work"));
        Assert.Contains(report.Notes, note => note.StartsWith("No fan profile fits", StringComparison.Ordinal));
        Assert.Contains(report.Notes, note => note.Contains("FSPD (0x95)"));
        AssertTheControllerWasNeverReached();
        Assert.Equal(0, load.Starts);
    }

    [Fact]
    public async Task Discover_OnThisThinkPadWithTheShippedProfiles_OffersTheControlItsFirmwarePointsTo()
    {
        var report = await Discovery(dsdt: SyntheticAml.ThinkPadWithItsCode, profiles: BuiltInProfiles.All).DiscoverAsync(null, Token);

        var candidate = Assert.Single(report.Candidates);
        Assert.Equal("Found in the firmware", candidate.Kind);
        Assert.Contains("HFSP (0x2F), 9 levels", candidate.Summary);
        AssertTheControllerWasNeverReached();
    }

    [Fact]
    public async Task TestFound_ReadsUnderLoadThenTestsTheLevels()
    {
        HeatsUnderLoad();
        var discovery = await DiscoveredAsync(Discovery(dsdt: SyntheticAml.ThinkPadWithItsCode, profiles: BuiltInProfiles.All));
        var progress = new List<DiscoveryProgress>();

        var outcome = await discovery.TestAsync(0, Reference, new Reporter(progress.Add), Token);

        Assert.True(outcome.Passed, outcome.Summary);
        Assert.True(outcome.HandedBack);
        Assert.Equal(["0", "1", "2", "3", "4", "5", "6", "7", "Full"], outcome.Levels.Select(level => level.Label));
        Assert.Equal((1, false), (load.Starts, load.IsRunning));
        Assert.Contains(progress, report => report.Phase == "Load");
        Assert.Contains(progress, report => report.Phase == "Test");
        Assert.True(progress.Select(report => report.Fraction).SequenceEqual(progress.Select(report => report.Fraction).Order()));
        Assert.Equal(0x80, device.Registers[FakeEc.FanControl]);
        AssertOnlyItsControlWasWritten();
        Assert.False(File.Exists(MarkPath));
        Assert.False(File.Exists(DevicePath));
    }

    [Fact]
    public async Task TestFound_WritesNothingWhenTheReadsDontFindTheFan()
    {
        HeatsUnderLoad(fanTurns: false);
        var discovery = await DiscoveredAsync(Discovery(dsdt: SyntheticAml.ThinkPadWithItsCode, profiles: BuiltInProfiles.All));

        var outcome = await discovery.TestAsync(0, Reference, null, Token);

        Assert.False(outcome.Passed);
        Assert.True(outcome.HandedBack);
        Assert.StartsWith("Nothing was written", outcome.Summary);
        Assert.Equal(0, device.Writes);
        Assert.Throws<InvalidOperationException>(() => discovery.Accept(0));
        Assert.False(File.Exists(DevicePath));
    }

    [Fact]
    public async Task AcceptFound_SavesTheDeviceProfileThatTheBackendDrivesTheFanWith()
    {
        HeatsUnderLoad();
        var discovery = await DiscoveredAsync(Discovery(dsdt: SyntheticAml.ThinkPadWithItsCode, profiles: BuiltInProfiles.All));
        Assert.True((await discovery.TestAsync(0, Reference, null, Token)).Passed);

        Assert.Equal(EcBackend.BackendId, discovery.Accept(0));

        var (saved, problem) = Store.RehydrateDeviceProfile();
        Assert.Null(problem);
        Assert.Equal(("ThinkPad X1 Carbon Gen 8", "thinkpad v1", "ThinkPad X1 Carbon Gen 8"), (saved!.Profile.Name, saved.Confirms, saved.SystemFamily));
        Assert.Equal((FakeEc.FanControl, (byte)0x80, FakeEc.FanSpeed), (saved.Profile.Fan.Control!.Register, saved.Profile.Fan.Control.AutoValue, saved.Profile.Fan.RpmRegister));
        Assert.Contains(saved.Profile.Temperatures, temperature => temperature.Name == "TMP0");
        Assert.Contains(saved.Evidence, line => line.StartsWith("Speed: HSPD (0x84)", StringComparison.Ordinal));
        Assert.False(File.Exists(ProfilePath));

        using var session = await Backend(SyntheticAml.ThinkPadWithItsCode, BuiltInProfiles.All).OpenAsync(Token);
        var controller = Assert.IsType<LevelController>(Assert.Single(session.Fans).FanController);
        Assert.Equal(9, controller.Levels.Count);
    }

    [Fact]
    public async Task AcceptFound_OnAMachineWithoutAFamily_NamesTheProfileAfterItsProduct()
    {
        HeatsUnderLoad();
        var machine = FakeEc.ThinkPad with { SystemFamily = "" };
        var discovery = await DiscoveredAsync(Discovery(machine: machine, dsdt: SyntheticAml.ThinkPadWithItsCode, profiles: BuiltInProfiles.All));
        Assert.True((await discovery.TestAsync(0, Reference, null, Token)).Passed);

        discovery.Accept(0);

        Assert.Equal(machine.Product, Store.RehydrateDeviceProfile().Device?.Profile.Name);
    }

    [Fact]
    public async Task AcceptFound_OnAThinkPadThatNeverNamesFullSpeed_UsesOnlyTheValuesItsFirmwareDoes()
    {
        HeatsUnderLoad();
        var discovery = await DiscoveredAsync(Discovery(dsdt: SyntheticAml.ThinkPadWithoutFullSpeed, profiles: BuiltInProfiles.All));

        Assert.True((await discovery.TestAsync(0, Reference, null, Token)).Passed);
        discovery.Accept(0);
        var own = Assert.Single((await discovery.DiscoverAsync(null, Token)).Candidates);
        Assert.Equal("Your fan profile", own.Kind);
        Assert.True((await discovery.TestAsync(own.Index, Reference, null, Token)).Passed);
        discovery.Accept(own.Index);

        Assert.DoesNotContain(device.Written, write => write.Value == 0x40);
        Assert.Null(Store.RehydrateDeviceProfile().Device!.Confirms);
        using var session = await Backend(SyntheticAml.ThinkPadWithoutFullSpeed, BuiltInProfiles.All).OpenAsync(Token);
        var controller = Assert.IsType<LevelController>(Assert.Single(session.Fans).FanController);
        Assert.Equal(["0", "1", "2", "3", "4", "5", "6", "7"], controller.Levels.Select(level => level.Label));
        Assert.Equal(100f, controller.Levels[^1].Percent);
    }

    [Fact]
    public async Task Discover_WithTheDevicesProfile_OffersItAsTheUsersOwn()
    {
        Store.PersistDeviceProfile(EcDeviceProfileTests.Device());

        var report = await Discovery(dsdt: SyntheticAml.ThinkPadWithItsCode, profiles: BuiltInProfiles.All).DiscoverAsync(null, Token);

        var candidate = Assert.Single(report.Candidates);
        Assert.Equal("Your fan profile", candidate.Kind);
        Assert.Contains(candidate.Evidence, line => line.StartsWith("Speed: HSPD (0x84)", StringComparison.Ordinal));
        AssertTheControllerWasNeverReached();
    }

    [Fact]
    public async Task AcceptOwn_SavesTheDevicesProfileAgainWithEveryLevelItsTestMeasured()
    {
        var made = EcDeviceProfileTests.Device();
        var control = made.Profile.Fan.Control!;
        Store.PersistDeviceProfile(made with
        {
            Profile = made.Profile.WithControl(control with { Levels = [control.Levels[0], control.Levels[^1]] }),
        });
        var discovery = await DiscoveredAsync(Discovery(dsdt: SyntheticAml.ThinkPadWithItsCode, profiles: BuiltInProfiles.All));

        var outcome = await discovery.TestAsync(0, Reference, null, Token);
        Assert.True(outcome.Passed, outcome.Summary);
        Assert.Equal(EcBackend.BackendId, discovery.Accept(0));

        var (saved, problem) = Store.RehydrateDeviceProfile();
        Assert.Null(problem);
        Assert.Equal(9, saved!.Profile.Fan.Control!.Levels.Count);
        Assert.Equal(outcome.Summary, saved.Test);
        Assert.NotEqual(made.Made, saved.Made);
        Assert.False(File.Exists(ProfilePath));
        Assert.Equal(0, load.Starts);
    }

    [Fact]
    public async Task AcceptOwn_SavesEveryLevelEvenWhereTwoRunTheFanAlike()
    {
        // The lowest levels may all leave the fan stopped, and the top ones run it alike, or slower than the level below.
        Store.PersistDeviceProfile(EcDeviceProfileTests.Device());
        var discovery = await DiscoveredAsync(Discovery(dsdt: SyntheticAml.ThinkPadWithItsCode, profiles: BuiltInProfiles.All));
        device.BeforeRead = _ => device.FixedRpm = device.Registers[FakeEc.FanControl] switch
        {
            1 or 2 => 0,
            6 => 5800,
            7 => 5700,
            _ => null,
        };

        var outcome = await discovery.TestAsync(0, Reference, null, Token);
        Assert.True(outcome.Passed, outcome.Summary);
        Assert.EndsWith("The test measured each of its 9 levels.", outcome.Summary);
        discovery.Accept(0);

        var (saved, problem) = Store.RehydrateDeviceProfile();
        Assert.Null(problem);
        var control = saved!.Profile.Fan.Control!;
        Assert.Equal(["0", "1", "2", "3", "4", "5", "6", "7", "Full"], control.Levels.Select(level => level.Label));
        Assert.Equal((byte?)0x40, control.FullValue);
        Assert.Null(control.Problem());
        Assert.Equal([0f, 0.1f, 0.2f], control.Levels.Take(3).Select(level => MathF.Round(level.Percent, 1)));
        Assert.Equal([99.8f, 99.9f, 100f], control.Levels.TakeLast(3).Select(level => MathF.Round(level.Percent, 1)));
    }

    [Fact]
    public async Task AcceptFound_RefusesWhenTheFirmwareChangedSinceTheTest()
    {
        HeatsUnderLoad();
        var dsdt = SyntheticAml.ThinkPadWithItsCode();
        var discovery = await DiscoveredAsync(Discovery(dsdt: () => dsdt, profiles: BuiltInProfiles.All));
        Assert.True((await discovery.TestAsync(0, Reference, null, Token)).Passed);
        dsdt = EcEvidenceTests.Dsdt();

        Assert.Contains("lays out the embedded controller differently", Assert.Throws<InvalidOperationException>(() => discovery.Accept(0)).Message);
        Assert.False(File.Exists(DevicePath));
    }

    [Fact]
    public async Task HandBackAfterCrash_OfAFoundControl_WritesTheValueTheFirmwareHandsBackWith()
    {
        HeatsUnderLoad();
        var discovery = await DiscoveredAsync(Discovery(dsdt: SyntheticAml.ThinkPadWithItsCode, profiles: BuiltInProfiles.All));
        await discovery.TestAsync(0, Reference, SilenceAt("Measuring level 2"), Token);
        device.IsSilent = false;
        Assert.NotEqual(0x80, device.Registers[FakeEc.FanControl]);

        var handBack = EcRecovery.HandBackAfterCrash(Store, FakeEc.ThinkPad, SyntheticAml.Firmware(SyntheticAml.ThinkPadWithItsCode), Open, BuiltInProfiles.All);

        Assert.True(handBack?.HandedBack, handBack?.Message);
        Assert.Equal(0x80, device.Registers[FakeEc.FanControl]);
        Assert.False(File.Exists(MarkPath));
    }

    [Fact]
    public void HandBackAfterCrash_OfAFoundControl_NeverWritesWhatTheFirmwareDoesNot()
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(MarkPath, """{ "register": 47, "autoValue": 129 }""");

        var handBack = EcRecovery.HandBackAfterCrash(Store, FakeEc.ThinkPad, SyntheticAml.Firmware(SyntheticAml.ThinkPadWithItsCode), Open, BuiltInProfiles.All);

        Assert.False(handBack?.HandedBack);
        Assert.Contains("stays closed", handBack?.Message);
        AssertTheControllerWasNeverReached();
    }

    [Fact]
    public async Task Discover_OnThisThinkPadWithTheShippedProfiles_OffersNothing()
    {
        var report = await Discovery(profiles: BuiltInProfiles.All).DiscoverAsync(null, Token);

        Assert.Empty(report.Candidates);
        Assert.Contains(report.Notes, note => note.Contains("Not validated on a ThinkPad X1 Carbon Gen 8"));
        Assert.Contains(report.Notes, note => note.Contains("8 embedded controller fields") && note.Contains("HSPD (0x84)"));
        AssertTheControllerWasNeverReached();
    }

    [Fact]
    public async Task Discover_WithoutTheFirmwaresTables_OffersNothing()
    {
        var report = await Discovery(machine: Unknown, dsdt: () => null).DiscoverAsync(null, Token);

        Assert.Empty(report.Candidates);
        AssertTheControllerWasNeverReached();
    }

    [Fact]
    public async Task Discover_OfAProfileValidatedForMonitoring_OffersNoTest()
    {
        var report = await Discovery(profiles: Validated.MonitorOnly).DiscoverAsync(null, Token);

        Assert.Empty(report.Candidates);
        Assert.Contains(report.Notes, note => note.Contains("monitoring only"));
        AssertTheControllerWasNeverReached();
    }

    [Fact]
    public async Task Discover_OffersTheValidatedControlWithoutReachingTheController()
    {
        var progress = new List<DiscoveryProgress>();

        var report = await Discovery().DiscoverAsync(new Reporter(progress.Add), Token);

        var candidate = Assert.Single(report.Candidates);
        Assert.Equal((0, "Validated for this model", false), (candidate.Index, candidate.Kind, candidate.TestPassed));
        Assert.Contains(candidate.TestSteps, line => line.Contains("After at most 12 minutes"));
        Assert.Contains("ThinkPad X1 Carbon Gen 8 fan control", candidate.Summary);
        Assert.Contains(candidate.Evidence, line => line.Contains("Validated on a ThinkPad X1 Carbon Gen 8"));
        Assert.Equal(1f, progress[^1].Fraction);
        AssertTheControllerWasNeverReached();
    }

    [Fact]
    public async Task Discover_WhileRecoveryIsPending_OffersNothing()
    {
        var control = ValidatedControl();
        Store.PersistTestMark(new EcTestMark(control.Register, control.AutoValue));

        var report = await Discovery().DiscoverAsync(null, Token);

        Assert.Empty(report.Candidates);
        Assert.Contains(report.Notes, note => note.Contains("couldn't confirm"));
        AssertTheControllerWasNeverReached();
    }

    [Fact]
    public async Task Test_MeasuresEachLevelAndHandsTheFanBack()
    {
        var discovery = await DiscoveredAsync();

        var outcome = await discovery.TestAsync(0, Reference, null, Token);

        Assert.True(outcome.Passed, outcome.Summary);
        Assert.True(outcome.HandedBack);
        Assert.Equal(["0", "1", "2", "3", "4", "5", "6", "7", "Full"], outcome.Levels.Select(level => level.Label));
        Assert.Equal([0f, 600f, 1200f, 1800f, 2400f, 3000f, 3600f, 4200f, 5800f], outcome.Levels.Select(level => level.Rpm ?? -1));
        Assert.Equal(0x80, device.Registers[FakeEc.FanControl]);
        Assert.Equal([FakeEc.FanSpeed], openedWith);
        AssertOnlyItsControlWasWritten();
        Assert.True(time.Elapsed <= DiscoveryTimings.Default.TestLimit);
    }

    [Fact]
    public async Task Test_MeasuresEachLevelOnceTheFanSettledAtIt()
    {
        var discovery = await DiscoveredAsync();
        SlowsAndSpeedsUpGradually();

        var outcome = await discovery.TestAsync(0, Reference, null, Token);

        // Read too soon after full speed, the lowest levels would still turn faster than the ones above them.
        Assert.True(outcome.Passed, outcome.Summary);
        Assert.Equal([0f, 600f, 1200f, 1800f, 2400f, 3000f, 3600f, 4200f, 5800f], outcome.Levels.Select(level => level.Rpm ?? -1));
        Assert.True(time.Elapsed <= DiscoveryTimings.Default.TestLimit);
    }

    [Fact]
    public async Task Test_WaitsOutAFanThatSlowsDownInSteps()
    {
        // A ThinkPad's controller lowers the fan in steps it holds for seconds: three reads alike are one step, not the level.
        var discovery = await DiscoveredAsync();
        ChangesSpeedInSteps(rpm: 600, every: TimeSpan.FromSeconds(3));

        var outcome = await discovery.TestAsync(0, Reference, null, Token);

        Assert.True(outcome.Passed, outcome.Summary);
        Assert.Equal([0f, 600f, 1200f, 1800f, 2400f, 3000f, 3600f, 4200f, 5800f], outcome.Levels.Select(level => level.Rpm ?? -1));
        Assert.True(time.Elapsed <= DiscoveryTimings.Default.TestLimit);
    }

    [Fact]
    public async Task Test_SaysWhenItStartsWriting()
    {
        var discovery = await DiscoveredAsync();
        var progress = new List<DiscoveryProgress>();

        await discovery.TestAsync(0, Reference, new Reporter(progress.Add), Token);

        Assert.False(progress.Single(report => report.Text == "Reading the fan's speed before the test").Writing);
        Assert.True(progress.Single(report => report.Text == "Running the fan at full speed").Writing);
        Assert.True(progress.Single(report => report.Text == "Measuring level 0").Writing);
        Assert.False(progress[^1].Writing);
    }

    [Fact]
    public async Task Test_FailsWhenTheSpeedNeverRises()
    {
        var discovery = await DiscoveredAsync();
        device.FixedRpm = 2600;

        var outcome = await discovery.TestAsync(0, Reference, null, Token);

        Assert.False(outcome.Passed);
        Assert.Contains("didn't speed up enough", outcome.Summary);
        Assert.True(outcome.HandedBack);
        Assert.Equal(0x80, device.Registers[FakeEc.FanControl]);
        AssertOnlyItsControlWasWritten();
    }

    [Fact]
    public async Task Test_SlowsAFanThatAlreadyRunsFastThenSpeedsItUp()
    {
        // Still warm from the reads under load, the firmware runs the fan too close to full speed for it to clearly rise.
        var discovery = await DiscoveredAsync();
        device.FirmwareRpm = () => 5000;

        var outcome = await discovery.TestAsync(0, Reference, null, Token);

        Assert.True(outcome.Passed, outcome.Summary);
        Assert.StartsWith("The fan already ran at ", outcome.Summary);
        Assert.Contains("so the test slowed it to its lowest level first. The fan went from 0", outcome.Summary);
        Assert.Equal(0x80, device.Registers[FakeEc.FanControl]);
        AssertOnlyItsControlWasWritten();
    }

    [Fact]
    public async Task Test_IgnoresOneWrongReadOfTheSpeedItStartsFrom()
    {
        var discovery = await DiscoveredAsync();
        var speedReads = 0;
        device.BeforeRead = register =>
        {
            // The first reading: the high byte twice around the low one.
            if (register is FakeEc.FanSpeed or FakeEc.FanSpeed + 1)
                device.FixedRpm = speedReads++ < 3 ? 11_000 : null;
        };

        var outcome = await discovery.TestAsync(0, Reference, null, Token);

        Assert.True(outcome.Passed, outcome.Summary);
        Assert.StartsWith("The fan went from 2", outcome.Summary); // not slowed first, as a fan already near full speed is
    }

    [Fact]
    public async Task Test_FailsWhenTheFanOnlyWindsDownAsTheLaptopCools()
    {
        var discovery = await DiscoveredAsync();
        var start = time.GetTimestamp();
        device.BeforeRead = register =>
        {
            if (register == FakeEc.FanSpeed)
                device.FixedRpm = (int)Math.Max(2000, 5000 - 150 * time.GetElapsedTime(start).TotalSeconds);
        };

        var outcome = await discovery.TestAsync(0, Reference, null, Token);

        Assert.False(outcome.Passed);
        Assert.Contains("slowed it to its lowest level first", outcome.Summary);
        Assert.Contains("didn't speed up enough", outcome.Summary);
        Assert.True(outcome.HandedBack);
        Assert.Equal(0x80, device.Registers[FakeEc.FanControl]);
    }

    [Fact]
    public async Task Test_HandsTheFanBackAfterTheControllerFailedMidTest()
    {
        var discovery = await DiscoveredAsync();
        device.FailingWrite = 3;

        var outcome = await discovery.TestAsync(0, Reference, null, Token);

        Assert.False(outcome.Passed);
        Assert.True(outcome.HandedBack);
        Assert.Equal((FakeEc.FanControl, (byte)0x80), device.Written[^1]);
    }

    [Fact]
    public async Task Test_SaysSoWhenTheFanCantBeHandedBack()
    {
        var discovery = await DiscoveredAsync();

        var outcome = await discovery.TestAsync(0, Reference, SilenceAt("Measuring level 2"), Token);

        Assert.False(outcome.Passed);
        Assert.False(outcome.HandedBack);
        Assert.Contains("couldn't be handed back", outcome.Summary);
        Assert.Equal(new EcTestMark(FakeEc.FanControl, 0x80), Store.RehydrateTestMark());
    }

    [Fact]
    public async Task Test_WhenCancelled_HandsTheFanBackFirstAndClearsTheMark()
    {
        var discovery = await DiscoveredAsync();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var progress = new Reporter(report =>
        {
            if (report.Text == "Measuring level 3")
                cancel.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => discovery.TestAsync(0, Reference, progress, cancel.Token));

        Assert.Equal(0x80, device.Registers[FakeEc.FanControl]);
        Assert.DoesNotContain(device.Written, write => write.Value == 3);
        Assert.False(File.Exists(MarkPath));
        AssertOnlyItsControlWasWritten();
    }

    [Fact]
    public async Task Test_CancellationBeforeTheFirstWriteLeavesTheControllerAlone()
    {
        var discovery = await DiscoveredAsync();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => discovery.TestAsync(0, Reference, new Reporter(_ => cancel.Cancel()), cancel.Token));

        Assert.Equal(0, device.Writes);
        Assert.False(File.Exists(MarkPath));
    }

    [Fact]
    public async Task Test_AfterAnUnconfirmedHandBack_IsRefusedUntilRecovery()
    {
        var discovery = await DiscoveredAsync();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var progress = new Reporter(report =>
        {
            if (report.Text != "Measuring level 3") return;
            device.IsSilent = true;
            cancel.Cancel();
        });

        var outcome = await discovery.TestAsync(0, Reference, progress, cancel.Token);
        device.IsSilent = false;
        var writes = device.Writes;

        Assert.False(outcome.HandedBack);
        Assert.Contains("cancelled", outcome.Summary);
        Assert.Contains("couldn't be handed back", outcome.Summary);
        await Assert.ThrowsAsync<InvalidOperationException>(() => discovery.TestAsync(0, Reference, null, Token));
        Assert.Empty((await discovery.DiscoverAsync(null, Token)).Candidates);
        Assert.Equal(writes, device.Writes);
        Assert.True(File.Exists(MarkPath));
    }

    [Fact]
    public async Task Test_RefusesToOverwriteASettingChangedSinceTheSearch()
    {
        var discovery = await DiscoveredAsync();
        device.Registers[FakeEc.FanControl] = 0x81;

        var outcome = await discovery.TestAsync(0, Reference, null, Token);

        Assert.False(outcome.Passed);
        Assert.Contains("Nothing was written", outcome.Summary);
        Assert.Equal(0, device.Writes);
        Assert.False(File.Exists(MarkPath));
    }

    [Fact]
    public async Task Test_StopsAndHandsTheFanBackAtItsLimit()
    {
        var slow = DiscoveryTimings.Default with { TestLimit = TimeSpan.FromSeconds(20) };
        var discovery = await DiscoveredAsync(Discovery(timings: slow));

        var outcome = await discovery.TestAsync(0, Reference, null, Token);

        Assert.False(outcome.Passed);
        Assert.Contains("longer than 20 s", outcome.Summary);
        Assert.True(time.Elapsed <= slow.TestLimit);
        Assert.Equal(0x80, device.Registers[FakeEc.FanControl]);
    }

    [Theory]
    [InlineData(95f, "The CPU reached 95 °C, so the test stopped.")]
    [InlineData(null, "The CPU's temperature couldn't be read, so the test stopped.")]
    public async Task Test_StopsAndHandsTheFanBackWhenTheCpuGetsTooHotOrCantBeRead(float? temperature, string why)
    {
        var discovery = await DiscoveredAsync();
        var progress = new Reporter(report =>
        {
            if (report.Text == "Measuring level 0")
                cpuTemperature = temperature;
        });

        var outcome = await discovery.TestAsync(0, Reference, progress, Token);

        Assert.False(outcome.Passed);
        Assert.True(outcome.HandedBack);
        Assert.StartsWith(why, outcome.Summary);
        Assert.Equal([0x40, 0, 0x80], device.Written.Select(write => write.Value)); // full speed, level 0, and back at once
        Assert.False(File.Exists(MarkPath));
        Assert.Throws<InvalidOperationException>(() => discovery.Accept(0));
    }

    [Theory]
    [InlineData(95f)]
    [InlineData(null)]
    public async Task Test_WritesNothingWhenTheCpuIsTooHotOrCantBeRead(float? temperature)
    {
        var discovery = await DiscoveredAsync();
        cpuTemperature = temperature;

        var outcome = await discovery.TestAsync(0, Reference, null, Token);

        Assert.False(outcome.Passed);
        Assert.Contains("Nothing was written", outcome.Summary);
        Assert.Equal(0, device.Writes);
        Assert.False(File.Exists(MarkPath));
    }

    [Fact]
    public async Task Test_RefusesACandidateThatDoesNotExist()
    {
        var discovery = await DiscoveredAsync();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => discovery.TestAsync(7, Reference, null, Token));
    }

    [Fact]
    public async Task Test_OfAControlNoLongerValidated_NeverOpensTheController()
    {
        byte[]? table = SyntheticAml.ThinkPad();
        var discovery = await DiscoveredAsync(Discovery(dsdt: () => table));
        table = null;

        await Assert.ThrowsAsync<InvalidOperationException>(() => discovery.TestAsync(0, Reference, null, Token));

        AssertTheControllerWasNeverReached();
    }

    [Fact]
    public async Task Test_MarksTheFanAsDrivenBeforeItsFirstWrite()
    {
        var discovery = await DiscoveredAsync();
        bool? markedBeforeWriting = null;
        device.BeforeWrite = () => markedBeforeWriting ??= device.Writes == 0 && File.Exists(MarkPath);

        await discovery.TestAsync(0, Reference, null, Token);

        Assert.True(markedBeforeWriting);
        Assert.False(File.Exists(MarkPath));
    }

    [Fact]
    public async Task Accept_SavesTheOptInThatTheBackendDrivesTheFanWith()
    {
        var discovery = await DiscoveredAsync();
        await discovery.TestAsync(0, Reference, null, Token);

        Assert.Equal(EcBackend.BackendId, discovery.Accept(0));

        using var session = await Backend().OpenAsync(Token);
        var controller = Assert.IsType<LevelController>(Assert.Single(session.Fans).FanController);
        Assert.Equal(9, controller.Levels.Count);
        Assert.Equal(Validated.OptIn(), Store.RehydrateSelection().Selection);
    }

    [Fact]
    public async Task Accept_RefusesAControlThatHasNotPassedItsTest()
    {
        var discovery = await DiscoveredAsync();
        device.FixedRpm = 2600;
        await discovery.TestAsync(0, Reference, null, Token);

        Assert.Throws<InvalidOperationException>(() => discovery.Accept(0));
        Assert.False(File.Exists(ProfilePath));
    }

    [Fact]
    public async Task Accept_WhileRecoveryIsPending_RefusesAControlThatPassedItsTest()
    {
        var discovery = await DiscoveredAsync();
        Assert.True((await discovery.TestAsync(0, Reference, null, Token)).Passed);
        var control = ValidatedControl();
        Store.PersistTestMark(new EcTestMark(control.Register, control.AutoValue));

        var refused = Assert.Throws<InvalidOperationException>(() => discovery.Accept(0));

        Assert.Contains("couldn't confirm", refused.Message);
        Assert.False(File.Exists(ProfilePath));
    }

    [Fact]
    public async Task Discover_AgainForgetsTheCandidatesBefore()
    {
        var discovery = await DiscoveredAsync();
        await discovery.TestAsync(0, Reference, null, Token);

        var report = await discovery.DiscoverAsync(null, Token);

        Assert.Throws<ArgumentOutOfRangeException>(() => discovery.Accept(0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => discovery.TestAsync(0, Reference, null, Token));
        var current = report.Candidates[0].Index;
        Assert.Throws<InvalidOperationException>(() => discovery.Accept(current));
        Assert.True((await discovery.TestAsync(current, Reference, null, Token)).Passed);
        Assert.Equal(EcBackend.BackendId, discovery.Accept(current));
    }

    [Fact]
    public async Task HandBackAfterCrash_WritesTheAutoValueAndClearsTheMark()
    {
        var discovery = await DiscoveredAsync();
        await discovery.TestAsync(0, Reference, SilenceAt("Measuring level 2"), Token);
        device.IsSilent = false;
        Assert.NotEqual(0x80, device.Registers[FakeEc.FanControl]);

        var handBack = HandBack(Validated.Control);

        Assert.True(handBack?.HandedBack, handBack?.Message);
        Assert.Equal(0x80, device.Registers[FakeEc.FanControl]);
        Assert.False(File.Exists(MarkPath));
    }

    [Fact]
    public void HandBackAfterCrash_WithoutAMark_DoesNothing()
    {
        Assert.Null(HandBack(Validated.Control));
        AssertTheControllerWasNeverReached();
    }

    [Fact]
    public void HandBackAfterCrash_KeepsTheMarkWhenTheControllerCantBeReached()
    {
        var control = ValidatedControl();
        Store.PersistTestMark(new EcTestMark(control.Register, control.AutoValue));

        var handBack = EcRecovery.HandBackAfterCrash(Store, FakeEc.ThinkPad, SyntheticAml.Firmware(SyntheticAml.ThinkPad), _ => null, Validated.Control);

        Assert.False(handBack?.HandedBack);
        Assert.Contains("can't reach the embedded controller", handBack?.Message);
        Assert.True(File.Exists(MarkPath));
    }

    [Fact]
    public void HandBackAfterCrash_KeepsTheMarkWhenTheControllerFails()
    {
        var control = ValidatedControl();
        Store.PersistTestMark(new EcTestMark(control.Register, control.AutoValue));
        device.IsSilent = true;

        var handBack = HandBack(Validated.Control);

        Assert.False(handBack?.HandedBack);
        Assert.True(File.Exists(MarkPath));
    }

    [Theory]
    [InlineData("not a mark")]
    [InlineData("{}")]
    [InlineData("{\"register\":47}")]
    public void HandBackAfterCrash_NeverOpensTheControllerForAMarkItCantRead(string contents)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(MarkPath, contents);

        var handBack = HandBack(Validated.Control);

        Assert.False(handBack?.HandedBack);
        Assert.Contains("can't be read", handBack?.Message);
        AssertTheControllerWasNeverReached();
    }

    public static TheoryData<string> IncompatibleRecoveries => ["shipped", "other firmware", "monitor only", "other register", "other machine"];

    [Theory]
    [MemberData(nameof(IncompatibleRecoveries))]
    public void HandBackAfterCrash_NeverOpensTheControllerForAnIncompatibleMark(string incompatible)
    {
        Directory.CreateDirectory(folder);
        var register = incompatible == "other register" ? (byte)0x93 : FakeEc.FanControl;
        File.WriteAllText(MarkPath, $$"""{ "register": {{register}}, "autoValue": 128 }""");
        var profiles = incompatible switch
        {
            "shipped" => BuiltInProfiles.All,
            "other firmware" => Validated.OtherFirmware,
            "monitor only" => Validated.MonitorOnly,
            _ => Validated.Control,
        };
        var machine = incompatible == "other machine" ? Unknown : FakeEc.ThinkPad;

        var handBack = EcRecovery.HandBackAfterCrash(Store, machine, SyntheticAml.Firmware(SyntheticAml.ThinkPad), Open, profiles);

        Assert.False(handBack?.HandedBack);
        Assert.Contains("stays closed", handBack?.Message);
        Assert.True(File.Exists(MarkPath));
        AssertTheControllerWasNeverReached();
    }

    private static EcFanControl ValidatedControl() =>
        EcPolicy.Authorize(FakeEc.ThinkPad, EcFirmware.Of(SyntheticAml.ThinkPad()), Validated.Control, null, null).Authority!.Profile.Fan.Control!;

    private void AssertTheControllerWasNeverReached()
    {
        Assert.Empty(openedWith);
        Assert.Equal((0, 0), (device.Reads, device.Writes));
        Assert.Equal(0, referenceReads);
    }

    private void AssertOnlyItsControlWasWritten() =>
        Assert.All(device.Written, write =>
        {
            Assert.Equal(FakeEc.FanControl, write.Register);
            Assert.Contains(write.Value, new byte[] { 0x80, 0x40, 0, 1, 2, 3, 4, 5, 6, 7 });
        });

    private IEmbeddedController? Open(byte register)
    {
        openedWith.Add(register);
        return device;
    }

    private EcHandBack? HandBack(IReadOnlyList<IBuiltInProfile> profiles) =>
        EcRecovery.HandBackAfterCrash(Store, FakeEc.ThinkPad, SyntheticAml.Firmware(SyntheticAml.ThinkPad), Open, profiles);

    private EcDiscovery Discovery(
        MachineIdentity? machine = null,
        Func<byte[]?>? dsdt = null,
        IReadOnlyList<IBuiltInProfile>? profiles = null,
        DiscoveryTimings? timings = null) =>
        new(
            Store,
            machine ?? FakeEc.ThinkPad,
            SyntheticAml.Firmware(dsdt ?? SyntheticAml.ThinkPad),
            Open,
            time,
            timings ?? DiscoveryTimings.Default,
            profiles ?? Validated.Control,
            load,
            EvidenceTimings.Default);

    /// <summary>
    /// Makes <see cref="device"/> a laptop whose CPU warms while the load runs, from 45 °C toward 85 °C, and whose firmware
    /// turns the fan on above 55 °C.
    /// </summary>
    private void HeatsUnderLoad(bool fanTurns = true)
    {
        var temperature = 45.0;
        var updated = time.GetTimestamp();
        device.BeforeRead = _ =>
        {
            var now = time.GetTimestamp();
            var seconds = time.GetElapsedTime(updated, now).TotalSeconds;
            updated = now;
            temperature += ((load.IsRunning ? 85 : 45) - temperature) * (1 - Math.Exp(-seconds / 8));
            device.Registers[0x78] = (byte)Math.Round(temperature);
            device.Registers[0x7D] = (byte)Math.Round(temperature);
        };
        device.FirmwareRpm = () => fanTurns && temperature >= 55 ? 1800 + (int)((temperature - 55) * 60) : 0;
    }

    /// <summary>Makes the fan change its speed by at most 500 RPM a second, as a real one does, rather than at once.</summary>
    private void SlowsAndSpeedsUpGradually()
    {
        double turning = device.Rpm;
        var updated = time.GetTimestamp();
        device.BeforeRead = register =>
        {
            if (register != FakeEc.FanSpeed)
                return;

            var now = time.GetTimestamp();
            var most = 500 * time.GetElapsedTime(updated, now).TotalSeconds;
            updated = now;
            turning += Math.Clamp(device.Rpm - turning, -most, most);
            device.FixedRpm = (int)Math.Round(turning);
        };
    }

    /// <summary>Moves the fan toward the speed its control asks for by <paramref name="rpm"/> at a time, each step held for <paramref name="every"/>.</summary>
    private void ChangesSpeedInSteps(int rpm, TimeSpan every)
    {
        var turning = device.Rpm;
        var stepped = time.GetTimestamp();
        device.BeforeRead = register =>
        {
            if (register != FakeEc.FanSpeed)
                return;

            while (time.GetElapsedTime(stepped) >= every)
            {
                stepped += (long)(every.TotalSeconds * time.TimestampFrequency);
                turning += Math.Clamp(device.Rpm - turning, -rpm, rpm);
            }

            device.FixedRpm = turning;
        };
    }

    private EcBackend Backend(Func<byte[]?>? dsdt = null, IReadOnlyList<IBuiltInProfile>? profiles = null) =>
        new(Path.Combine(folder, "ec.driven"), Store, FakeEc.ThinkPad, SyntheticAml.Firmware(dsdt ?? SyntheticAml.ThinkPad), Open, profiles ?? Validated.Control);

    private async Task<EcDiscovery> DiscoveredAsync(EcDiscovery? discovery = null)
    {
        discovery ??= Discovery();
        await discovery.DiscoverAsync(null, Token);
        return discovery;
    }

    /// <summary>The CPU's temperature: only a test needs it, so reading it is counted.</summary>
    private ValueTask<float?> Reference(CancellationToken token)
    {
        referenceReads++;
        return ValueTask.FromResult(cpuTemperature);
    }

    /// <summary>Makes the controller stop answering at the step called <paramref name="text"/>.</summary>
    private Reporter SilenceAt(string text) => new(report =>
    {
        if (report.Text == text)
            device.IsSilent = true;
    });

    /// <summary>Reports on the caller's thread, unlike <see cref="Progress{T}"/>, so a test can act at an exact step.</summary>
    internal sealed class Reporter(Action<DiscoveryProgress> report) : IProgress<DiscoveryProgress>
    {
        public void Report(DiscoveryProgress value) => report(value);
    }
}
