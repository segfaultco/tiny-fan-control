using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using TinyFanControl.Ipc;
using TinyFanControl.WinUI3.Models;

namespace TinyFanControl.WinUI3.ViewModels;

/// <summary>What the "Find fan controls" step shows.</summary>
public enum DiscoveryView
{
    /// <summary>Nothing looked for yet: what looking does, and a way to start.</summary>
    Idle,

    /// <summary>Looking, with how far it is.</summary>
    Discovering,

    /// <summary>What the search found, or a note that it found nothing.</summary>
    Ready,

    /// <summary>A candidate's control is being tested.</summary>
    Testing,

    /// <summary>How the last test went.</summary>
    Tested,

    /// <summary>The search failed.</summary>
    Failed,
}

/// <summary>A fan control the search found, to test and then use. Its words come from the service.</summary>
public sealed partial class DiscoveryCandidateItem(
    DiscoveryCandidateDto dto,
    bool isFirst,
    Action<DiscoveryCandidateItem>? onAction = null) : ObservableObject
{
    public bool IsFirst => isFirst;
    public int Index => dto.Index;
    public string Summary => dto.Summary;
    public IReadOnlyList<string> Evidence => dto.Evidence;
    public bool TestPassed => dto.TestPassed;

    /// <summary>What its test does, in order, for the user to agree to.</summary>
    public IReadOnlyList<string> TestSteps => dto.TestSteps;

    /// <summary>What the test risks, and what to do if the firmware doesn't take the fan back.</summary>
    public string Caution => dto.Caution;

    /// <summary>Whether <paramref name="other"/> says the same; its lists are compared line by line.</summary>
    public bool Matches(DiscoveryCandidateDto other) =>
        dto with { Evidence = other.Evidence, TestSteps = other.TestSteps } == other &&
        Evidence.SequenceEqual(other.Evidence) && TestSteps.SequenceEqual(other.TestSteps);

    /// <summary>What can be done with it, in two or three words.</summary>
    public string KindText => TestPassed ? "Test passed" : dto.Kind;

    /// <summary>What testing it means, or once its test passed, what using it does.</summary>
    public string Explanation => TestPassed ? dto.OnAccept : dto.Explanation;

    public bool HasExplanation => !string.IsNullOrWhiteSpace(Explanation);

    public bool HasEvidence => Evidence.Count > 0;

    /// <summary>A control that hasn't passed a test yet; a passed one is used, not tested again.</summary>
    public bool CanTest => !TestPassed;

    public string ActionText => CanTest ? "Test…" : "Use this control";

    public string ActionLabel => $"{(CanTest ? "Test" : ActionText)} {Summary}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EvidenceHeader), nameof(EvidenceLabel))]
    public partial bool ShowsEvidence { get; set; }

    public string EvidenceHeader => ShowsEvidence ? "Hide evidence" : $"Show evidence ({Evidence.Count})";
    public string EvidenceLabel => $"{EvidenceHeader} for {Summary}";

    public void ToggleEvidence() => ShowsEvidence = !ShowsEvidence;

    public void RequestAction() => onAction?.Invoke(this);

    /// <summary>Lists use this as the item's accessible name.</summary>
    public override string ToString() => $"{Summary}, {KindText}";
}

/// <summary>A level the test wrote, and the speed it gave.</summary>
/// <param name="Fraction">The share of the track filled relative to the fastest measured speed.</param>
public sealed record DiscoveryLevelItem(string Label, string SpeedText, double Fraction)
{
    public double Remainder => 1 - Fraction;

