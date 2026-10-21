namespace LeetCoach.Core.Attempts;

public enum Outcome
{
    Failed,
    Hinted,
    Struggled,
    Clean,
}

public enum AttemptEndReason
{
    Passed,
    GaveUp,
    RevealedSolution,
    Abandoned,
}

/// <summary>Thrown when an Attempt is asked to do something its current state doesn't allow.</summary>
public sealed class AttemptStateException(string message) : InvalidOperationException(message);

/// <summary>
/// One effort at a Problem. Owns the lifecycle rules in spec §6.6: how an Attempt ends,
/// and how its Outcome is decided.
/// </summary>
public sealed class Attempt
{
    /// <summary>An open Attempt with no activity for this long is closed as Failed.</summary>
    public static readonly TimeSpan AbandonAfter = TimeSpan.FromHours(24);

    public int Id { get; set; }

    public int ProblemId { get; set; }

    public int TargetPatternId { get; set; }

    public DateTime StartedAt { get; set; }

    public DateTime LastActivityAt { get; set; }

    public DateTime? EndedAt { get; set; }

    public AttemptEndReason? EndReason { get; set; }

    public Outcome? Outcome { get; set; }

    public int HintsRevealed { get; set; }

    public int RunCount { get; set; }

    public int SubmitCount { get; set; }

    public string CurrentCode { get; set; } = "";

    public string? LastSubmittedCode { get; set; }

    public string? FinalCode { get; set; }

    public string? Notes { get; set; }

    /// <summary>Optimistic concurrency token, so two tabs can't silently overwrite each other.</summary>
    public int Version { get; set; }

    public bool IsOpen => EndedAt is null;

    /// <summary>The Attempt passed, and the user hasn't yet said how it went.</summary>
    public bool IsAwaitingOutcome => EndReason == AttemptEndReason.Passed && Outcome is null;

    public TimeSpan? TimeSpent => EndedAt - StartedAt;

    public static Attempt Start(int problemId, int targetPatternId, string code, DateTime now) => new()
    {
        ProblemId = problemId,
        TargetPatternId = targetPatternId,
        StartedAt = now,
        LastActivityAt = now,
        CurrentCode = code,
    };

    public bool IsAbandonedAt(DateTime now) => IsOpen && now - LastActivityAt >= AbandonAfter;

    public void SaveCode(string code, DateTime now)
    {
        EnsureOpen();
        CurrentCode = code;
        LastActivityAt = now;
    }

    /// <summary>Reveals the next Hint and returns its 1-based order.</summary>
    public int RevealNextHint(int hintCount, DateTime now)
    {
        EnsureOpen();
        if (HintsRevealed >= hintCount)
        {
            throw new AttemptStateException("All hints have already been revealed.");
        }

        HintsRevealed++;
        LastActivityAt = now;
        return HintsRevealed;
    }

    /// <summary>Whether the Target Pattern can still change: only before the first Run or Submit (spec §6.6).</summary>
    public bool CanChangeTarget => IsOpen && RunCount == 0 && SubmitCount == 0;

    public void ChangeTarget(int patternId, DateTime now)
    {
        EnsureOpen();
        if (!CanChangeTarget)
        {
            throw new AttemptStateException("The pattern can only be changed before the first Run.");
        }

        TargetPatternId = patternId;
        LastActivityAt = now;
    }

    public void RecordRun(string code, DateTime now)
    {
        EnsureOpen();
        RunCount++;
        CurrentCode = code;
        LastActivityAt = now;
    }

    /// <summary>
    /// Records a Submit. A passing Submit ends the Attempt: the Outcome is Hinted if any Hint was revealed,
    /// otherwise it waits for the user's choice.
    /// </summary>
    public void RecordSubmit(string code, bool passed, DateTime now)
    {
        EnsureOpen();
        SubmitCount++;
        CurrentCode = code;
        LastSubmittedCode = code;
        LastActivityAt = now;

        if (passed)
        {
            End(AttemptEndReason.Passed, HintsRevealed > 0 ? Attempts.Outcome.Hinted : null, now);
        }
    }

    public void GiveUp(DateTime now) => End(AttemptEndReason.GaveUp, Attempts.Outcome.Failed, now);

    public void RevealSolution(DateTime now) => End(AttemptEndReason.RevealedSolution, Attempts.Outcome.Failed, now);

    public void Abandon(DateTime now)
    {
        if (!IsAbandonedAt(now))
        {
            throw new AttemptStateException("This attempt has been active within the last 24 hours.");
        }

        // The Attempt ended when activity stopped, not when the sweep noticed.
        End(AttemptEndReason.Abandoned, Attempts.Outcome.Failed, LastActivityAt);
    }

    /// <summary>The user says how a passed Attempt went.</summary>
    public void ChooseOutcome(Outcome outcome, string? notes)
    {
        if (!IsAwaitingOutcome)
        {
            throw new AttemptStateException(IsOpen
                ? "This attempt hasn't passed yet."
                : "This attempt's outcome has already been recorded.");
        }

        if (outcome == Attempts.Outcome.Failed)
        {
            throw new AttemptStateException("A passed attempt can't be marked as Failed.");
        }

        Outcome = outcome;
        SetNotes(notes);
    }

    public void SetNotes(string? notes) => Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();

    private void End(AttemptEndReason reason, Outcome? outcome, DateTime now)
    {
        EnsureOpen();
        EndReason = reason;
        Outcome = outcome;
        EndedAt = now;
        FinalCode = CurrentCode;
    }

    private void EnsureOpen()
    {
        if (!IsOpen)
        {
            throw new AttemptStateException("This attempt has already ended.");
        }
    }
}
