namespace LeetCoach.Core.Problems;

public sealed class Problem
{
    public int Id { get; set; }

    /// <summary>Stable, unique key used by the Catalogue file and in URLs.</summary>
    public required string Slug { get; set; }

    public required string Title { get; set; }

    public Difficulty Difficulty { get; set; }

    /// <summary>The Expected Time: roughly how long the Problem should take to solve, in minutes. Shown as a guide only.</summary>
    public int ExpectedMinutes { get; set; }

    public required string StatementMarkdown { get; set; }

    public required ProblemSignature Signature { get; set; }

    public ComparisonMode Comparison { get; set; }

    /// <summary>For <see cref="ComparisonMode.Checker"/>: a <c>public static class Checker</c> with a
    /// <c>public static bool Check(JsonElement input, JsonElement expected, JsonElement actual)</c> method.</summary>
    public string? CheckerCode { get; set; }

    public required string ReferenceSolution { get; set; }

    /// <summary>
    /// A correct but asymptotically slower solution. Verification checks that it agrees with the Reference Solution
    /// on every small Test Case and exceeds the Time Limit on a large one, so the large cases really separate the two.
    /// </summary>
    public string? BruteForceSolution { get; set; }

    /// <summary>For a Fluency Problem (spec §12.6): constraints on how the answer is written. None for an Algorithmic one.</summary>
    public AnswerRules AnswerRules { get; set; }

    /// <summary>
    /// For a Fluency Problem (spec §12.3): an obviously correct solution that ignores the Answer Rules. Verification checks
    /// that it passes every Test Case and breaks at least one Answer Rule, so the rules really constrain the answer.
    /// </summary>
    public string? PlainSolution { get; set; }

    /// <summary>
    /// C# source declaring the positional records the signature uses (spec §12.4), compiled with the user's code and shown
    /// above the stub. Null when the Problem has none.
    /// </summary>
    public string? ProvidedTypes { get; set; }

    /// <summary>
    /// For a SQL Problem (spec §13.4): the <c>CREATE TABLE</c> statements its queries run against. A Problem with a schema is
    /// answered with a query rather than a C# method, and its <see cref="Signature"/> is <see cref="ProblemSignature.SqlQuery"/>.
    /// </summary>
    public string? Schema { get; set; }

    /// <summary>
    /// For a Relational Problem (spec §13.2): a second correct query, written by a different method from the Reference
    /// Solution. Verification checks that it agrees with every Test Case. Never shown while practising.
    /// </summary>
    public string? AlternativeSolution { get; set; }

    /// <summary>
    /// For a Relational Problem (spec §13.2): realistic wrong queries, each of which must fail at least one hidden Test Case,
    /// proving the cases catch the bugs the Pattern is about. Never shown while practising.
    /// </summary>
    public List<PlausibleMistake> PlausibleMistakes { get; set; } = [];

    /// <summary>A SQL Problem: answered with one query against <see cref="Schema"/>'s tables.</summary>
    public bool IsSql => Schema is not null;

    public int TimeLimitMs { get; set; }

    public string? SimilarLeetCodeUrl { get; set; }

    public ProblemStatus Status { get; set; }

    public string? RejectionReason { get; set; }

    public ProblemSource Source { get; set; }

    public DateTime CreatedAt { get; set; }

    /// <summary>When a Draft was accepted or rejected.</summary>
    public DateTime? ReviewedAt { get; set; }

    public List<ProblemPattern> Patterns { get; set; } = [];

    public List<TestCase> TestCases { get; set; } = [];

    public List<Hint> Hints { get; set; } = [];

    /// <summary>
    /// The Expected Time for an Algorithms Problem that doesn't set its own, about what an interview would allow.
    /// Other Problem Sets have their own defaults (<see cref="ProblemSet.DefaultExpectedMinutes"/>).
    /// </summary>
    public static int DefaultExpectedMinutes(Difficulty difficulty) => difficulty switch
    {
        Difficulty.Easy => 15,
        Difficulty.Medium => 25,
        _ => 40,
    };

    /// <summary>The Pattern an Attempt targets when the Problem is opened outside the Daily Plan.</summary>
    public int? DefaultTargetPatternId =>
        Patterns.Count == 0 ? null : Patterns.MinBy(p => p.Position)!.PatternId;

    /// <summary>A deep copy, so a Problem can be edited or verified without changing the original.</summary>
    public Problem Clone() => new()
    {
        Id = Id,
        Slug = Slug,
        Title = Title,
        Difficulty = Difficulty,
        ExpectedMinutes = ExpectedMinutes,
        StatementMarkdown = StatementMarkdown,
        Signature = Signature,
        Comparison = Comparison,
        CheckerCode = CheckerCode,
        ReferenceSolution = ReferenceSolution,
        BruteForceSolution = BruteForceSolution,
        AnswerRules = AnswerRules,
        PlainSolution = PlainSolution,
        ProvidedTypes = ProvidedTypes,
        Schema = Schema,
        AlternativeSolution = AlternativeSolution,
        PlausibleMistakes = [.. PlausibleMistakes],
        TimeLimitMs = TimeLimitMs,
        SimilarLeetCodeUrl = SimilarLeetCodeUrl,
        Status = Status,
        RejectionReason = RejectionReason,
        Source = Source,
        CreatedAt = CreatedAt,
        ReviewedAt = ReviewedAt,
        Patterns = Patterns.Select(p => new ProblemPattern { ProblemId = p.ProblemId, PatternId = p.PatternId, Position = p.Position, Pattern = p.Pattern }).ToList(),
        TestCases = TestCases.Select(t => new TestCase
        {
            Id = t.Id,
            ProblemId = t.ProblemId,
            Order = t.Order,
            InputJson = t.InputJson,
            ExpectedJson = t.ExpectedJson,
            IsHidden = t.IsHidden,
            IsLarge = t.IsLarge,
            GeneratorCode = t.GeneratorCode,
        }).ToList(),
        Hints = Hints.Select(h => new Hint { Id = h.Id, ProblemId = h.ProblemId, Order = h.Order, Text = h.Text }).ToList(),
    };
}

/// <summary>Links a Problem to one of its Patterns. <see cref="Position"/> 0 is the first linked Pattern.</summary>
public sealed class ProblemPattern
{
    public int ProblemId { get; set; }

    public int PatternId { get; set; }

    public int Position { get; set; }

    public Pattern? Pattern { get; set; }
}

public sealed class TestCase
{
    public int Id { get; set; }

    public int ProblemId { get; set; }

    public int Order { get; set; }

    /// <summary>A JSON array with one element per parameter. Null when <see cref="GeneratorCode"/> builds the input.</summary>
    public string? InputJson { get; set; }

    public required string ExpectedJson { get; set; }

    public bool IsHidden { get; set; }

    public bool IsLarge { get; set; }

    /// <summary>The body of <c>static object?[] Generate(Random rng)</c>, returning one argument per parameter.</summary>
    public string? GeneratorCode { get; set; }
}

/// <summary>
/// A realistic wrong query stored with a SQL Problem (spec §13.2), and what is wrong with it, e.g. "an inner join drops the
/// customers with no orders". Immutable, so a Problem's copies can share it.
/// </summary>
public sealed record PlausibleMistake(string Query, string Description);

public sealed class Hint
{
    public int Id { get; set; }

    public int ProblemId { get; set; }

    /// <summary>1-based; Hints are revealed in this order.</summary>
    public int Order { get; set; }

    public required string Text { get; set; }
}