    public static DiscoveryLevelItem FromDto(DiscoveryLevelSpeedDto dto, float fastestRpm) => new(
        int.TryParse(dto.Label, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? $"Level {dto.Label}" : dto.Label,
        dto.Rpm is null ? "Not read" : Format.Rpm(dto.Rpm),
        dto.Rpm is > 0 and { } speed && fastestRpm > 0 ? speed / fastestRpm : 0);

    public override string ToString() => $"{Label}: {SpeedText}";
}

/// <summary>
/// The "Find fan controls" step: looks for the machine's fan controls in the service, tests one with the user's
/// consent, and uses it. Shown only while the service reports no fan it can control and can look for one.
/// </summary>
/// <remarks>
/// Everything it shows comes from the service's snapshots. It asks for none of its own: the window polls while it shows,
/// and only the window shows this step. A search or test goes on while the window is closed, and the step catches up
/// when it opens again.
/// </remarks>
public sealed partial class FanDiscoveryViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private bool _left;

    /// <summary>The test whose outcome was put aside to see the candidates again, by <see cref="TestKey"/>.</summary>
    private string? _dismissedTest;

    public FanDiscoveryViewModel(MainViewModel owner)
    {
        _owner = owner;
        RefreshLive();
    }

    /// <summary>Raised before a candidate is offered to the service, to accept.</summary>
    public event Action? Accepting;

