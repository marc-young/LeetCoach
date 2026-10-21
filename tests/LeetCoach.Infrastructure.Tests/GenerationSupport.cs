using LeetCoach.Core.Generation;
using LeetCoach.Core.Planning;
using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Catalogue;
using LeetCoach.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>Drafts as a generator might return them, built around one small, real problem.</summary>
internal static class Drafts
{
    public const string Reference = """
        public class Solution
        {
            public int LongestRun(int[] values)
            {
                int best = 0, run = 0;
                for (var i = 0; i < values.Length; i++)
                {
                    run = i > 0 && values[i] == values[i - 1] ? run + 1 : 1;
                    best = Math.Max(best, run);
                }

                return best;
            }
        }
        """;

    /// <summary>Correct, but quadratic on a long run of equal values.</summary>
    public const string BruteForce = """
        public class Solution
        {
            public int LongestRun(int[] values)
            {
                var best = 0;
                for (var i = 0; i < values.Length; i++)
                {
                    var j = i;
                    while (j < values.Length && values[j] == values[i]) j++;
                    best = Math.Max(best, j - i);
                }

                return best;
            }
        }
        """;

    /// <summary>150,000 equal values: instant for the Reference Solution, about 10^10 steps for the brute force.</summary>
    public const string LargeGenerator = """
        var values = new int[200_000];
        for (var i = 0; i < values.Length; i++) values[i] = i < 150_000 ? 7 : i % 3;
        return [values];
        """;

    public static ProblemDraft LongestRun(string patternSlug = "sliding-window") => new()
    {
        Title = "Steady Signal",
        Slug = "steady-signal",
        Difficulty = Difficulty.Easy,
        ExpectedMinutes = 15,
        StatementMarkdown = "A sensor reports `values`. Return the length of the longest run of consecutive equal readings, or `0` if there are none.\n\n**Constraints**\n\n- `0 <= values.length <= 200000`",
        Signature = new ProblemSignature { MethodName = "LongestRun", ReturnType = "int", Parameters = [new SignatureParameter("values", "int[]")] },
        Comparison = ComparisonMode.Exact,
        VisibleTestCases = [new("[[1,1,2]]", "2"), new("[[5,4,3]]", "1")],
        HiddenTestCases =
        [
            new("[[]]", "0"),
            new("[[9]]", "1"),
            new("[[2,2,2,2]]", "4"),
            new("[[1,2,2,3,3,3]]", "3"),
            new("[[3,3,3,1,2]]", "3"),
            new("[[-1,-1,0,0,0,-1]]", "3"),
        ],
        LargeTestCaseGenerators = [LargeGenerator],
        Hints = ["What do you need to remember about the previous reading?", "Keep the current run's length and the best so far."],
        ReferenceSolution = Reference,
        BruteForceSolution = BruteForce,
        SimilarLeetCodeUrl = "https://leetcode.com/problems/max-consecutive-ones/",
        PatternSlugs = [patternSlug],
    };
}

/// <summary>Returns queued replies in order, and records every request it was given.</summary>
internal sealed class ScriptedGenerator : IProblemGenerator
{
    private readonly Queue<GeneratorReply> _replies = new();
    private int _callCount;

    public ScriptedGenerator(params GeneratorReply[] replies)
    {
        foreach (var reply in replies)
        {
            _replies.Enqueue(reply);
        }
    }

    public string? UnavailableReason { get; set; }

    public List<(GenerationRequest Request, IReadOnlyList<RepairRound> Repairs)> Calls { get; } = [];

    public int CallCount => Volatile.Read(ref _callCount);

    /// <summary>When set, each call waits for this before replying, so a test can watch a generation in progress.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public async Task<GeneratorReply> GenerateAsync(GenerationRequest request, IReadOnlyList<RepairRound> repairs, CancellationToken cancellationToken)
    {
        Calls.Add((request, [.. repairs]));
        Interlocked.Increment(ref _callCount);
        if (Gate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        return _replies.Count > 1 ? _replies.Dequeue() : _replies.Peek();
    }

    public static GeneratorReply Reply(ProblemDraft draft) => GeneratorReply.Drafted(draft, $"{{\"title\":\"{draft.Title}\"}}");
}

/// <summary>The real stores and judge over an in-memory database seeded with the Catalogue.</summary>
internal sealed class GenerationWorld : IAsyncDisposable
{
    private GenerationWorld(TestDatabase database, FixedClock clock)
    {
        Database = database;
        Clock = clock;
        Drafts = new EfDraftStore(database.Contexts);
        Problems = new EfProblemStore(database.Contexts);
        Patterns = new EfPatternStore(database.Contexts);
        Attempts = new EfAttemptStore(database.Contexts);
        Settings = new EfSettingsStore(database.Contexts);
        Runner = Tests.Runner.Create();
        Verifier = new ProblemVerifier(Runner);
    }

    public TestDatabase Database { get; }

    public FixedClock Clock { get; }

    public EfDraftStore Drafts { get; }

    public EfProblemStore Problems { get; }

    public EfPatternStore Patterns { get; }

    public EfAttemptStore Attempts { get; }

    public EfSettingsStore Settings { get; }

    public Judging.ChildProcessCodeRunner Runner { get; }

    public ProblemVerifier Verifier { get; }

    public static async Task<GenerationWorld> CreateAsync(bool seed = true)
    {
        var database = await TestDatabase.CreateAsync();
        var clock = new FixedClock(new DateTime(2026, 10, 21, 9, 0, 0, DateTimeKind.Utc));
        if (seed)
        {
            await new CatalogueImporter(database.Contexts, clock, NullLogger<CatalogueImporter>.Instance)
                .ImportAsync(Repo.CataloguePath, TestContext.Current.CancellationToken);
        }

        return new GenerationWorld(database, clock);
    }

    public GenerationService Service(IProblemGenerator generator) => new(generator, Patterns, Drafts, Verifier, Clock);

    public DraftReviewService Review() => new(Problems, Drafts, Verifier, Clock);

    public async Task<Pattern> PatternAsync(string slug) =>
        (await Patterns.ListAsync(TestContext.Current.CancellationToken)).Single(p => p.Slug == slug);

    public async ValueTask DisposeAsync()
    {
        Runner.Dispose();
        await Database.DisposeAsync();
    }
}
