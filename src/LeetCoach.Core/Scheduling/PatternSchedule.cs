using LeetCoach.Core.Attempts;

namespace LeetCoach.Core.Scheduling;

/// <summary>
/// One ended Attempt counted as a review of a Pattern. <see cref="IsTarget"/> is false when the Attempt
/// targeted another of its Problem's Patterns and counts here only as evidence of weakness (spec §5.4).
/// </summary>
public sealed record ReviewEvidence(int AttemptId, int ProblemId, DateTime EndedAt, Outcome Outcome, bool IsTarget);

/// <summary>One review in a Pattern's replayed history, with the state it left behind.</summary>
public sealed record ReviewStep(
    ReviewEvidence Evidence,
    DateOnly Day,
    Grade Grade,
    int? ElapsedDays,
    double? RetrievabilityBefore,
    MemoryState State,
    int IntervalDays)
{
    public DateOnly Due => Day.AddDays(IntervalDays);
}

/// <summary>
/// A Pattern's scheduling state, derived by replaying its reviews through FSRS (ADR 0004). Never stored:
/// rebuilding it is just another replay.
/// </summary>
public sealed class PatternSchedule
{
    private readonly Fsrs _fsrs;

    private PatternSchedule(Fsrs fsrs, IReadOnlyList<ReviewStep> steps)
    {
        _fsrs = fsrs;
        Steps = steps;
    }

    public IReadOnlyList<ReviewStep> Steps { get; }

    /// <summary>False for an Unstarted Pattern: one with no reviews yet.</summary>
    public bool IsStarted => Steps.Count > 0;

    public ReviewStep? Latest => Steps.Count == 0 ? null : Steps[^1];

    public MemoryState? State => Latest?.State;

    public DateOnly? LastReviewed => Latest?.Day;

    public DateOnly? Due => Latest?.Due;

    public Outcome? LatestOutcome => Latest?.Evidence.Outcome;

    public bool IsDueOn(DateOnly day) => Due is { } due && due <= day;

    /// <summary>Days past the due date (0 when due that day), or null when not due.</summary>
    public int? DaysOverdueOn(DateOnly day) => Due is { } due && due <= day ? day.DayNumber - due.DayNumber : null;

    /// <summary>The predicted chance of recalling the Pattern on a day, or null for an Unstarted Pattern.</summary>
    public double? RetrievabilityOn(DateOnly day) =>
        Latest is { } latest ? _fsrs.Retrievability(Math.Max(0, day.DayNumber - latest.Day.DayNumber), latest.State.Stability) : null;

    /// <summary>Retrievability for each day in a range, as each review then stood: the forgetting curve.</summary>
    public IReadOnlyList<(DateOnly Day, double Retrievability)> Curve(DateOnly from, DateOnly to)
    {
        var points = new List<(DateOnly, double)>();
        if (!IsStarted || to < from)
        {
            return points;
        }

        var index = -1;
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            while (index + 1 < Steps.Count && Steps[index + 1].Day <= day)
            {
                index++;
            }

            if (index >= 0)
            {
                var step = Steps[index];
                points.Add((day, _fsrs.Retrievability(day.DayNumber - step.Day.DayNumber, step.State.Stability)));
            }
        }

        return points;
    }

    /// <summary>
    /// Replays reviews in the order they ended. Elapsed time is counted in whole local calendar days, so two
    /// reviews on the same day use FSRS's same-day (short-term) update.
    /// </summary>
    public static PatternSchedule Replay(IEnumerable<ReviewEvidence> evidence, Fsrs fsrs, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(fsrs);
        ArgumentNullException.ThrowIfNull(timeZone);

        var steps = new List<ReviewStep>();
        foreach (var review in evidence.OrderBy(e => e.EndedAt).ThenBy(e => e.AttemptId))
        {
            var day = Common.ClockExtensions.LocalDay(review.EndedAt, timeZone);
            var grade = OutcomeGrades.For(review.Outcome);
            if (steps.Count == 0)
            {
                var first = fsrs.First(grade);
                steps.Add(new ReviewStep(review, day, grade, null, null, first, IntervalDays(fsrs, grade, first)));
                continue;
            }

            var previous = steps[^1];
            var elapsed = Math.Max(0, day.DayNumber - previous.Day.DayNumber);
            var retrievability = fsrs.Retrievability(elapsed, previous.State.Stability);
            var state = fsrs.Next(previous.State, grade, elapsed);
            steps.Add(new ReviewStep(review, day, grade, elapsed, retrievability, state, IntervalDays(fsrs, grade, state)));
        }

        return new PatternSchedule(fsrs, steps);
    }

    /// <summary>
    /// A failed review is followed by a one-day relearning step: the Pattern comes back the next day, however
    /// stable it was before (spec §5.3). FSRS's post-lapse stability still drives every interval after that.
    /// </summary>
    private static int IntervalDays(Fsrs fsrs, Grade grade, MemoryState state) =>
        grade == Grade.Again ? 1 : fsrs.NextIntervalDays(state.Stability);
}

/// <summary>The mapping from Outcome to FSRS grade (spec §5.2). It lives only here.</summary>
public static class OutcomeGrades
{
    public static Grade For(Outcome outcome) => outcome switch
    {
        Outcome.Failed => Grade.Again,
        Outcome.Hinted => Grade.Hard,
        Outcome.Struggled => Grade.Good,
        Outcome.Clean => Grade.Easy,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
    };

    /// <summary>
    /// Whether an Attempt also counts for its Problem's other Patterns: only Failed and Hinted do, as real evidence
    /// of weakness, so one solve can't advance several schedules (spec §11, item 1).
    /// </summary>
    public static bool CountsForOtherPatterns(Outcome outcome) => outcome is Outcome.Failed or Outcome.Hinted;
}
