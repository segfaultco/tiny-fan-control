using System;
using System.Resources;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Windows.ApplicationModel.Resources;

namespace TinyFanControl.WinUI3.Models;

/// <summary>
/// Text that code shows, in the language of Windows. It is in <c>Strings\&lt;language&gt;\Resources.resw</c>, each under
/// the name it has here; text that XAML alone shows is there too, under its <c>x:Uid</c>. UI thread only.
/// </summary>
/// <remarks>
/// Each is looked up once and kept: a lookup crosses into WinRT and makes a new string, and some of these are shown again
/// on every reading. So a change of language takes a restart.
/// </remarks>
public static class Strings
{
    private static readonly ResourceLoader Loader = new();

    // The service and the tray.
    public static string Connected => field ??= Get();
    public static string ServiceUnavailable => field ??= Get();
    public static string Connecting => field ??= Get();
    public static string WaitingForService => field ??= Get();
    public static string OpenApp => field ??= Get();
    public static string Exit => field ??= Get();
    public static string Cancel => field ??= Get();

    // The page for a service that can't be reached.
    public static string ServiceShowDetails => field ??= Get();
    public static string ServiceHideDetails => field ??= Get();
    public static string ServiceStart => field ??= Get();
    public static string ServiceRestart => field ??= Get();
    public static string ServiceOpenServices => field ??= Get();
    public static string ServiceDownload => field ??= Get();
    public static CompositeFormat ServiceAsksForAdministrator => field ??= GetFormat();
    public static string ServiceIsBeingStarted => field ??= Get();
    public static string ServiceIsBeingRestarted => field ??= Get();
    public static string ServiceIsBeingChecked => field ??= Get();
    public static string ServiceStartDeclined => field ??= Get();
    public static string ServiceStartFailed => field ??= Get();
    public static string ServiceRestartFailed => field ??= Get();
    public static string ServiceStartedNoAnswer => field ??= Get();
    public static string ServiceStoppedAgain => field ??= Get();
    public static string ServicesNotOpened => field ??= Get();
    public static CompositeFormat ServiceDownloadAt => field ??= GetFormat();
    public static string ServiceIfNot => field ??= Get();
    public static string ServiceThen => field ??= Get();
    public static string ServiceStepDiagnose => field ??= Get();
    public static string ServiceStepReport => field ??= Get();
    public static string ServiceStoppedTitle => field ??= Get();
    public static string ServiceStoppedText => field ??= Get();
    public static string ServiceDisabledTitle => field ??= Get();
    public static string ServiceDisabledText => field ??= Get();
    public static string ServiceDisabledStep1 => field ??= Get();
    public static string ServiceDisabledStep2 => field ??= Get();
    public static string ServiceNotAnsweringTitle => field ??= Get();
    public static string ServiceNotAnsweringText => field ??= Get();
    public static string ServiceStartingTitle => field ??= Get();
    public static string ServiceStartingText => field ??= Get();
    public static string ServiceNotInstalledTitle => field ??= Get();
    public static string ServiceNotInstalledText => field ??= Get();
    public static string ServiceMismatchTitle => field ??= Get();
    public static string ServiceMismatchText => field ??= Get();
    public static string ServiceUnknownTitle => field ??= Get();
    public static string ServiceUnknownText => field ??= Get();

    // Fans.
    public static string Auto => field ??= Get();
    public static string AutoNoCurve => field ??= Get();
    public static string FollowThisCurve => field ??= Get();
    public static string LeaveToFirmware => field ??= Get();
    public static string FollowsACurve => field ??= Get();
    public static string MonitorOnly => field ??= Get();
    public static string DutyCycle => field ??= Get();
    public static string UnknownControl => field ??= Get();
    public static CompositeFormat Follows => field ??= GetFormat();
    public static CompositeFormat FanRunsNot => field ??= GetFormat();
    public static CompositeFormat RunsNot => field ??= GetFormat();
    public static CompositeFormat TableRange => field ??= GetFormat();
    public static CompositeFormat FirmwareCurveSteps => field ??= GetFormat();
    public static CompositeFormat BoostUpTo => field ??= GetFormat();
    public static CompositeFormat UnassignedHeader => field ??= GetFormat();
    public static CompositeFormat MoreFans => field ??= GetFormat();
    private static string LevelCountOne => field ??= Get();
    private static CompositeFormat LevelCountOther => field ??= GetFormat();
    private static string FanCountOne => field ??= Get();
    private static CompositeFormat FanCountOther => field ??= GetFormat();
    private static string DegradedCountOne => field ??= Get();
    private static CompositeFormat DegradedCountOther => field ??= GetFormat();

