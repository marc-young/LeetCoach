using LeetCoach.Core.Attempts;
using LeetCoach.Core.Common;
using LeetCoach.Core.Problems;
using LeetCoach.Core.Workspace;

namespace LeetCoach.Web.Components.Workspace;

/// <summary>
/// The Workspace's Attempts at one Problem and the Target Pattern, kept current with each change WorkspaceService
/// records. A refused change returns its message, so the page decides what the user sees.
/// </summary>
public sealed class AttemptSession(WorkspaceService workspace, Action<string> onStartRefused, Action onStarted, CancellationToken lifetime)
{
    private Task<Attempt?>? _starting;

    /// <summary>The Attempt being worked on, or the one that just ended in this session; null before the first action.</summary>
    public Attempt? Attempt { get; set; }

    /// <summary>The Problem's latest Attempt when this session began without an open one.</summary>
    public Attempt? Previous { get; private set; }

    /// <summary>The Pattern a new Attempt will practise: the plan's choice (?pattern=), else the Problem's first Pattern.</summary>
    public int? TargetPatternId { get; set; }

    public bool IsReadOnly => Attempt is { IsOpen: false };

    /// <summary>Forgets the last Problem's Attempts while the next one loads.</summary>
    public void Clear()
    {
        Attempt = null;
        Previous = null;
    }

    /// <summary>Takes a Pattern id from the URL, if it is one of the Problem's; otherwise the Problem's default.</summary>
    public void ChooseTarget(Problem problem, int? requested) =>
        TargetPatternId = requested is { } id && problem.Patterns.Any(p => p.PatternId == id) ? id : problem.DefaultTargetPatternId;

    /// <summary>Picks up an Attempt still open or awaiting its Outcome; any other latest Attempt becomes the previous one.</summary>
    public async Task LoadLatestAsync(Problem problem)
    {
        var latest = await workspace.GetLatestAttemptAsync(problem.Id, lifetime);
        if (latest is { IsOpen: true } or { IsAwaitingOutcome: true })
        {
            Attempt = latest;
            TargetPatternId = latest.TargetPatternId;
        }
        else
        {
            Previous = latest;
        }
    }

    /// <summary>The code the editor opens with: the open Attempt's, the submitted code of one awaiting its Outcome, else the starter code.</summary>
    public string CodeToShow(Problem problem) => Attempt switch
    {
        { IsOpen: true } open => open.CurrentCode,
        { } awaiting => awaiting.FinalCode ?? awaiting.CurrentCode,
        null => StarterCode.For(problem),
    };

    /// <summary>Starts the Attempt on the first action. Concurrent callers share one start.</summary>
    public async Task<Attempt?> EnsureAttemptAsync(Problem? problem, string code)
    {
        if (Attempt is { IsOpen: true } open)
        {
            return open;
        }

        if (problem is null || IsReadOnly)
        {
            return null;
        }

        _starting ??= StartAttemptAsync(problem, code);
        try
        {
            return await _starting;
        }
        finally
        {
            _starting = null;
        }
    }

    private async Task<Attempt?> StartAttemptAsync(Problem problem, string code)
    {
        var started = await workspace.StartAttemptAsync(problem, TargetPatternId, code, lifetime);
        if (!started.Succeeded)
        {
            onStartRefused(started.Error!);
            return null;
        }

        Attempt = started.Value;
        TargetPatternId = Attempt.TargetPatternId;
        onStarted();
        return Attempt;
    }

    /// <summary>Changes the Pattern an Attempt practises: only the choice before it starts, else the open Attempt's.</summary>
    public async Task<string?> ChangeTargetAsync(Problem problem, int patternId)
    {
        if (Attempt is not { IsOpen: true } attempt)
        {
            TargetPatternId = patternId;
            return null;
        }

        var error = await RecordAsync(workspace.ChangeTargetPatternAsync(problem, attempt.Id, patternId, lifetime));
        if (error is null)
        {
            TargetPatternId = patternId;
        }

        return error;
    }

    public Task<string?> SaveCodeAsync(Attempt attempt, string code) =>
        RecordAsync(workspace.SaveCodeAsync(attempt.Id, code, lifetime));

    /// <summary>Saves the code as the page closes: the page's own cancellation can't stop it, and nobody is left to see a refusal.</summary>
    public Task SaveOnLeavingAsync(Attempt attempt, string code) =>
        workspace.SaveCodeAsync(attempt.Id, code, CancellationToken.None);

    /// <summary>Reveals the next Hint, starting the Attempt first if it hasn't started.</summary>
    public async Task<string?> RevealHintAsync(Problem problem, string code) =>
        await EnsureAttemptAsync(problem, code) is { } attempt
            ? await RecordAsync(workspace.RevealHintAsync(problem, attempt.Id, lifetime))
            : null;

    public Task<string?> PauseAsync(Attempt attempt) => RecordAsync(workspace.PauseAsync(attempt.Id, lifetime));

    public Task<string?> GiveUpAsync(Attempt attempt) => RecordAsync(workspace.GiveUpAsync(attempt.Id, lifetime));

    public Task<string?> RevealSolutionAsync(Attempt attempt) => RecordAsync(workspace.RevealSolutionAsync(attempt.Id, lifetime));

    /// <summary>Records the chosen Outcome while the Attempt awaits one; otherwise only the notes.</summary>
    public Task<string?> RecordOutcomeAsync(Attempt attempt, OutcomeDialog.Choice choice) =>
        RecordAsync(choice.Outcome is { } outcome && attempt.IsAwaitingOutcome
            ? workspace.ChooseOutcomeAsync(attempt.Id, outcome, choice.Notes, lifetime)
            : workspace.SaveNotesAsync(attempt.Id, choice.Notes, lifetime));

    /// <summary>The next Attempt starts fresh; the one just finished becomes the previous one.</summary>
    public void PractiseAgain()
    {
        Previous = Attempt;
        Attempt = null;
    }

    /// <summary>Re-reads the Problem's latest Attempt, keeping the current one if there's none.</summary>
    public async Task<Attempt?> ReloadLatestAsync(Problem problem)
    {
        Attempt = await workspace.GetLatestAttemptAsync(problem.Id, lifetime) ?? Attempt;
        return Attempt;
    }

    /// <summary>Another tab (or the abandonment sweep) changed this Attempt: take its real state.</summary>
    public async Task ReloadAfterConflictAsync(Problem problem)
    {
        var latest = await workspace.GetLatestAttemptAsync(problem.Id, lifetime);
        Attempt = latest is { IsOpen: true } or { IsAwaitingOutcome: true } || latest?.Id == Attempt?.Id ? latest : Attempt;
    }

    /// <summary>Takes the shown Attempt's real state after a pause changed; null when it is no longer the shown Attempt.</summary>
    public async Task<Attempt?> RefreshAsync(Problem problem, Attempt shown)
    {
        var latest = await workspace.GetLatestAttemptAsync(problem.Id, lifetime);
        if (latest is null || latest.Id != shown.Id || Attempt?.Id != shown.Id)
        {
            return null;
        }

        Attempt = latest;
        return latest;
    }

    private async Task<string?> RecordAsync(Task<OperationResult<Attempt>> change)
    {
        var result = await change;
        if (result.Succeeded)
        {
            Attempt = result.Value;
        }

        return result.Error;
    }
}
