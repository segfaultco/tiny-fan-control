using TinyFanControl.Core.Hardware;
using TinyFanControl.Hardware.Ec.Firmware;
using TinyFanControl.Hardware.Ec.Profiles;
using TinyFanControl.Hardware.Ec.Transport;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Ec.Discovery;

/// <summary>
/// Finds a fan nobody controls yet (<c>.issue/hw/ec-discovery.md</c>). Looking only reads the firmware's ACPI tables: it
/// opens no embedded controller. Where a built-in profile's control is validated for this machine, it offers that control;
/// where the user made this device's own profile, it offers that one, to test again. Elsewhere it offers the controls the
/// firmware's own code points to: testing one first reads what the firmware declares while the CPU works, to find the
/// fan's speed and temperatures, then checks the control's levels on the fan. Accepting a control that passed is the
/// user's opt-in; one discovery found is saved as this device's own profile, which the backend uses as soon as it opens
/// again.
/// </summary>
/// <remarks>Not thread-safe, as <see cref="IFanDiscovery"/> says.</remarks>
public sealed class EcDiscovery : IFanDiscovery
{
    /// <summary>The most firmware findings a report lists, and the most controls from the firmware it offers.</summary>
    private const int MaxFindings = 3;

    /// <summary>The share of a found control's test that the reads under load take; the test of its levels takes the rest.</summary>
    private const float ReadsShare = 0.8f;

    private const string HandBackCaution = "If the firmware doesn't take over, restart your computer: the service hands the fan back when it starts.";

    private readonly IEcStore store;
    private readonly MachineIdentity machine;
    private readonly Func<EcFirmware?> firmware;
    private readonly Func<byte, IEmbeddedController?> open;
    private readonly TimeProvider time;
    private readonly DiscoveryTimings timings;
    private readonly IReadOnlyList<IBuiltInProfile> profiles;
    private readonly ICpuLoad load;
    private readonly EvidenceTimings evidenceTimings;

    private List<Proposal> proposals = [];
    // A client may still be showing the previous search while another client starts a new one.
    private int nextCandidateIndex;

    /// <param name="store">Persists the user's choice, device profile, and test crash-recovery mark.</param>
    public EcDiscovery(IEcStore store)
        : this(
            store,
            MachineIdentity.Current(),
            EcFirmware.OfThisMachine,
            PawnIoEmbeddedController.TryOpen,
            TimeProvider.System,
            DiscoveryTimings.Default,
            BuiltInProfiles.All,
            new BusyThreadsLoad(),
            EvidenceTimings.Default)
    {
    }

    /// <param name="store">Persists the user's choice, device profile, and test crash-recovery mark.</param>
    /// <param name="machine">The machine; tests pass one.</param>
    /// <param name="firmware">Reads what the firmware declares, or gives <see langword="null"/>; tests pass one.</param>
    /// <param name="open">Opens the embedded controller, reading the register it is given to tell; tests pass a fake.</param>
    /// <param name="time">The clock; tests pass one they move.</param>
    /// <param name="timings">How long a test of a control's levels waits.</param>
    /// <param name="profiles">The built-in profiles; tests pass validated ones.</param>
    /// <param name="load">Makes the CPU work while the controller is read; tests pass a fake.</param>
    /// <param name="evidenceTimings">How long the reads under load take.</param>
    internal EcDiscovery(
        IEcStore store,
        MachineIdentity machine,
        Func<EcFirmware?> firmware,
        Func<byte, IEmbeddedController?> open,
        TimeProvider time,
        DiscoveryTimings timings,
        IReadOnlyList<IBuiltInProfile> profiles,
        ICpuLoad load,
        EvidenceTimings evidenceTimings)
    {
        ArgumentNullException.ThrowIfNull(store);
        this.store = store;
        this.machine = machine;
        this.firmware = firmware;
        this.open = open;
        this.time = time;
        this.timings = timings;
        this.profiles = profiles;
        this.load = load;
        this.evidenceTimings = evidenceTimings;
    }

    public Task<DiscoveryReport> DiscoverAsync(IProgress<DiscoveryProgress>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        proposals = [];
        var notes = new List<string>();

        progress?.Report(new DiscoveryProgress("Firmware", 0f, "Reading what the firmware declares"));
        var firmware = this.firmware();
        var (authority, reason) = Authorize(firmware);
        notes.Add(reason);

        if (store.HasTestMark)
        {
            notes.Add("A test couldn't confirm that the firmware took the fan back. Restart the computer, so the service recovers it, before testing again.");
        }
        else if (authority is { ControlValidated: true })
        {
            proposals.Add(Known(authority, reason));
        }
        else
        {
            if (authority is not null)
                notes.Add("Only the fan's speed is validated here. TinyFanControl can look for its control in the firmware.");

            notes.AddRange(FirmwareEvidence(firmware));
            proposals.AddRange(FoundInFirmware(firmware));
            if (proposals.Count == 0)
                notes.Add("TinyFanControl found no fan control in the firmware that it could test. Save diagnostics to share this evidence.");
        }

        var report = new DiscoveryReport(proposals.Select(proposal => proposal.Candidate).ToArray(), notes.ToArray());
        progress?.Report(new DiscoveryProgress("Done", 1f, report.Candidates.Count == 0 ? "Nothing to test" : "Found a fan control to test"));
        return Task.FromResult(report);
    }

