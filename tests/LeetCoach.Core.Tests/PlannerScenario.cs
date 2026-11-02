using LeetCoach.Core.Attempts;
using LeetCoach.Core.Judging;
using LeetCoach.Core.Planning;
using LeetCoach.Core.Problems;
using LeetCoach.Core.Workspace;

namespace LeetCoach.Core.Tests;

/// <summary>
/// A small Catalogue and a faked clock for writing planner tests in domain terms: practise a Problem with an
/// Outcome, move to the next day, look at the plan.
/// </summary>
internal sealed class PlannerScenario
{
    public const int TwoPointers = 1;
    public const int SlidingWindow = 2;
    public const int HashMap = 3;
    public const int BinarySearch = 4;

    public const int TwoPointersEasy = 10;
    public const int TwoPointersMedium = 11;
    public const int TwoPointersHard = 12;
    public const int SlidingWindowEasy = 20;
    public const int SlidingWindowMedium = 21;
    public const int HashMapEasy = 30;

    /// <summary>Linked to sliding window first, then hash map.</summary>
    public const int SnackRun = 31;

    /// <summary>A Monday morning.</summary>
    public static readonly DateTime Start = new(2026, 3, 2, 8, 0, 0, DateTimeKind.Utc);

    public PlannerScenario()
    {
        Patterns = new InMemoryPatternStore(Attempts, Problems);
        Patterns.Patterns.AddRange(
        [
            new Pattern { Id = TwoPointers, Slug = "two-pointers", Name = "Two pointers", TeachingOrder = 1 },
            new Pattern { Id = SlidingWindow, Slug = "sliding-window", Name = "Sliding window", TeachingOrder = 2 },
            new Pattern { Id = HashMap, Slug = "hash-map", Name = "Hash map counting", TeachingOrder = 3 },
            new Pattern { Id = BinarySearch, Slug = "binary-search", Name = "Binary search", TeachingOrder = 4 },
        ]);
        Problems.Problems.AddRange(
        [
            Summary(TwoPointersHard, "tp-hard", Difficulty.Hard, TwoPointers),
            Summary(TwoPointersMedium, "tp-medium", Difficulty.Medium, TwoPointers),
            Summary(TwoPointersEasy, "tp-easy", Difficulty.Easy, TwoPointers),
            Summary(SlidingWindowEasy, "sw-easy", Difficulty.Easy, SlidingWindow),
            Summary(SlidingWindowMedium, "sw-medium", Difficulty.Medium, SlidingWindow),
            Summary(HashMapEasy, "hm-easy", Difficulty.Easy, HashMap),
            Summary(SnackRun, "snack-run", Difficulty.Medium, SlidingWindow, HashMap),
        ]);

        var workspace = new WorkspaceService(Problems, Attempts, new UnusedRunner(), Clock, new PauseBroadcast());
        Planner = new PlannerService(Patterns, Problems, Attempts, Settings, workspace, Clock);
    }

    public FakeClock Clock { get; } = new() { UtcNow = Start };

    public InMemoryAttemptStore Attempts { get; } = new();

    public InMemoryProblemStore Problems { get; } = new();

    public InMemorySettingsStore Settings { get; } = new();

    public InMemoryPatternStore Patterns { get; }

    public PlannerService Planner { get; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public Task<PlannerSnapshot> SnapshotAsync() => Planner.GetSnapshotAsync(Token);

    public async Task<DailyPlan> PlanAsync() => (await SnapshotAsync()).Plans.Single(p => p.ProblemSet.Id == ProblemSet.AlgorithmsId);

    public async Task<PatternStatus> StatusAsync(int patternId) => (await SnapshotAsync()).Find(patternId)!;

    /// <summary>Works on a Problem for 20 minutes and ends the Attempt with the Outcome.</summary>
    public async Task<Attempt> PractiseAsync(int problemId, Outcome outcome, int? targetPatternId = null)
    {
        var attempt = await StartAsync(problemId, targetPatternId);
        Clock.UtcNow += TimeSpan.FromMinutes(20);
        if (outcome == Outcome.Failed)
        {
            attempt.GiveUp(Clock.UtcNow);
        }
        else
        {
            attempt.RecordSubmit("solution", passed: true, Clock.UtcNow);
            attempt.ChooseOutcome(outcome, notes: null);
        }

        Assert.True(await Attempts.TryUpdateAsync(attempt, Token));
        return attempt;
    }

    /// <summary>Starts an Attempt and leaves it open.</summary>
    public async Task<Attempt> StartAsync(int problemId, int? targetPatternId = null)
    {
        var problem = Problems.Problems.Single(p => p.Id == problemId);
        return await Attempts.AddOrGetOpenAsync(
            Attempt.Start(problemId, targetPatternId ?? problem.PatternIds[0], "code", Clock.UtcNow), Token);
    }

    /// <summary>Moves to 8 am on a later day.</summary>
    public void AdvanceDays(int days = 1) => Clock.UtcNow = Clock.UtcNow.Date.AddDays(days).AddHours(8);

    public async Task<OperationResultAssert> SaveSettingsAsync(Action<Settings> change)
    {
        var settings = await Planner.GetSettingsAsync(Token);
        change(settings);
        var saved = await Planner.SaveSettingsAsync(settings, Token);
        return new OperationResultAssert(saved.Succeeded, saved.Error);
    }

    /// <summary>Changes the Algorithms Problem Set's planning settings: Problems per day, new Patterns, Practice Difficulties.</summary>
    public async Task<OperationResultAssert> SavePlanSettingsAsync(Action<ProblemSet> change)
    {
        var algorithms = await AlgorithmsAsync();
        change(algorithms);
        var saved = await Planner.SaveProblemSetSettingsAsync(algorithms, Token);
        return new OperationResultAssert(saved.Succeeded, saved.Error);
    }

    public async Task<ProblemSet> AlgorithmsAsync() =>
        (await Planner.GetProblemSetsAsync(Token)).Single(s => s.Id == ProblemSet.AlgorithmsId);

    private static ProblemSummary Summary(int id, string slug, Difficulty difficulty, params int[] patternIds) =>
        new(id, slug, slug, difficulty, Problem.DefaultExpectedMinutes(difficulty), [.. patternIds.Select(p => $"pattern {p}")], patternIds);

    public sealed record OperationResultAssert(bool Succeeded, string? Error);

    private sealed class UnusedRunner : ICodeRunner
    {
        public Task<RunResult> RunAsync(RunRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Planner tests don't run code.");
    }
}
