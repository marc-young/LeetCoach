using LeetCoach.Core.Attempts;
using LeetCoach.Core.Common;
using LeetCoach.Core.Problems;
using LeetCoach.Core.Scheduling;
using LeetCoach.Core.Workspace;

namespace LeetCoach.Core.Planning;

/// <summary>Everything the planner reads. <see cref="Patterns"/> includes merged Patterns, so old ids can be resolved.</summary>
public sealed record PlannerInput(
    IReadOnlyList<Pattern> Patterns,
    IReadOnlyList<ProblemSummary> Problems,
    IReadOnlyList<Attempt> Attempts,
    Settings Settings,
    DateTime UtcNow,
    TimeZoneInfo TimeZone);

public enum PlanItemKind
{
    /// <summary>A started Pattern whose Review is due.</summary>
    Review,

    /// <summary>An Unstarted Pattern being introduced.</summary>
    NewPattern,
}

public enum PlanItemState
{
    ToDo,
    InProgress,

    /// <summary>Passed today; the user hasn't said how it went yet.</summary>
    AwaitingOutcome,
    Done,
}

public enum ProblemChoice
{
    /// <summary>A Problem the user has never attempted.</summary>
    Unseen,

    /// <summary>Every linked Problem has been seen; this is the one attempted longest ago.</summary>
    Repeat,

    /// <summary>The Pattern has no Problem that can be offered.</summary>
    None,

    /// <summary>The Problem of the Attempt already made for this item today.</summary>
    Attempted,
}

public sealed record PlanItem(
    PatternStatus Pattern,
    PlanItemKind Kind,
    PlanItemState State,
    ProblemSummary? Problem,
    ProblemChoice Choice,
    Attempt? Attempt,
    double? RetrievabilityAtStartOfDay,
    int? DaysOverdue)
{
    /// <summary>The Pattern has run out of unseen Problems, so a new one should be generated (spec §5.6, step 4).</summary>
    public bool NeedsNewProblem => Choice is ProblemChoice.Repeat or ProblemChoice.None;
}

/// <param name="UnstartedWithProblems">Unstarted Patterns with an Accepted Problem at one of the Practice Difficulties.</param>
/// <param name="UnstartedWithoutProblems">Unstarted Patterns with no Accepted Problem at all.</param>
/// <param name="UnstartedOnlyAtOtherDifficulties">Unstarted Patterns whose Problems are all at difficulties the user doesn't practise.</param>
public sealed record DailyPlan(
    DateOnly Date,
    IReadOnlyList<PlanItem> Items,
    int Slots,
    int DueReviewCount,
    int UnstartedWithProblems,
    int UnstartedWithoutProblems,
    int UnstartedOnlyAtOtherDifficulties)
{
    /// <summary>Unstarted Patterns that could have been introduced today but weren't (limits or full slots).</summary>
    public int NewPatternsWaiting => UnstartedWithProblems - Items.Count(i => i.Kind == PlanItemKind.NewPattern);

    /// <summary>Due Reviews that didn't fit in today's slots. They come back tomorrow on their own.</summary>
    public int DueReviewsNotPlanned => DueReviewCount - Items.Count(i => i.Kind == PlanItemKind.Review);

    public int DoneCount => Items.Count(i => i.State == PlanItemState.Done);

    /// <summary>Every planned item is done (or there was nothing to plan): the plan shows "done for today".</summary>
    public bool IsComplete => Items.All(i => i.State is PlanItemState.Done or PlanItemState.AwaitingOutcome);
}

public sealed record PatternStatus(
    Pattern Pattern,
    PatternSchedule Schedule,
    double? Retrievability,
    bool IsDue,
    bool IsFlaggedWeak,
    int? WeakRank,
    int ProblemCount,
    int UnseenProblemCount,
    int OfferedProblemCount,
    int UnseenOfferedProblemCount)
{
    public bool IsStarted => Schedule.IsStarted;

    /// <summary>The Pattern has Problems, but none at the Practice Difficulties.</summary>
    public bool HasProblemsOnlyAtOtherDifficulties => ProblemCount > 0 && OfferedProblemCount == 0;
}

public sealed record PlannerSnapshot(
    DateOnly Today,
    DailyPlan Plan,
    IReadOnlyList<PatternStatus> Patterns,
    IReadOnlyList<PatternStatus> WeakPatterns,
    Fsrs Fsrs,
    Difficulties PracticeDifficulties)
{
    public PatternStatus? Find(int patternId) => Patterns.FirstOrDefault(p => p.Pattern.Id == patternId);

    /// <summary>The difficulty the plan would prefer for this kind of item, so a generated Problem is one it can offer.</summary>
    public Difficulty PreferredDifficulty(PlanItemKind kind) => Planner.PreferredDifficulty(kind, PracticeDifficulties);
}