    public async Task<DiscoveryTestOutcome> TestAsync(
        int candidate,
        Func<CancellationToken, ValueTask<float?>> referenceTemperature,
        IProgress<DiscoveryProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(referenceTemperature);
        var proposal = Find(candidate);
        cancellationToken.ThrowIfCancellationRequested();
        if (store.HasTestMark)
            throw new InvalidOperationException("A previous test couldn't confirm firmware control. Restart the computer before testing again.");

        if (proposal.Found is { } found)
            return await TestFoundAsync(proposal, found, referenceTemperature, progress, cancellationToken).ConfigureAwait(false);

        var authority = Recheck(proposal);
        var profile = authority.Profile;
        string? confirms = null;
        if (authority.Source is EcSource.Device && firmware() is { } current)
        {
            // A profile saved before tests kept every level may lack some: a new test tries every level again.
            var control = profile.Fan.Control!;
            (var levels, confirms) = AllLevels(current, profile.Fan, current.HandsBackThrough(control.Register, control.AutoValue)?.Control ?? control);
            profile = profile.WithControl(levels);
        }

        using var controller = open(profile.Fan.RpmRegister) ?? throw new InvalidOperationException("Windows can't reach the embedded controller.");
        var (outcome, tested) = await GuardedTest.RunAsync(
            candidate, controller, profile, referenceTemperature, store, time, timings, progress, cancellationToken).ConfigureAwait(false);

        Action? use = (tested, authority.Source) switch
        {
            (null, _) => null,
            (_, EcSource.Device { Profile: var device }) => SaveDevice(device with
            {
                Profile = tested,
                BiosVersion = machine.BiosVersion,
                Confirms = confirms ?? device.Confirms,
                Test = outcome.Summary,
                Made = time.GetUtcNow(),
            }),
            (_, EcSource.BuiltIn source) => () =>
            {
                Recheck(proposal);
                store.PersistSelection(EcSelection.For(source, machine, control: true));
            },
        };
        Replace(proposal, proposal with { Use = use });
        return outcome;
    }

    public string Accept(int candidate)
    {
        var proposal = Find(candidate);
        if (store.HasTestMark)
            throw new InvalidOperationException("A test couldn't confirm that the firmware took the fan back. Restart the computer, so the service recovers it, before using this control.");

        var use = proposal.Use ?? throw new InvalidOperationException("This control hasn't passed a test yet.");
        use();
        return EcBackend.BackendId;
    }

    /// <summary>
    /// Tests a control discovery found: reads the firmware's declared fields while the CPU idles and works, so that the fan
    /// turns, checks that the reads found the fan's speed and that the control held its automatic value meanwhile, then
    /// tests its levels. A control that passes becomes this device's profile, saved once the user accepts it.
    /// </summary>
    private async Task<DiscoveryTestOutcome> TestFoundAsync(
        Proposal proposal,
        ControlCandidate found,
        Func<CancellationToken, ValueTask<float?>> referenceTemperature,
        IProgress<DiscoveryProgress>? progress,
        CancellationToken cancellationToken)
    {
        var candidate = proposal.Candidate.Index;
        var current = firmware() ?? throw new InvalidOperationException("Windows no longer gives this machine's ACPI tables.");
        using var controller = open(found.Control!.Register) ?? throw new InvalidOperationException("Windows can't reach the embedded controller.");

        var recording = await EcEvidenceRecorder.RecordAsync(
            controller,
            current.ReadPlan,
            referenceTemperature,
            load,
            time,
            evidenceTimings,
            Scaled(progress, 0f, ReadsShare),
            cancellationToken).ConfigureAwait(false);

        // Some firmwares leave the family empty, and a profile without a name can't be saved.
        string[] names = [machine.SystemFamily, machine.Product, machine.Manufacturer, "Laptop"];
        var findings = EcEvidenceAnalysis.Analyze(recording, names.First(name => name.Length > 0), [found]);
        if (recording.StoppedBecause is not null || findings.Proposal is not { Fan.Control: { } control } inferred)
        {
            var why = recording.StoppedBecause ?? EcEvidenceAnalysis.Conclusion(recording, findings);
            Replace(proposal, proposal with { Use = null });
            return new DiscoveryTestOutcome(candidate, false, $"Nothing was written: the reads didn't find the fan this control drives. {why}", [], HandedBack: true);
        }

        var (levels, confirms) = AllLevels(current, inferred.Fan, control);
        var (outcome, tested) = await GuardedTest.RunAsync(
            candidate, controller, inferred.WithControl(levels), referenceTemperature, store, time, timings, Scaled(progress, ReadsShare, 1f), cancellationToken).ConfigureAwait(false);

        var use = tested is null
            ? null
            : SaveDevice(new EcDeviceProfile(
                tested,
                machine.Manufacturer,
                machine.SystemFamily,
                machine.Product,
                machine.BiosVersion,
                current.Layout,
                confirms,
                [.. EcEvidenceAnalysis.Evidence(recording, findings)],
                outcome.Summary,
                time.GetUtcNow()));
        Replace(proposal, proposal with { Use = use });
        return outcome;
    }