    // Curves.
    public static string NoSensor => field ??= Get();
    public static string NoFans => field ??= Get();
    public static string NoTemperatureSensor => field ??= Get();
    public static string HoldInFirmware => field ??= Get();
    public static string HoldOff => field ??= Get();
    public static CompositeFormat SpeedingUp => field ??= GetFormat();
    public static CompositeFormat SlowingDown => field ??= GetFormat();
    public static CompositeFormat Holding => field ??= GetFormat();
    public static CompositeFormat WouldHold => field ??= GetFormat();
    public static CompositeFormat PointTemperatureName => field ??= GetFormat();
    public static CompositeFormat HysteresisHeader => field ??= GetFormat();
    public static CompositeFormat OperatingPoint => field ??= GetFormat();
    public static CompositeFormat SlowWhenHot => field ??= GetFormat();
    public static string BoostOverAuto => field ??= Get();
    public static CompositeFormat BoostLimit => field ??= GetFormat();
    public static CompositeFormat OverlayReason => field ??= GetFormat();
    public static string OverlayWhen => field ??= Get();
    public static CompositeFormat OverlayOthers => field ??= GetFormat();
    private static string OverlayCaptionOne => field ??= Get();
    private static CompositeFormat OverlayCaptionOther => field ??= GetFormat();
    public static CompositeFormat NowOnCurve => field ??= GetFormat();
    public static string NoMoreFans => field ??= Get();
    public static string NoCurvesYet => field ??= Get();
    public static string CurveName => field ??= Get();
    public static string RenameTitle => field ??= Get();
    public static string Rename => field ??= Get();
    public static CompositeFormat DeleteTitle => field ??= GetFormat();
    public static string DeleteNoFans => field ??= Get();
    private static string DeleteFansOne => field ??= Get();
    private static CompositeFormat DeleteFansOther => field ??= GetFormat();
    public static string Delete => field ??= Get();

    // Presets.
    public static string PresetSilent => field ??= Get();
    public static string PresetSilentHint => field ??= Get();
    public static string PresetBalanced => field ??= Get();
    public static string PresetBalancedHint => field ??= Get();
    public static string PresetPerformance => field ??= Get();
    public static string PresetPerformanceHint => field ??= Get();
    public static string PresetFullSpeed => field ??= Get();
    public static string PresetFullSpeedHint => field ??= Get();
    public static string PresetCustom => field ??= Get();
    public static string PresetCustomEdited => field ??= Get();
    public static CompositeFormat PresetButtonName => field ??= GetFormat();
    public static CompositeFormat PresetNow => field ??= GetFormat();

    // The tray flyout's lanes.
    public static string Sensor => field ??= Get();
    public static CompositeFormat LaneRange => field ??= GetFormat();
    public static string LaneNoReadings => field ??= Get();

    // The machine.
    public static string NotSetUpYet => field ??= Get();
    public static string MachineTower => field ??= Get();
    public static string MachineSmallFormFactor => field ??= Get();
    public static string MachineMiniPc => field ??= Get();
    public static string MachineLaptop => field ??= Get();
    public static string MachineHandheld => field ??= Get();
    private static CompositeFormat MachineModelOne => field ??= GetFormat();
    private static CompositeFormat MachineModelOther => field ??= GetFormat();
    public static string PositionFront => field ??= Get();
    public static string PositionTop => field ??= Get();
    public static string PositionRear => field ??= Get();
    public static string PositionBottom => field ??= Get();
    public static string PositionSide => field ??= Get();
    public static string PositionCpuCooler => field ??= Get();
    public static string PositionGraphicsCard => field ??= Get();
    public static string PositionLeft => field ??= Get();
    public static string PositionCenter => field ??= Get();
    public static string PositionRight => field ??= Get();
    public static string PositionNone => field ??= Get();
    public static string PlacedNone => field ??= Get();
    private static string PlacedAllOne => field ??= Get();
    private static CompositeFormat PlacedAllOther => field ??= GetFormat();
    private static CompositeFormat PlacedSomeOne => field ??= GetFormat();
    private static CompositeFormat PlacedSomeOther => field ??= GetFormat();