/// <summary>
/// Derives every Pattern's schedule from the Attempts, then builds the Daily Plan (spec §5.6) and the
/// Weak Pattern ranking (spec §5.7). A pure function of its input.
/// </summary>
public static class Planner
{
    public static PlannerSnapshot Build(PlannerInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var today = ClockExtensions.LocalDay(input.UtcNow, input.TimeZone);
        var fsrs = new Fsrs(FsrsParameters.Default, SafeRetention(input.Settings.DesiredRetention));
        var offered = input.Settings.PracticeDifficulties.OrAll();
        var resolve = PatternResolver(input.Patterns);

        var active = input.Patterns
            .Where(p => p.MergedIntoId is null)
            .OrderBy(p => p.TeachingOrder)
            .ThenBy(p => p.Id)
            .ToList();
        var problemsById = input.Problems.DistinctBy(p => p.Id).ToDictionary(p => p.Id);
        var attemptsByProblem = input.Attempts.ToLookup(a => a.ProblemId);
        var evidence = Evidence(input.Attempts, problemsById, resolve);

        var statuses = new List<PatternStatus>();
        var startOfDay = new Dictionary<int, PatternSchedule>();
        foreach (var pattern in active)
        {
            var reviews = evidence[pattern.Id].ToList();
            var schedule = PatternSchedule.Replay(reviews, fsrs, input.TimeZone);
            startOfDay[pattern.Id] = PatternSchedule.Replay(
                reviews.Where(r => ClockExtensions.LocalDay(r.EndedAt, input.TimeZone) < today), fsrs, input.TimeZone);

            var linked = input.Problems.Where(p => p.PatternIds.Any(id => resolve(id) == pattern.Id)).ToList();
            var linkedOffered = linked.Where(p => offered.Includes(p.Difficulty)).ToList();
            statuses.Add(new PatternStatus(
                pattern,
                schedule,
                schedule.RetrievabilityOn(today),
                schedule.IsDueOn(today),
                schedule.LatestOutcome is Outcome.Failed or Outcome.Hinted,
                WeakRank: null,
                linked.Count,
                linked.Count(p => !attemptsByProblem[p.Id].Any()),
                linkedOffered.Count,
                linkedOffered.Count(p => !attemptsByProblem[p.Id].Any())));
        }

        // Weak Patterns: started ones, lowest stability first (spec §5.7).
        var weak = statuses
            .Where(s => s.IsStarted)
            .OrderBy(s => s.Schedule.State!.Stability)
            .ThenBy(s => s.Pattern.TeachingOrder)
            .Select((s, rank) => s with { WeakRank = rank + 1 })
            .ToList();
        var ranks = weak.ToDictionary(s => s.Pattern.Id, s => s.WeakRank);
        statuses = statuses.Select(s => s with { WeakRank = ranks.GetValueOrDefault(s.Pattern.Id) }).ToList();
        var byId = statuses.ToDictionary(s => s.Pattern.Id);

        var plan = BuildPlan(input, today, offered, active, byId, startOfDay, attemptsByProblem, problemsById, resolve);
        return new PlannerSnapshot(today, plan, statuses, weak.Select(w => byId[w.Pattern.Id]).ToList(), fsrs, offered);
    }

    /// <summary>
    /// Every ended Attempt with an Outcome, as reviews per Pattern: a full review of its Target Pattern, and for
    /// Failed or Hinted Attempts also a review of the Problem's other Patterns (spec §5.4, §11 item 1).
    /// </summary>
    public static ILookup<int, ReviewEvidence> Evidence(
        IEnumerable<Attempt> attempts, IReadOnlyDictionary<int, ProblemSummary> problems, Func<int, int> resolvePattern)
    {
        var reviews = new List<(int PatternId, ReviewEvidence Review)>();
        foreach (var attempt in attempts)
        {
            if (attempt is not { EndedAt: { } endedAt, Outcome: { } outcome })
            {
                continue;
            }

            var target = resolvePattern(attempt.TargetPatternId);
            reviews.Add((target, new ReviewEvidence(attempt.Id, attempt.ProblemId, endedAt, outcome, IsTarget: true)));

            if (OutcomeGrades.CountsForOtherPatterns(outcome) && problems.TryGetValue(attempt.ProblemId, out var problem))
            {
                foreach (var other in problem.PatternIds.Select(resolvePattern).Where(id => id != target).Distinct())
                {
                    reviews.Add((other, new ReviewEvidence(attempt.Id, attempt.ProblemId, endedAt, outcome, IsTarget: false)));
                }
            }
        }

        return reviews.ToLookup(r => r.PatternId, r => r.Review);
    }