    /// <summary>
    /// The levels to test <paramref name="control"/> with: where a built-in profile reads the same speed through the same
    /// control, its levels and their names, and it is recorded as confirmed; otherwise the control's own, also when the
    /// built-in one writes a value this firmware's code doesn't use, such as full speed on an older ThinkPad.
    /// </summary>
    private (EcFanControl Control, string? Confirms) AllLevels(EcFirmware current, EcFanProfile fan, EcFanControl control) =>
        BuiltInProfiles.Match(profiles, machine, current.Fields) is ({ } builtIn, { Fan: { Control: { } known } shipped }, _) &&
        known.Register == control.Register && known.AutoValue == control.AutoValue &&
        known.AllowedValues.IsSubsetOf(control.AllowedValues) &&
        shipped.RpmRegister == fan.RpmRegister && shipped.RpmWidth == fan.RpmWidth && shipped.RpmBigEndian == fan.RpmBigEndian
            ? (known, $"{builtIn.Id} v{builtIn.Version}")
            : (control, null);

    /// <summary>Saves this device's profile once the user accepts it, while the policy would still let the service use it.</summary>
    private Action SaveDevice(EcDeviceProfile made) => () =>
    {
        if (EcPolicy.Unfit(made, machine, firmware()) is { } unfit)
            throw new InvalidOperationException(unfit);

        store.PersistDeviceProfile(made);
    };

    /// <summary>The control the policy lets the service test: a built-in one validated here, or this device's own profile.</summary>
    private Proposal Known(EcAuthority authority, string reason)
    {
        var profile = authority.Profile;
        var summary = $"{profile.Name} fan control, {profile.Fan.Control!.Levels.Count} levels";
        var steps = TestSteps(findsTheFanFirst: false);
        var candidate = authority.Source is EcSource.Device { Profile: var device }
            ? new DiscoveryCandidate(
                nextCandidateIndex++,
                summary,
                "Your fan profile",
                "The profile you made on this laptop. Test it again to measure its levels anew.",
                [reason, .. device.Evidence],
                steps,
                $"This control passed a test on this laptop before. {HandBackCaution}",
                "The fan responded to this control in the test. Using it updates this device's fan profile with the speeds it measured.")
            : new DiscoveryCandidate(
                nextCandidateIndex++,
                summary,
                "Validated for this model",
                "Test whether this setting changes the fan speed before using it.",
                [reason],
                steps,
                $"This control is validated for this model and firmware. {HandBackCaution}",
                "The fan responded to this control in the test.");
        return new Proposal(candidate, authority.Source);
    }

    /// <summary>
    /// The controls the firmware's own code points to, each with a value that hands the fan back, while the firmware
    /// declares a 16-bit field that could hold the fan's speed. Reads nothing from the controller.
    /// </summary>
    private Proposal[] FoundInFirmware(EcFirmware? current)
    {
        if (current is null || !current.ReadPlan.Fields.Any(field => field.Width == 16))
            return [];

        return current.Controls
            .Where(found => found.CanBeTested)
            .Take(MaxFindings)
            .Select(found => new Proposal(
                new DiscoveryCandidate(
                    nextCandidateIndex++,
                    $"Fan control the firmware points to: {found.Pattern} {found.Field.Name} (0x{found.Field.Offset:X2}), {found.Control!.Levels.Count} levels",
                    "Found in the firmware",
                    "No profile is validated for this model. The test finds the fan first, then checks this setting changes its speed.",
                    [
                        $"Firmware evidence: {found.Evidence}",
                        "No profile is validated for this model and firmware, so this control is unproven.",
                    ],
                    TestSteps(findsTheFanFirst: true),
                    "No profile is validated for this model and firmware: this control comes from the firmware's own code, and writing to the " +
                        "embedded controller can misbehave in ways nobody checked on this laptop. TinyFanControl writes only values the firmware itself " +
                        $"uses for it. {HandBackCaution}",
                    "The fan responded to this control in the test. Using it saves it as this device's fan profile."),
                Source: null,
                Found: found))
            .ToArray();
    }

