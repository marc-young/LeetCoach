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

    public const string OverdueReference = """
        public class Solution
        {
            public IEnumerable<string> Overdue(IEnumerable<Loan> loans, int limit) =>
                loans.Where(loan => loan.DaysOut > limit).Select(loan => loan.Title);
        }
        """;

    /// <summary>Correct, but with a loop, so it breaks <c>NoLoops</c>.</summary>
    public const string OverduePlain = """
        public class Solution
        {
            public IEnumerable<string> Overdue(IEnumerable<Loan> loans, int limit)
            {
                var titles = new List<string>();
                foreach (var loan in loans)
                {
                    if (loan.DaysOut > limit)
                    {
                        titles.Add(loan.Title);
                    }
                }

                return titles;
            }
        }
        """;

    /// <summary>
    /// A LINQ draft as the Fluency schema returns it (spec §12.7): a Provided Type, an Answer Rule, a Plain Solution and
    /// sequence objects in the inputs, with no large cases and no Brute Force.
    /// </summary>
    public static ProblemDraft OverdueLoans(string patternSlug = "linq-filtering-projection") => new()
    {
        Title = "Overdue Shelf",
        Slug = "overdue-shelf",
        Difficulty = Difficulty.Easy,
        ExpectedMinutes = 5,
        StatementMarkdown = "A library lists its `loans`. Return the titles of the loans that have been out for more than `limit` days, in the order the loans are listed. `loans` can be enumerated only once.\n\n**Constraints**\n\n- `0 <= loans.length <= 100`\n- `0 <= DaysOut, limit <= 365`",
        ProvidedTypes = "public record Loan(string Member, string Title, int DaysOut);",
        Signature = new ProblemSignature
        {
            MethodName = "Overdue",
            ReturnType = "IEnumerable<string>",
            Parameters = [new SignatureParameter("loans", "IEnumerable<Loan>"), new SignatureParameter("limit", "int")],
        },
        Comparison = ComparisonMode.Exact,
        AnswerRules = ["NoLoops"],
        VisibleTestCases =
        [
            new("""[[{"member":"Ann","title":"Dune","daysOut":30},{"member":"Bo","title":"Emma","daysOut":10},{"member":"Cy","title":"Ulysses","daysOut":22}], 21]""", """["Dune","Ulysses"]"""),
            new("""[{"items":[{"member":"Ann","title":"Kim","daysOut":5}],"maxPasses":1}, 5]""", "[]"),
        ],
        HiddenTestCases =
        [
            new("[[], 0]", "[]"),
            new("""[[{"member":"Ann","title":"Kim","daysOut":6}], 5]""", """["Kim"]"""),
            new("""[[{"member":"Ann","title":"Kim","daysOut":9},{"member":"Bo","title":"Kim","daysOut":9}], 1]""", """["Kim","Kim"]"""),
            new("""[{"items":[{"member":"A","title":"X","daysOut":3},{"member":"B","title":"Y","daysOut":4}],"maxPasses":1}, 3]""", """["Y"]"""),
            new("""[[{"member":"A","title":"b","daysOut":40},{"member":"B","title":"a","daysOut":50}], 0]""", """["b","a"]"""),
            new("""[[{"member":"A","title":"Q","daysOut":0}], 0]""", "[]"),
        ],
        Hints = ["Two steps: decide which loans to keep, then turn each kept loan into its title.", "`Where` keeps the overdue loans and `Select` projects each to its `Title`."],
        ReferenceSolution = OverdueReference,
        PlainSolution = OverduePlain,
        PatternSlugs = [patternSlug],
    };
}

/// <summary>SQL drafts (spec §13.7) as a generator might return them, built around one small problem.</summary>
internal static class SqlDrafts
{
    public const string Schema = "CREATE TABLE Orders (\n    id int PRIMARY KEY,\n    customer nvarchar(40) NOT NULL,\n    amount int NOT NULL\n);";

    public const string Reference = "SELECT customer FROM Orders GROUP BY customer HAVING COUNT(*) > 1;";

    public const string Alternative = "SELECT DISTINCT o.customer FROM Orders o WHERE EXISTS (SELECT 1 FROM Orders p WHERE p.customer = o.customer AND p.id <> o.id);";

    /// <summary>Wrong for a customer with exactly two orders, which the first draft's hidden cases never have.</summary>
    public const string ThresholdQuery = "SELECT customer FROM Orders GROUP BY customer HAVING COUNT(*) > 2;";