    /// <summary>Maps a Pattern id to the Pattern it was (perhaps repeatedly) merged into.</summary>
    public static Func<int, int> PatternResolver(IReadOnlyList<Pattern> patterns)
    {
        var mergedInto = patterns.Where(p => p.MergedIntoId is not null).ToDictionary(p => p.Id, p => p.MergedIntoId!.Value);
        return id =>
        {
            // Bounded, so a corrupt cycle can't hang the app.
            for (var hops = 0; hops <= mergedInto.Count && mergedInto.TryGetValue(id, out var next); hops++)
            {
                id = next;
            }

            return id;
        };
    }

    private static DailyPlan BuildPlan(
        PlannerInput input,
        DateOnly today,
        Difficulties offered,
        List<Pattern> active,
        Dictionary<int, PatternStatus> statuses,
        Dictionary<int, PatternSchedule> startOfDay,
        ILookup<int, Attempt> attemptsByProblem,
        Dictionary<int, ProblemSummary> problems,
        Func<int, int> resolve)
    {
        var slots = Math.Clamp(input.Settings.ProblemsPerDay, 1, Settings.MaxProblemsPerDay);
        var newPerDay = Math.Clamp(input.Settings.NewPatternsPerDay, 0, Settings.MaxNewPatternsPerDay);

        // The plan is decided as things stood at the start of the day, so practising doesn't reshuffle it.
        var due = active
            .Where(p => startOfDay[p.Id].IsDueOn(today))
            .OrderBy(p => startOfDay[p.Id].RetrievabilityOn(today))
            .ThenBy(p => p.TeachingOrder)
            .ThenBy(p => p.Id)
            .ToList();
        var chosen = due.Take(slots).Select(p => (Pattern: p, Kind: PlanItemKind.Review)).ToList();

        var unstarted = active.Where(p => !startOfDay[p.Id].IsStarted).ToList();
        // A Pattern can only be introduced with a Problem at a difficulty the user practises.
        var practicable = unstarted.Where(p => statuses[p.Id].OfferedProblemCount > 0).ToList();
        var newCount = Math.Min(newPerDay, slots - chosen.Count);
        chosen.AddRange(practicable.Take(Math.Max(0, newCount)).Select(p => (p, PlanItemKind.NewPattern)));

        var used = new HashSet<int>();
        var items = new List<PlanItem>();
        foreach (var (pattern, kind) in chosen)
        {
            var item = TodaysAttempt(input, today, pattern.Id, resolve, problems, statuses[pattern.Id], kind) is { } worked
                ? AsOfStartOfDay(worked)
                : Suggest(pattern.Id, kind, used);
            if (item.Problem is { } problem)
            {
                used.Add(problem.Id);
            }

            items.Add(item);
        }

        // Choosing in plan order can leave an item with nothing because an earlier one took the only Problem it could
        // use, e.g. with Medium only, a Problem linked to two Patterns may be the sole Medium one for the second. Fewer
        // Practice Difficulties make that likelier, so hand the Problem over when the earlier item has another to take.
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is not { State: PlanItemState.ToDo, Choice: ProblemChoice.None } needy)
            {
                continue;
            }