    /// <summary>Raised once a candidate was accepted, after the service took it.</summary>
    public event Action? Accepted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(IsReady), nameof(IsTesting), nameof(IsTested), nameof(IsFailed), nameof(IsRunning))]
    [NotifyPropertyChangedFor(nameof(RunningTitle), nameof(RunningNote))]
    public partial DiscoveryView View { get; private set; }

    public bool IsIdle => View == DiscoveryView.Idle;

    public bool IsReady => View == DiscoveryView.Ready;

    public bool IsTesting => View == DiscoveryView.Testing;

    public bool IsTested => View == DiscoveryView.Tested;

    public bool IsFailed => View == DiscoveryView.Failed;

    /// <summary>True while the service looks or tests: the fan may be loud, and leaving the setup should cancel it.</summary>
    public bool IsRunning => View is DiscoveryView.Discovering or DiscoveryView.Testing;

    public string RunningTitle => IsTesting ? "Testing the control" : "Searching the firmware";

    public string RunningNote => IsReading
        ? "TinyFanControl monitors the fan under CPU load for up to a few minutes. No settings have changed yet. You can cancel at any time."
        : IsTesting
            ? "When the test ends or you cancel, TinyFanControl asks the firmware to take over."
            : "This search makes no changes. You can cancel at any time.";

    /// <summary>True while a test only reads, before it writes anything: a control found in the firmware reads the fan under load first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RunningNote))]
    public partial bool IsReading { get; private set; }

    /// <summary>True while it runs but hasn't said how far it is yet.</summary>
    [ObservableProperty]
    public partial bool IsStarting { get; private set; }

    /// <summary>True while the service hasn't answered a command yet: the buttons wait for it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAct))]
    public partial bool IsBusy { get; private set; }

    public bool CanAct => !IsBusy && _owner.IsConnected;

    /// <summary>From 0 to 100.</summary>
    [ObservableProperty]
    public partial double ProgressValue { get; private set; }

    /// <summary>What the service is doing, in one line.</summary>
    [ObservableProperty]
    public partial string ProgressText { get; private set; } = "";

    /// <summary>How far it is, e.g. "46%".</summary>
    [ObservableProperty]
    public partial string ProgressPercent { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCandidates), nameof(HasNoCandidates), nameof(FoundText))]
    public partial IReadOnlyList<DiscoveryCandidateItem> Candidates { get; private set; } = [];

    public bool HasCandidates => Candidates.Count > 0;

    public bool HasNoCandidates => Candidates.Count == 0;

    public string FoundText => Candidates.Count switch
    {
        0 => "",
        1 => "One fan control found",
        var count => $"{count} fan controls found. Closest match first.",
    };

    /// <summary>What the search saw that no candidate shows, such as why it found none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotes))]
    public partial IReadOnlyList<string> Notes { get; private set; } = [];

    public bool HasNotes => Notes.Count > 0;

    /// <summary>Why the search failed or, after one, why a test didn't run to its end.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string Error { get; private set; } = "";

    public bool HasError => Error.Length > 0;

    /// <summary>Why the service turned down the last command.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCommandError))]
    public partial string CommandError { get; private set; } = "";

    public bool HasCommandError => CommandError.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TestFailed), nameof(TestTitle))]
    public partial bool TestPassed { get; private set; }

    public bool TestFailed => !TestPassed;

    public string TestTitle => !IsHandedBack ? "Firmware control unconfirmed"
        : TestPassed ? "The fan responded to the control" : "The control didn't pass the test";

    /// <summary>The ways on after a failed test, from what else the search found.</summary>
    [ObservableProperty]
    public partial string TestNextSteps { get; private set; } = "";

    /// <summary>What happened in the test, from the service.</summary>
    [ObservableProperty]
    public partial string TestSummary { get; private set; } = "";

    /// <summary>The candidate tested, as the list names it.</summary>
    [ObservableProperty]
    public partial string TestedSummary { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLevels))]
    public partial IReadOnlyList<DiscoveryLevelItem> Levels { get; private set; } = [];

    public bool HasLevels => Levels.Count > 0;

    /// <summary>False when the fan wasn't seen back under its firmware's control after the test.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotHandedBack), nameof(TestTitle))]
    public partial bool IsHandedBack { get; private set; } = true;

    public bool IsNotHandedBack => !IsHandedBack;

    /// <summary>What was accepted since the search, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAccepted))]
    public partial string AcceptedText { get; private set; } = "";

    public bool IsAccepted => AcceptedText.Length > 0;

    /// <summary>The candidate whose test passed, which the "Use this control" action uses.</summary>
    public DiscoveryCandidateItem? PassedCandidate { get; private set; }

    /// <summary>Raised when the user clicks a candidate's Test / Use button.</summary>
    public event Action<DiscoveryCandidateItem>? CandidateActionRequested;

    private void OnCandidateActionRequested(DiscoveryCandidateItem candidate) =>
        CandidateActionRequested?.Invoke(candidate);

    private bool? _lastCanAct;

    /// <summary>Picks up the service's latest state. Called after every sync of the owner.</summary>
    public void RefreshLive()
    {
        var canAct = CanAct;
        if (_lastCanAct != canAct)
        {
            _lastCanAct = canAct;
            OnPropertyChanged(nameof(CanAct));
        }

        var status = _owner.Service.State.Discovery;
        if (status is null)
        {
            Show(DiscoveryView.Idle);
            return;
        }

        // Keep focus and open evidence across identical snapshots.
        if (Candidates.Count != status.Candidates.Count || Candidates.Where((item, i) => !item.Matches(status.Candidates[i])).Any())
            Candidates = status.Candidates.Select((candidate, i) => new DiscoveryCandidateItem(candidate, i == 0, OnCandidateActionRequested)).ToArray();
        var candidates = Candidates;

        if (!status.Notes.SequenceEqual(Notes)) Notes = status.Notes;
        Error = status.Error ?? "";

        if (status.Progress is { } progress)
        {
            ProgressValue = Math.Clamp(progress.Fraction, 0f, 1f) * 100;
            ProgressText = progress.Text;
            ProgressPercent = Format.Percent(ProgressValue);
            IsStarting = false;
            IsReading = status.State == DiscoveryStateDto.Testing && !progress.Writing;
        }
        else
        {
            IsReading = false;
            ProgressValue = 0;
            ProgressText = status.State == DiscoveryStateDto.Testing ? "Handing the fans back to their firmware" : "Starting";
            ProgressPercent = "";
            IsStarting = status.State is DiscoveryStateDto.Discovering or DiscoveryStateDto.Testing;
        }

        if (status.LastTest is { } test)
        {
            TestPassed = test.Passed;
            TestSummary = test.Summary;
            TestedSummary = candidates.FirstOrDefault(item => item.Index == test.Candidate)?.Summary ?? "";
            var fastest = test.Levels.Max(level => level.Rpm) ?? 0;
            var levels = test.Levels.Select(level => DiscoveryLevelItem.FromDto(level, fastest)).ToArray();
            if (!levels.SequenceEqual(Levels)) Levels = levels;
            IsHandedBack = test.HandedBack;
            PassedCandidate = test.Passed ? candidates.FirstOrDefault(item => item.Index == test.Candidate) : null;
            TestNextSteps = test.HandedBack ? NextSteps(candidates, test.Candidate) : "Nothing was saved. Skip this step until the firmware has control again.";
        }

        AcceptedText = status.AcceptedCandidate is { } accepted && candidates.FirstOrDefault(item => item.Index == accepted) is { } used
            ? $"{used.Summary}. Its fan is in the next step."
            : "";

        Show(status.State switch
        {
            DiscoveryStateDto.Discovering => DiscoveryView.Discovering,
            DiscoveryStateDto.Testing => DiscoveryView.Testing,
            DiscoveryStateDto.Failed => DiscoveryView.Failed,
            DiscoveryStateDto.Ready when status.LastTest is { } last && TestKey(last) != _dismissedTest => DiscoveryView.Tested,
            DiscoveryStateDto.Ready => DiscoveryView.Ready,
            _ => DiscoveryView.Idle,
        });
    }

    public Task StartAsync() => RunAsync(() => _owner.Service.StartDiscoveryAsync());

    public Task CancelAsync() => RunAsync(() => _owner.Service.CancelDiscoveryAsync());

    /// <summary>Tests <paramref name="candidate"/>'s control. Only after the user agreed to what the test does.</summary>
    public Task TestAsync(DiscoveryCandidateItem candidate) =>
        RunAsync(() => _owner.Service.TestDiscoveryCandidateAsync(candidate.Index));

    public async Task AcceptAsync(DiscoveryCandidateItem candidate)
    {
        Accepting?.Invoke();
        if (await RunAsync(() => _owner.Service.AcceptDiscoveryCandidateAsync(candidate.Index))) Accepted?.Invoke();
    }

    /// <summary>Puts the last test's outcome aside, to see the candidates again.</summary>
    public void ShowCandidates()
    {
        _dismissedTest = _owner.Service.State.Discovery?.LastTest is { } test ? TestKey(test) : null;
        CommandError = "";
        RefreshLive();
    }

    /// <summary>Stops a search or test still running: the setup is closing, so nobody would see it end.</summary>
    public void Leave()
    {
        _left = true;
        if (!IsRunning) return;

        _ = CancelInBackgroundAsync();

        async Task CancelInBackgroundAsync()
        {
            try
            {
                await _owner.Service.CancelDiscoveryAsync();
            }
            catch (Exception)
            {
                // The service ends a search or a test by itself.
            }
        }
    }

    /// <summary>A new search or test brings its outcome up again.</summary>
    private void Show(DiscoveryView view)
    {
        if (view is not (DiscoveryView.Ready or DiscoveryView.Tested)) _dismissedTest = null;
        View = view;
    }

    private static string NextSteps(IReadOnlyList<DiscoveryCandidateItem> candidates, int tested)
    {
        var ways = new List<string>();
        if (candidates.Any(item => item.Index != tested && item.CanTest)) ways.Add("test another candidate");
        return ways.Count == 0
            ? "Nothing was saved. Search again or skip this step."
            : $"Nothing was saved. You can {string.Join(" or ", ways)}, or skip this step.";
    }

    /// <summary>Each snapshot carries a new copy of the same test.</summary>
    private static string TestKey(DiscoveryTestDto test) => $"{test.Candidate}|{test.Passed}|{test.Summary}";

    /// <returns>Whether the service took the command.</returns>
    private async Task<bool> RunAsync(Func<Task> command)
    {
        if (_left || !CanAct) return false;

        IsBusy = true;
        CommandError = "";
        try
        {
            await command();
            return true;
        }
        catch (Exception ex)
        {
            CommandError = ex.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
            RefreshLive();
            if (_left && IsRunning) Leave();
        }
    }
}
