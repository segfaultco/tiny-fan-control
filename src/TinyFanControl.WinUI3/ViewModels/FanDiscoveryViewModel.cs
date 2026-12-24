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
    public string KindText => TestPassed ? Strings.TestPassed : dto.Kind;

    /// <summary>What testing it means, or once its test passed, what using it does.</summary>
    public string Explanation => TestPassed ? dto.OnAccept : dto.Explanation;

    public bool HasExplanation => !string.IsNullOrWhiteSpace(Explanation);

    public bool HasEvidence => Evidence.Count > 0;

    /// <summary>A control that hasn't passed a test yet; a passed one is used, not tested again.</summary>
    public bool CanTest => !TestPassed;

    public string ActionText => CanTest ? Strings.TestAction : Strings.UseControl;

    public string ActionLabel => (CanTest ? Strings.TestNamed : Strings.UseControlNamed).With(Summary);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EvidenceHeader), nameof(EvidenceLabel))]
    public partial bool ShowsEvidence { get; set; }

    public string EvidenceHeader => ShowsEvidence ? Strings.HideEvidence : Strings.ShowEvidence.With(Evidence.Count);
    public string EvidenceLabel => Strings.EvidenceFor.With(EvidenceHeader, Summary);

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
        int.TryParse(dto.Label, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? Strings.Level.With(dto.Label) : dto.Label,
        dto.Rpm is null ? Strings.NotRead : Format.Rpm(dto.Rpm),
        dto.Rpm is > 0 and { } speed && fastestRpm > 0 ? speed / fastestRpm : 0);

    public override string ToString() => $"{Label}: {SpeedText}";
}

/// <summary>How a test went, and what the user can do next. Its summary comes from the service.</summary>
public sealed class DiscoveryTestItem
{
    private readonly DiscoveryTestDto _dto;

    /// <param name="dto">The test.</param>
    /// <param name="candidates">What the search found, the candidate tested included.</param>
    public DiscoveryTestItem(DiscoveryTestDto dto, IReadOnlyList<DiscoveryCandidateItem> candidates)
    {
        _dto = dto;

        var tested = candidates.FirstOrDefault(item => item.Index == dto.Candidate);
        CandidateSummary = tested?.Summary ?? "";
        PassedCandidate = dto.Passed ? tested : null;
        NextSteps = !dto.HandedBack ? Strings.NothingSavedFirmware
            : candidates.Any(item => item != tested && item.CanTest) ? Strings.NothingSavedTest
            : Strings.NothingSavedSearch;

        var fastest = dto.Levels.Max(level => level.Rpm) ?? 0;
        Levels = dto.Levels.Select(level => DiscoveryLevelItem.FromDto(level, fastest)).ToArray();
    }

    public bool Passed => _dto.Passed;
    public bool Failed => !Passed;

    /// <summary>False when the fan wasn't seen back under its firmware's control after the test.</summary>
    public bool IsHandedBack => _dto.HandedBack;
    public bool IsNotHandedBack => !IsHandedBack;

    public string Title => !IsHandedBack ? Strings.TestUnconfirmed
        : Passed ? Strings.TestResponded : Strings.TestNotPassed;

    /// <summary>What happened in the test.</summary>
    public string Summary => _dto.Summary;

    /// <summary>The candidate tested, as the list names it.</summary>
    public string CandidateSummary { get; }

    /// <summary>The candidate tested if it passed, which the "Use this control" action uses.</summary>
    public DiscoveryCandidateItem? PassedCandidate { get; }

    /// <summary>The ways on after a failed test, from what else the search found.</summary>
    public string NextSteps { get; }

    public IReadOnlyList<DiscoveryLevelItem> Levels { get; }

    public bool HasLevels => Levels.Count > 0;

    /// <summary>Whether <paramref name="other"/> says the same: each snapshot carries a new copy of the same test.</summary>
    public bool Matches(DiscoveryTestDto other) =>
        _dto with { Levels = other.Levels } == other && _dto.Levels.SequenceEqual(other.Levels);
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

    /// <summary>Whether <see cref="Test"/> was put aside to see the candidates again.</summary>
    private bool _testDismissed;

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

    public string RunningTitle => IsTesting ? Strings.TestingControl : Strings.SearchingFirmware;

    public string RunningNote => IsReading
        ? Strings.ReadingNote
        : IsTesting
            ? Strings.TestingNote
            : Strings.SearchingNote;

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
        var count => Strings.Found(count),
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

    /// <summary>How the last test since the search went, or null when there is none.</summary>
    [ObservableProperty]
    public partial DiscoveryTestItem? Test { get; private set; }

    /// <summary>What was accepted since the search, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAccepted))]
    public partial string AcceptedText { get; private set; } = "";

    public bool IsAccepted => AcceptedText.Length > 0;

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
            Test = null;
            View = DiscoveryView.Idle;
            return;
        }

        // Keep focus and open evidence across identical snapshots.
        var isNewList = Candidates.Count != status.Candidates.Count || Candidates.Where((item, i) => !item.Matches(status.Candidates[i])).Any();
        if (isNewList)
            Candidates = status.Candidates.Select((candidate, i) => new DiscoveryCandidateItem(candidate, i == 0, OnCandidateActionRequested)).ToArray();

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
            ProgressText = status.State == DiscoveryStateDto.Testing ? Strings.HandingBack : Strings.Starting;
            ProgressPercent = "";
            IsStarting = status.State is DiscoveryStateDto.Discovering or DiscoveryStateDto.Testing;
        }

        if (status is not { State: DiscoveryStateDto.Ready, LastTest: { } test }) Test = null;
        else if (isNewList || Test?.Matches(test) != true) Test = new DiscoveryTestItem(test, Candidates);

        AcceptedText = status.AcceptedCandidate is { } accepted && Candidates.FirstOrDefault(item => item.Index == accepted) is { } used
            ? Strings.AcceptedControl.With(used.Summary)
            : "";

        View = status.State switch
        {
            DiscoveryStateDto.Discovering => DiscoveryView.Discovering,
            DiscoveryStateDto.Testing => DiscoveryView.Testing,
            DiscoveryStateDto.Failed => DiscoveryView.Failed,
            DiscoveryStateDto.Ready when Test is not null && !_testDismissed => DiscoveryView.Tested,
            DiscoveryStateDto.Ready => DiscoveryView.Ready,
            _ => DiscoveryView.Idle,
        };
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
        _testDismissed = true;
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
    partial void OnTestChanged(DiscoveryTestItem? value) => _testDismissed = false;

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
