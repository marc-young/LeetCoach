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

/// <summary>
/// A stretch of an Attempt during which its clock was stopped and the Problem hidden (spec §12, pausing).
/// <see cref="EndedAt"/> is null while the pause is still going on.
/// </summary>
public sealed record AttemptPause(DateTime StartedAt, DateTime? EndedAt);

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

    /// <summary>
    /// Every pause, oldest first; only the last can still be going on. Part of the Attempt itself, not cached state
    /// (ADR 0004), because time spent is derived from it. Replaced as a whole on each change, never mutated in place.
    /// </summary>
    public IReadOnlyList<AttemptPause> Pauses { get; set; } = [];

    /// <summary>Optimistic concurrency token, so two tabs can't silently overwrite each other.</summary>
    public int Version { get; set; }

    public bool IsOpen => EndedAt is null;

    /// <summary>The Attempt passed, and the user hasn't yet said how it went.</summary>
    public bool IsAwaitingOutcome => EndReason == AttemptEndReason.Passed && Outcome is null;

    public bool IsPaused => Pauses.Count > 0 && Pauses[^1].EndedAt is null;

    /// <summary>When the current pause began, or null if the Attempt isn't paused.</summary>
    public DateTime? PausedAt => IsPaused ? Pauses[^1].StartedAt : null;

    /// <summary>Time spent solving an ended Attempt: from its start to its end, less its pauses.</summary>
    public TimeSpan? TimeSpent => EndedAt is { } ended ? ActiveTime(ended) : null;

    /// <summary>
    /// Time spent solving up to <paramref name="now"/> (or the end, if the Attempt has ended), less its pauses.
    /// Never negative, even if the clock went backwards.
    /// </summary>
    public TimeSpan ActiveTime(DateTime now)
    {
        var end = EndedAt ?? now;
        var active = end - StartedAt - PausedTime(end);
        return active > TimeSpan.Zero ? active : TimeSpan.Zero;
    }

    /// <summary>Total paused time up to <paramref name="now"/> (or the end), counting only time within the Attempt.</summary>
    public TimeSpan PausedTime(DateTime now)
    {
        var end = EndedAt ?? now;
        var total = TimeSpan.Zero;
        foreach (var pause in Pauses)
        {
            // Clipped to the Attempt, so a pause recorded with a skewed clock can't count for more than the Attempt lasted.
            var from = Max(pause.StartedAt, StartedAt);
            var to = Min(pause.EndedAt ?? end, end);
            if (to > from)
            {
                total += to - from;
            }
        }

        return total;
    }

    public static Attempt Start(int problemId, int targetPatternId, string code, DateTime now) => new()
    {
        ProblemId = problemId,
        TargetPatternId = targetPatternId,
        StartedAt = now,
        LastActivityAt = now,
        CurrentCode = code,
    };

    /// <summary>
    /// Pausing and resuming count as activity, but a pause doesn't stop this clock: a pause longer than
    /// <see cref="AbandonAfter"/> abandons the Attempt like any other silence, so a forgotten pause can't lock the app forever.
    /// </summary>
    public bool IsAbandonedAt(DateTime now) => IsOpen && now - LastActivityAt >= AbandonAfter;

    /// <summary>Stops the clock and hides the Problem until <see cref="Resume"/>.</summary>
    public void Pause(DateTime now)
    {
        EnsureOpen();
        if (IsPaused)
        {
            throw new AttemptStateException("This attempt is already paused.");
        }

        Pauses = [.. Pauses, new AttemptPause(now, null)];
        LastActivityAt = now;
    }

    /// <summary>Restarts the clock and shows the Problem again.</summary>
    public void Resume(DateTime now)
    {
        EnsureOpen();
        if (!IsPaused)
        {
            throw new AttemptStateException("This attempt isn't paused.");
        }

        ClosePause(now);
        LastActivityAt = Max(now, LastActivityAt);
    }

    public void SaveCode(string code, DateTime now)
    {
        EnsureActive();
        CurrentCode = code;
        LastActivityAt = now;
    }

    /// <summary>Reveals the next Hint and returns its 1-based order.</summary>
    public int RevealNextHint(int hintCount, DateTime now)
    {
        EnsureActive();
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
        EnsureActive();
        if (!CanChangeTarget)
        {
            throw new AttemptStateException("The pattern can only be changed before the first Run.");
        }

        TargetPatternId = patternId;
        LastActivityAt = now;
    }

    /// <summary>
    /// Records a Run. The code was saved before it was judged, and newer code may have been saved since,
    /// so <see cref="CurrentCode"/> is left alone (spec §6.4).
    /// </summary>
    public void RecordRun(DateTime now)
    {
        EnsureActive();
        RunCount++;
        LastActivityAt = now;
    }

    /// <summary>A Submit the judge failed to run isn't the solution's fault: it is activity, but doesn't count.</summary>
    public void RecordJudgeFailure(DateTime now)
    {
        EnsureActive();
        LastActivityAt = now;
    }

    /// <summary>
    /// Records a Submit of <paramref name="code"/>, which leaves <see cref="CurrentCode"/> alone like a Run.
    /// A passing Submit ends the Attempt: the Outcome is Hinted if any Hint was revealed,
    /// otherwise it waits for the user's choice.
    /// </summary>
    public void RecordSubmit(string code, bool passed, DateTime now)
    {
        EnsureActive();
        SubmitCount++;
        LastSubmittedCode = code;
        LastActivityAt = now;

        if (passed)
        {
            End(AttemptEndReason.Passed, HintsRevealed > 0 ? Attempts.Outcome.Hinted : null, now);
        }
    }

    public void GiveUp(DateTime now)
    {
        EnsureActive();
        End(AttemptEndReason.GaveUp, Attempts.Outcome.Failed, now);
    }

    public void RevealSolution(DateTime now)
    {
        EnsureActive();
        End(AttemptEndReason.RevealedSolution, Attempts.Outcome.Failed, now);
    }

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
        if (IsPaused)
        {
            // Only abandonment ends a paused Attempt; the pause stops where the Attempt does.
            ClosePause(now);
        }

        EndReason = reason;
        Outcome = outcome;
        EndedAt = now;
        FinalCode = CurrentCode;
    }

    private void ClosePause(DateTime now)
    {
        var current = Pauses[^1];
        Pauses = [.. Pauses.Take(Pauses.Count - 1), current with { EndedAt = Max(now, current.StartedAt) }];
    }

    /// <summary>Open and not paused: while paused, the only thing an Attempt allows is <see cref="Resume"/>.</summary>
    private void EnsureActive()
    {
        EnsureOpen();
        if (IsPaused)
        {
            throw new AttemptStateException("This attempt is paused. Resume it to carry on.");
        }
    }

    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    private void EnsureOpen()
    {
        if (!IsOpen)
        {
            throw new AttemptStateException("This attempt has already ended.");
        }
    }
}
