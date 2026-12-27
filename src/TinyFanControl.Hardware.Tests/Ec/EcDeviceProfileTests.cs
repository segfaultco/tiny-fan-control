using System.Text.Json;
using System.Text.Json.Nodes;
using TinyFanControl.Hardware.Ec.Firmware;
using TinyFanControl.Hardware.Ec.Profiles;
using TinyFanControl.Hardware.Platform;
using TinyFanControl.Persistence;
using Xunit;

namespace TinyFanControl.Hardware.Tests.Ec;

public sealed class EcDeviceProfileTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    private string SelectionPath => Path.Combine(folder, "ec-profile.json");

    private string FilePath => Path.Combine(folder, EcStore.DeviceProfileFileName);

    public void Dispose()
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public void Authorize_DrivesTheFanWithTheDevicesProfileWhileItsFirmwareFits()
    {
        var (authority, reason) = Authorize(Device());

        Assert.Equal((true, true), (authority?.ControlValidated, authority?.MayControl));
        Assert.IsType<EcSource.Device>(authority!.Source);
        Assert.NotNull(authority.SessionProfile.Fan.Control);
        Assert.StartsWith("Your fan profile for this ThinkPad X1 Carbon Gen 8, made 2026-12-13", reason);
        Assert.Contains("confirms the built-in 'thinkpad v1' profile", reason);
    }

    [Fact]
    public void Authorize_KeepsADevicesProfileAfterAFirmwareUpdateThatKeepsTheLayout()
    {
        var updated = FakeEc.ThinkPad with { BiosVersion = "N2WET60W (1.50 )" };

        var (authority, _) = EcPolicy.Authorize(updated, ThinkPadFirmware, BuiltInProfiles.All, null, Device());

        Assert.True(authority?.MayControl);
    }

    [Fact]
    public void Authorize_LeavesADevicesProfileAloneWhenTheLayoutChanged()
    {
        var (authority, reason) = EcPolicy.Authorize(FakeEc.ThinkPad, EcFirmware.Of(EcEvidenceTests.Dsdt()), BuiltInProfiles.All, null, Device());

        Assert.Null(authority);
        Assert.Contains("lays out the embedded controller differently", reason);
    }

    [Fact]
    public void Authorize_LeavesADevicesProfileAloneOnAnotherModel()
    {
        var other = FakeEc.ThinkPad with { SystemFamily = "ThinkPad T14 Gen 1" };

        var (authority, reason) = EcPolicy.Authorize(other, ThinkPadFirmware, BuiltInProfiles.All, null, Device());

        Assert.Null(authority);
        Assert.Contains("is for another model", reason);
    }

    public static TheoryData<string> Tampered => ["control register", "auto value", "level value", "speed register", "temperature register"];

    [Theory]
    [MemberData(nameof(Tampered))]
    public void Authorize_LeavesADevicesProfileAloneWhenItNamesWhatTheFirmwareDoesNot(string tampered)
    {
        var device = Device();
        var profile = device.Profile;
        var control = profile.Fan.Control!;
        profile = tampered switch
        {
            "control register" => profile with { Fan = profile.Fan with { Control = control with { Register = 0x30 } } },
            "auto value" => profile with { Fan = profile.Fan with { Control = control with { AutoValue = 0x81 } } },
            "level value" => profile with { Fan = profile.Fan with { Control = control with { Levels = [.. control.Levels.SkipLast(1), new EcLevel("Full", 0x7F, 100f)], FullValue = 0x7F } } },
            "speed register" => profile with { Fan = profile.Fan with { RpmRegister = 0x7C } },
            _ => profile with { Temperatures = [new EcTemperature(0x30, "NONE")] },
        };

        var (authority, reason) = Authorize(device with { Profile = profile });

        Assert.Null(authority);
        Assert.Contains("doesn't declare for a fan", reason);
    }

    [Fact]
    public void Authorize_PrefersABuiltInControlValidatedHere()
    {
        var (authority, _) = EcPolicy.Authorize(FakeEc.ThinkPad, ThinkPadFirmware, Validated.Control, null, Device());

        Assert.Equal(Validated.Source, authority?.Source);
    }

    [Fact]
    public void Store_SavesAndLoadsTheProfile()
    {
        var store = new EcStore(SelectionPath);
        var device = Device();

        store.PersistDeviceProfile(device);
        var (loaded, problem) = store.RehydrateDeviceProfile();

        Assert.Null(problem);
        Assert.Equal(JsonSerializer.Serialize(device), JsonSerializer.Serialize(loaded));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    public void Store_IgnoresAFileItCantUse(string contents)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(FilePath, contents);

        var (loaded, problem) = new EcStore(SelectionPath).RehydrateDeviceProfile();

        Assert.Null(loaded);
        Assert.Contains("ignored", problem);
    }

    [Theory]
    [InlineData("manufacturer")]
    [InlineData("systemFamily")]
    [InlineData("product")]
    [InlineData("biosVersion")]
    [InlineData("layout")]
    [InlineData("evidence")]
    [InlineData("test")]
    public void Store_IgnoresAProfileWithoutAValue(string property)
    {
        var store = new EcStore(SelectionPath);
        store.PersistDeviceProfile(Device());
        var json = JsonNode.Parse(File.ReadAllText(FilePath))!.AsObject();
        Assert.True(json.ContainsKey(property));
        json[property] = null;
        File.WriteAllText(FilePath, json.ToJsonString());

        var (loaded, problem) = store.RehydrateDeviceProfile();

        Assert.Null(loaded);
        Assert.Contains("ignored", problem);
    }

    [Fact]
    public void Layout_ChangesWhenAFieldMoves()
    {
        var thinkPad = ThinkPadFirmware.Layout;

        Assert.Equal(thinkPad, EcFirmware.Of(SyntheticAml.ThinkPad()).Layout);
        Assert.NotEqual(thinkPad, EcFirmware.Of(EcEvidenceTests.Dsdt()).Layout);
    }

    /// <summary>The firmware of <see cref="FakeEc.ThinkPad"/>, with the code that drives its fan.</summary>
    internal static EcFirmware ThinkPadFirmware { get; } = EcFirmware.Of(SyntheticAml.ThinkPadWithItsCode());

    private static (EcAuthority? Authority, string Reason) Authorize(EcDeviceProfile device) =>
        EcPolicy.Authorize(FakeEc.ThinkPad, ThinkPadFirmware, BuiltInProfiles.All, null, device);

    /// <summary>What discovery saves on <see cref="FakeEc.ThinkPad"/> once the control the firmware points to passed.</summary>
    internal static EcDeviceProfile Device()
    {
        var shipped = EcPolicy.Authorize(FakeEc.ThinkPad, ThinkPadFirmware, Validated.Control, null, null).Authority!.Profile;
        return new EcDeviceProfile(
            shipped,
            FakeEc.ThinkPad.Manufacturer,
            FakeEc.ThinkPad.SystemFamily,
            FakeEc.ThinkPad.Product,
            FakeEc.ThinkPad.BiosVersion,
            ThinkPadFirmware.Layout,
            "thinkpad v1",
            ["Speed: HSPD (0x84), 0 RPM idle, up to 4,103 RPM under load, score 0.95."],
            "The fan followed each level.",
            new DateTimeOffset(2026, 12, 13, 10, 7, 0, TimeSpan.FromHours(1)));
    }
}