    /// <summary>What a test does, in order, for people to agree to before it runs.</summary>
    private string[] TestSteps(bool findsTheFanFirst)
    {
        var limit = GuardedTest.Describe(timings.TestLimit);
        const string Pause = "Your curves pause, and every fan goes back to its firmware.";
        const string Levels = "requests full speed, then tries each level until the fan's speed settles. The fan may get loud, or stop for a while at its lowest level.";
        var end = $"if the CPU reaches {GuardedTest.MaxCpuTemperatureC:0} °C, or when you cancel, TinyFanControl asks the firmware to take over and checks that it did.";
        return findsTheFanFirst
            ?
            [
                Pause,
                "TinyFanControl makes the CPU work and reads the fan's sensors until the fan speeds up, for a few minutes at most. Nothing is written yet.",
                $"If it finds the fan, it {Levels}",
                $"After at most {limit} more, {end}",
            ]
            :
            [
                Pause,
                $"TinyFanControl {Levels}",
                $"After at most {limit}, {end}",
            ];
    }

    private (EcAuthority? Authority, string Reason) Authorize(EcFirmware? current) =>
        EcPolicy.Authorize(machine, current, profiles, store.RehydrateSelection().Selection, store.RehydrateDeviceProfile().Device);

    /// <summary>The proposal's authority, checked again against the policy: what is tested or saved is only ever that.</summary>
    private EcAuthority Recheck(Proposal proposal)
    {
        var (authority, reason) = Authorize(firmware());
        var same = (authority?.Source, proposal.Source) switch
        {
            (EcSource.BuiltIn now, EcSource.BuiltIn then) => now == then,
            (EcSource.Device now, EcSource.Device then) => now.Profile.Made == then.Profile.Made,
            _ => false,
        };
        return same && authority is { ControlValidated: true }
            ? authority
            : throw new InvalidOperationException($"This control is no longer validated for this machine. {reason}");
    }

    private void Replace(Proposal proposal, Proposal replacement)
    {
        var index = proposals.IndexOf(proposal);
        if (index >= 0)
            proposals[index] = replacement;
    }

    private Proposal Find(int candidate) =>
        proposals.FirstOrDefault(proposal => proposal.Candidate.Index == candidate)
            ?? throw new ArgumentOutOfRangeException(nameof(candidate), candidate, "The last search found no such candidate.");

    /// <summary>Reports a part of a test as a share of the whole.</summary>
    private static Progress? Scaled(IProgress<DiscoveryProgress>? progress, float from, float to) =>
        progress is null ? null : new Progress(progress, from, to);

    /// <summary>What the firmware's ACPI tables say about a fan, read without the embedded controller.</summary>
    private static IEnumerable<string> FirmwareEvidence(EcFirmware? current)
    {
        if (current is null)
            return [];

        var fields = current.Fields;
        if (fields.Fields.Count == 0)
            return ["The firmware declares no registers of an embedded controller."];

        var speeds = fields.Fields.Where(field => field is { Width: 16, Bit: 0 }).Select(field => $"{field.Name} (0x{field.Offset:X2})").ToArray();
        return
        [
            $"The firmware declares {fields.Fields.Count} embedded controller fields" +
                (speeds.Length == 0 ? "." : $"; 16-bit fields that could hold a speed: {string.Join(", ", speeds.Take(8))}."),
            .. current.Controls.Count == 0
                ? ["The firmware's code writes nothing to the embedded controller that looks like a fan control."]
                : current.Controls.Take(MaxFindings).Select(control => $"Firmware evidence: a possible {control.Pattern} at {control.Field.Name} (0x{control.Field.Offset:X2}); {control.Evidence}"),
        ];
    }

    /// <param name="Candidate">What callers see.</param>
    /// <param name="Source">Where the profile whose control it is comes from, when the policy lets the service test it.</param>
    /// <param name="Found">The control the firmware points to, when no profile lets the service test one.</param>
    /// <param name="Use">What accepting it does, once its test passed; <see langword="null"/> until then.</param>
    private sealed record Proposal(DiscoveryCandidate Candidate, EcSource? Source, ControlCandidate? Found = null, Action? Use = null);

    /// <summary>Reports a part of a test, from <paramref name="from"/> to <paramref name="to"/> of the whole.</summary>
    private sealed class Progress(IProgress<DiscoveryProgress> whole, float from, float to) : IProgress<DiscoveryProgress>
    {
        public void Report(DiscoveryProgress value) =>
            whole.Report(value with { Fraction = from + (to - from) * Math.Clamp(value.Fraction, 0f, 1f) });
    }
}