    // Updates.
    public static CompositeFormat VersionAvailable => field ??= GetFormat();
    public static CompositeFormat UpdatedTo => field ??= GetFormat();
    public static string UpdateFailed => field ??= Get();
    public static string UpdateRetry => field ??= Get();
    public static string Install => field ??= Get();
    public static CompositeFormat DownloadingVersion => field ??= GetFormat();
    public static string DownloadingUpdate => field ??= Get();
    public static CompositeFormat InstallingVersion => field ??= GetFormat();
    public static string InstallingUpdate => field ??= Get();
    public static string ClosesWhenDone => field ??= Get();
    public static string ClosesAndReopens => field ??= Get();
    public static string InstallTitle => field ??= Get();
    public static string InstallText => field ??= Get();
    public static CompositeFormat InstallLosesOne => field ??= GetFormat();
    public static CompositeFormat InstallLosesOther => field ??= GetFormat();

    // Buttons and switches.
    public static string Next => field ??= Get();
    public static string Back => field ??= Get();
    public static string On => field ??= Get();
    public static string Off => field ??= Get();

    // The settings.
    public static CompositeFormat AppVersion => field ??= GetFormat();
    public static string ComingLater => field ??= Get();
    public static string KeepInTrayOn => field ??= Get();
    public static string KeepInTrayOff => field ??= Get();
    public static string NoUpdater => field ??= Get();
    public static string CheckInterval => field ??= Get();
    public static CompositeFormat CouldNotChange => field ??= GetFormat();
    public static string CheckFailed => field ??= Get();
    public static string CheckForUpdates => field ??= Get();
    public static string InstallTheUpdate => field ??= Get();
    public static CompositeFormat InstallVersion => field ??= GetFormat();
    public static string CopyFailed => field ??= Get();
    public static string ClipboardInUse => field ??= Get();
    public static string Copied => field ??= Get();
    public static string BrowserFailed => field ??= Get();
    public static CompositeFormat RepositoryIsAt => field ??= GetFormat();
    public static CompositeFormat SettingsUnread => field ??= GetFormat();
    public static string CheckingForUpdates => field ??= Get();
    public static string DownloadingStatus => field ??= Get();
    public static string InstallingStatus => field ??= Get();
    public static string UpToDate => field ??= Get();
    public static string NotCheckedYet => field ??= Get();
    public static CompositeFormat LastCheckedToday => field ??= GetFormat();
    public static CompositeFormat LastChecked => field ??= GetFormat();

    // Feedback.
    public static string SavingDiagnostics => field ??= Get();
    public static CompositeFormat DiagnosticsSaved => field ??= GetFormat();
    public static CompositeFormat DiagnosticsFailed => field ??= GetFormat();
    public static CompositeFormat ReportAt => field ??= GetFormat();

    // The hardware flyout.
    public static string ConnectingToService => field ??= Get();
    public static string ServiceDisconnected => field ??= Get();
    public static string NoBackends => field ??= Get();
    private static string BackendCountOne => field ??= Get();
    private static CompositeFormat BackendCountOther => field ??= GetFormat();
    public static string SensorUnitOne => field ??= Get();
    public static string SensorUnitOther => field ??= Get();
    public static string FanUnitOne => field ??= Get();
    public static string FanUnitOther => field ??= Get();
    public static string DeviceUnit => field ??= Get();
    public static string BackendEc => field ??= Get();
    public static string BackendDemo => field ??= Get();
    public static string BackendSimulated => field ??= Get();

    // What a new curve is named after.
    public static string HardwareBoard => field ??= Get();
    public static string HardwareCooler => field ??= Get();
    public static string HardwareDrive => field ??= Get();
    public static string HardwareMemory => field ??= Get();
    public static string HardwareSystem => field ??= Get();
    public static string CurveStem => field ??= Get();