            for (var j = 0; j < items.Count; j++)
            {
                if (items[j] is not { State: PlanItemState.ToDo, Problem: { } held } holder || j == i)
                {
                    continue;
                }

                var taken = Suggest(needy.Pattern.Pattern.Id, needy.Kind, used.Where(id => id != held.Id).ToHashSet());
                var instead = Suggest(holder.Pattern.Pattern.Id, holder.Kind, used);
                if (taken.Problem?.Id == held.Id && instead.Problem is { } other)
                {
                    items[i] = taken;
                    items[j] = instead;
                    used.Add(other.Id);
                    break;
                }
            }
        }

        PlanItem Suggest(int patternId, PlanItemKind kind, HashSet<int> unavailable) =>
            AsOfStartOfDay(Planner.Suggest(input.Attempts, patternId, kind, offered, statuses[patternId], attemptsByProblem, problems.Values, resolve, unavailable));

        PlanItem AsOfStartOfDay(PlanItem item)
        {
            var schedule = startOfDay[item.Pattern.Pattern.Id];
            return item with
            {
                RetrievabilityAtStartOfDay = schedule.RetrievabilityOn(today),
                DaysOverdue = schedule.DaysOverdueOn(today),
            };
        }

        return new DailyPlan(
            today,
            items,
            slots,
            due.Count,
            practicable.Count,
            unstarted.Count(p => statuses[p.Id].ProblemCount == 0),
            unstarted.Count(p => statuses[p.Id].HasProblemsOnlyAtOtherDifficulties));
    }

    /// <summary>An item already worked on today: done, awaiting its Outcome, or in progress.</summary>
    private static PlanItem? TodaysAttempt(
        PlannerInput input, DateOnly today, int patternId, Func<int, int> resolve,
        Dictionary<int, ProblemSummary> problems, PatternStatus status, PlanItemKind kind)
    {
        var targeted = input.Attempts.Where(a => resolve(a.TargetPatternId) == patternId).ToList();
        var endedToday = targeted
            .Where(a => a.EndedAt is { } ended && ClockExtensions.LocalDay(ended, input.TimeZone) == today && (a.Outcome is not null || a.IsAwaitingOutcome))
            .OrderByDescending(a => a.EndedAt)
            .ThenByDescending(a => a.Id)
            .FirstOrDefault();
        if (endedToday is not null)
        {
            var state = endedToday.Outcome is null ? PlanItemState.AwaitingOutcome : PlanItemState.Done;
            return new PlanItem(status, kind, state, problems.GetValueOrDefault(endedToday.ProblemId), ProblemChoice.Attempted, endedToday, null, null);
        }

        var open = targeted.Where(a => a.IsOpen).OrderByDescending(a => a.LastActivityAt).FirstOrDefault();
        return open is null
            ? null
            : new PlanItem(status, kind, PlanItemState.InProgress, problems.GetValueOrDefault(open.ProblemId), ProblemChoice.Attempted, open, null, null);
    }

    /// <summary>
    /// Picks a Problem for an item (spec §5.6, step 4) at one of the Practice Difficulties: an unseen one, preferring
    /// Easy for a new Pattern and Medium for a Review; failing that, the one attempted longest ago.
    /// </summary>
    private static PlanItem Suggest(
        IReadOnlyList<Attempt> attempts,
        int patternId,
        PlanItemKind kind,
        Difficulties offered,
        PatternStatus status,
        ILookup<int, Attempt> attemptsByProblem,
        IEnumerable<ProblemSummary> problems,
        Func<int, int> resolve,
        HashSet<int> used)
    {
        // A Problem with an open Attempt for another Pattern would resume that Attempt, not practise this one.
        var busy = attempts.Where(a => a.IsOpen && resolve(a.TargetPatternId) != patternId).Select(a => a.ProblemId).ToHashSet();
        var candidates = problems
            .Where(p => offered.Includes(p.Difficulty) && !used.Contains(p.Id) && !busy.Contains(p.Id))
            .Select(p => (Problem: p, Position: p.PatternIds.Select(resolve).ToList().IndexOf(patternId)))
            .Where(c => c.Position >= 0)
            .ToList();

        var unseen = candidates
            .Where(c => !attemptsByProblem[c.Problem.Id].Any())
            .OrderBy(c => DifficultyPreference(kind, c.Problem.Difficulty))
            .ThenBy(c => c.Position)
            .ThenBy(c => c.Problem.Title, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(c => c.Problem.Id)
            .Select(c => c.Problem)
            .FirstOrDefault();
        if (unseen is not null)
        {
            return new PlanItem(status, kind, PlanItemState.ToDo, unseen, ProblemChoice.Unseen, null, null, null);
        }

        var oldest = candidates
            .OrderBy(c => attemptsByProblem[c.Problem.Id].Max(a => a.StartedAt))
            .ThenBy(c => c.Problem.Id)
            .Select(c => c.Problem)
            .FirstOrDefault();
        return oldest is null
            ? new PlanItem(status, kind, PlanItemState.ToDo, null, ProblemChoice.None, null, null, null)
            : new PlanItem(status, kind, PlanItemState.ToDo, oldest, ProblemChoice.Repeat, null, null, null);
    }

    /// <summary>
    /// The first of the kind's preferred difficulties (spec §5.6, step 4) that the user practises: with only
    /// Medium and Hard chosen, a new Pattern is introduced with a Medium Problem.
    /// </summary>
    public static Difficulty PreferredDifficulty(PlanItemKind kind, Difficulties offered)
    {
        var order = DifficultyOrder(kind);
        var safe = offered.OrAll();
        return order.Where(d => safe.Includes(d)).DefaultIfEmpty(order[0]).First();
    }

    private static Difficulty[] DifficultyOrder(PlanItemKind kind) => kind == PlanItemKind.NewPattern
        ? [Difficulty.Easy, Difficulty.Medium, Difficulty.Hard]
        : [Difficulty.Medium, Difficulty.Easy, Difficulty.Hard];

    private static int DifficultyPreference(PlanItemKind kind, Difficulty difficulty)
    {
        var index = Array.IndexOf(DifficultyOrder(kind), difficulty);
        return index < 0 ? int.MaxValue : index;
    }

    /// <summary>A stored retention outside the allowed range (e.g. a hand-edited database) falls back to the nearest valid value.</summary>
    private static double SafeRetention(double retention) =>
        double.IsFinite(retention) ? Math.Clamp(retention, Fsrs.MinDesiredRetention, Fsrs.MaxDesiredRetention) : new Settings().DesiredRetention;
}