    public static readonly PlausibleMistake ThresholdMistake = new(ThresholdQuery, "Needs three orders instead of two.");

    /// <summary>Wrong for any customer with a single order, so the hidden cases catch it.</summary>
    public static readonly PlausibleMistake SinglesMistake = new(
        "SELECT customer FROM Orders GROUP BY customer HAVING COUNT(*) >= 1;", "Counts a customer's only order as a repeat.");

    /// <summary>Wrong for any customer with three orders: it lists them once for each other order.</summary>
    public static readonly PlausibleMistake DuplicatesMistake = new(
        "SELECT o.customer FROM Orders o JOIN Orders p ON p.customer = o.customer AND p.id <> o.id;", "Lists a customer once for each pair of their orders.");

    /// <summary>One customer's <paramref name="count"/> orders, then optionally another's, ids counting up from 1.</summary>
    public static string Orders(string customer, int count, string? other = null, int otherCount = 0)
    {
        var rows = Enumerable.Range(1, count).Select(i => Row(i, customer)).ToList();
        if (other is not null)
        {
            rows.AddRange(Enumerable.Range(count + 1, otherCount).Select(i => Row(i, other)));
        }

        return "{\"Orders\": [" + string.Join(", ", rows) + "]}";
    }

    private static string Row(int id, string customer) => $"{{\"id\": {id}, \"customer\": \"{customer}\", \"amount\": {id * 10}}}";

    /// <summary>
    /// A draft whose hidden cases only have customers with one, three or more orders. Its second Plausible Mistake (needs
    /// three orders) passes every one of them, so verification must send it back.
    /// </summary>
    public static ProblemDraft RepeatCustomers(string patternSlug = "sql-aggregation") => new()
    {
        Title = "Repeat Customers",
        Slug = "repeat-customers",
        Difficulty = Difficulty.Easy,
        ExpectedMinutes = 5,
        StatementMarkdown = "A shop keeps its `Orders`. Return the `customer` of everyone who placed more than one order, once each, in any order.\n\n**Constraints**\n\n- `0 <= Orders rows <= 100`",
        Comparison = ComparisonMode.Unordered,
        Schema = Schema,
        VisibleTestCases =
        [
            new(Orders("Ann", 3, "Bo", 1), """[{"customer": "Ann"}]"""),
            new(Orders("Cy", 1), "[]"),
        ],
        HiddenTestCases =
        [
            new("""{"Orders": []}""", "[]"),
            new(Orders("Dee", 1), "[]"),
            new(Orders("Eve", 3, "Fay", 1), """[{"customer": "Eve"}]"""),
            new(Orders("Gus", 4), """[{"customer": "Gus"}]"""),
            new(Orders("Hal", 3, "Ivy", 3), """[{"customer": "Hal"}, {"customer": "Ivy"}]"""),
            new(Orders("Jo", 1, "Kai", 1), "[]"),
        ],
        Hints = ["Group the orders by customer.", "`HAVING` filters groups, after they are counted."],
        ReferenceSolution = Reference,
        AlternativeSolution = Alternative,
        PlausibleMistakes = [SinglesMistake, ThresholdMistake, DuplicatesMistake],
        SimilarLeetCodeUrl = "https://leetcode.com/problems/customers-who-bought-all-products/",
        PatternSlugs = [patternSlug],
    };

    /// <summary>The same draft after a repair: one more hidden case, a customer with exactly two orders, that the threshold mistake gets wrong.</summary>
    public static ProblemDraft RepeatCustomersRepaired(string patternSlug = "sql-aggregation")
    {
        var draft = RepeatCustomers(patternSlug);
        return draft with { HiddenTestCases = [.. draft.HiddenTestCases, new(Orders("Mo", 2, "Ned", 1), """[{"customer": "Mo"}]""")] };
    }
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
        // Like the app's router: SQL requests go to SQL Server, the rest to the harness (spec §13.3).
        Verifier = new ProblemVerifier(SqlJudge.CreateRouter(Runner));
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

    public DraftReviewService Review() => new(Problems, Drafts, Patterns, Verifier, Clock);

    public async Task<Pattern> PatternAsync(string slug) =>
        (await Patterns.ListAsync(TestContext.Current.CancellationToken)).Single(p => p.Slug == slug);

    public async ValueTask DisposeAsync()
    {
        Runner.Dispose();
        await Database.DisposeAsync();
    }
}