    // The new-curve dialog.
    public static string WizardSensor => field ??= Get();
    public static string WizardSensorTitle => field ??= Get();
    public static string WizardSensorHelp => field ??= Get();
    public static string WizardFans => field ??= Get();
    public static string WizardFansTitle => field ??= Get();
    public static string WizardFansHelp => field ??= Get();
    public static string WizardShape => field ??= Get();
    public static string WizardShapeTitle => field ??= Get();
    public static string WizardShapeHelp => field ??= Get();
    public static CompositeFormat WizardStep => field ??= GetFormat();
    public static string CreateCurve => field ??= Get();
    public static string NoneControllable => field ??= Get();
    private static string AlsoMonitoredOne => field ??= Get();
    private static CompositeFormat AlsoMonitoredOther => field ??= GetFormat();
    public static CompositeFormat WizardSummary => field ??= GetFormat();
    public static CompositeFormat WizardSummaryNow => field ??= GetFormat();

    // The machine setup.
    public static CompositeFormat SetupStep => field ??= GetFormat();
    public static string SetupMachineTitle => field ??= Get();
    public static string SetupFindTitle => field ??= Get();
    public static string SetupFansTitle => field ??= Get();
    public static string SetupMachineHelp => field ??= Get();
    public static string SetupMachineHelpLast => field ??= Get();
    public static string SetupFindHelp => field ??= Get();
    public static string SkipSetup => field ??= Get();
    public static string Finish => field ??= Get();
    public static string SkipStep => field ??= Get();
    public static string FinishSetup => field ??= Get();
    public static string SkipFinding => field ??= Get();
    public static string NextFind => field ??= Get();
    public static string NextPositions => field ??= Get();
    public static string FinderHelpOne => field ??= Get();
    public static string FinderHelpOther => field ??= Get();
    public static string FacingLaptop => field ??= Get();
    public static string FacingHandheld => field ??= Get();
    public static string FacingSmall => field ??= Get();
    public static string FacingMini => field ??= Get();
    public static string FacingTower => field ??= Get();
    public static string IconsSpin => field ??= Get();
    public static string TestDialogTitle => field ??= Get();
    public static string TestDialogWrites => field ??= Get();
    public static string RunTheTest => field ??= Get();
    public static string GroupControllable => field ??= Get();
    public static string GroupExplanation => field ??= Get();
    private static CompositeFormat MovedOffOne => field ??= GetFormat();
    private static CompositeFormat MovedOffOther => field ??= GetFormat();
    public static string NoFansAdded => field ??= Get();
    public static string HintUseControl => field ??= Get();
    public static string HintNoFans => field ??= Get();
    public static CompositeFormat HintPlaceHere => field ??= GetFormat();
    public static CompositeFormat HintFound => field ??= GetFormat();
    public static CompositeFormat HintPlacing => field ??= GetFormat();
    public static CompositeFormat HintMove => field ??= GetFormat();
    public static string ControlAvailable => field ??= Get();
    public static string MonitoringSpeed => field ??= Get();
    public static CompositeFormat SpinUp => field ??= GetFormat();
    public static CompositeFormat SpinUpToFind => field ??= GetFormat();
    public static CompositeFormat StopFan => field ??= GetFormat();
    public static CompositeFormat PlaceHere => field ??= GetFormat();
    public static string DescribeTower => field ??= Get();
    public static string DescribeSmallFormFactor => field ??= Get();
    public static string DescribeMiniPc => field ??= Get();
    public static string DescribeLaptop => field ??= Get();
    public static string DescribeHandheld => field ??= Get();

    // Finding a fan's control.
    public static string TestPassed => field ??= Get();
    public static string TestAction => field ??= Get();
    public static CompositeFormat TestNamed => field ??= GetFormat();
    public static string UseControl => field ??= Get();
    public static CompositeFormat UseControlNamed => field ??= GetFormat();
    public static string HideEvidence => field ??= Get();
    public static CompositeFormat ShowEvidence => field ??= GetFormat();
    public static CompositeFormat EvidenceFor => field ??= GetFormat();
    public static CompositeFormat Level => field ??= GetFormat();
    public static string NotRead => field ??= Get();
    public static string TestingControl => field ??= Get();
    public static string SearchingFirmware => field ??= Get();
    public static string ReadingNote => field ??= Get();
    public static string TestingNote => field ??= Get();
    public static string SearchingNote => field ??= Get();
    private static string FoundOne => field ??= Get();
    private static CompositeFormat FoundOther => field ??= GetFormat();
    public static string TestUnconfirmed => field ??= Get();
    public static string TestResponded => field ??= Get();
    public static string TestNotPassed => field ??= Get();
    public static string HandingBack => field ??= Get();
    public static string Starting => field ??= Get();
    public static string NothingSavedFirmware => field ??= Get();
    public static string NothingSavedSearch => field ??= Get();
    public static string NothingSavedTest => field ??= Get();
    public static CompositeFormat AcceptedControl => field ??= GetFormat();

    // Finding which fan is which.
    public static CompositeFormat SecondsLeft => field ??= GetFormat();
    public static CompositeFormat FinderEnded => field ??= GetFormat();
    public static CompositeFormat FinderNoReading => field ??= GetFormat();
    public static CompositeFormat FinderLeadsOn => field ??= GetFormat();
    public static CompositeFormat FinderFullSpeed => field ??= GetFormat();
    public static CompositeFormat FinderAlongOne => field ??= GetFormat();
    public static CompositeFormat FinderAlongOther => field ??= GetFormat();
    public static CompositeFormat FinderSpeedingUp => field ??= GetFormat();
    public static CompositeFormat FinderNotTurning => field ??= GetFormat();
    public static CompositeFormat FinderNotSpeedingUp => field ??= GetFormat();

    // Counts have a text for one and a text for more. That is enough for the languages there are, but not for every
    // language. French counts none as one, so its texts that can say 0 are worded around it.

    public static string FanCount(int count) => count == 1 ? FanCountOne : FanCountOther.With(count);

    public static string LevelCount(int count) => count == 1 ? LevelCountOne : LevelCountOther.With(count);

    public static string DegradedCount(int count) => count == 1 ? DegradedCountOne : DegradedCountOther.With(count);

    public static string OverlayCaption(int points) => points == 1 ? OverlayCaptionOne : OverlayCaptionOther.With(points);

    public static string DeleteFans(int count) => count == 1 ? DeleteFansOne : DeleteFansOther.With(count);

    public static string PlacedAll(int total) => total == 1 ? PlacedAllOne : PlacedAllOther.With(total);

    public static string PlacedSome(int placed, int total) => (total == 1 ? PlacedSomeOne : PlacedSomeOther).With(placed, total);

    public static string MachineModel(string machine, int placed) => (placed == 1 ? MachineModelOne : MachineModelOther).With(machine, placed);

    public static string BackendCount(int count) => count == 1 ? BackendCountOne : BackendCountOther.With(count);

    public static string AlsoMonitored(int count) => count == 1 ? AlsoMonitoredOne : AlsoMonitoredOther.With(count);

    public static string MovedOff(string fan, string place, int room) => room == 1 ? MovedOffOne.With(fan, place) : MovedOffOther.With(fan, place, room);

    public static string Found(int controls) => controls == 1 ? FoundOne : FoundOther.With(controls);

    /// <summary>Fills in the text, with numbers written as the user's Windows writes them.</summary>
    public static string With<T>(this CompositeFormat format, T value) => string.Format(null, format, value);

    /// <inheritdoc cref="With{T}"/>
    public static string With<T1, T2>(this CompositeFormat format, T1 first, T2 second) => string.Format(null, format, first, second);

    /// <inheritdoc cref="With{T}"/>
    public static string With<T1, T2, T3>(this CompositeFormat format, T1 first, T2 second, T3 third) => string.Format(null, format, first, second, third);

    /// <inheritdoc cref="With{T}"/>
    public static string With(this CompositeFormat format, params ReadOnlySpan<object?> values) => string.Format(null, format, values);

    private static CompositeFormat GetFormat([CallerMemberName] string name = "") => CompositeFormat.Parse(Get(name));

    private static string Get([CallerMemberName] string name = "") =>
        Loader.GetString(name) is { Length: > 0 } text ? text : throw new MissingManifestResourceException($"There is no text named {name}.");
}
