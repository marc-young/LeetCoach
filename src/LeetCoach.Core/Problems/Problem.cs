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

    public int TimeLimitMs { get; set; }

    public string? SimilarLeetCodeUrl { get; set; }

    public ProblemStatus Status { get; set; }

    public string? RejectionReason { get; set; }

    public ProblemSource Source { get; set; }

    public DateTime CreatedAt { get; set; }

    public List<ProblemPattern> Patterns { get; set; } = [];

    public List<TestCase> TestCases { get; set; } = [];

    public List<Hint> Hints { get; set; } = [];

    /// <summary>The Expected Time for a Problem that doesn't set its own, about what an interview would allow.</summary>
    public static int DefaultExpectedMinutes(Difficulty difficulty) => difficulty switch
    {
        Difficulty.Easy => 15,
        Difficulty.Medium => 25,
        _ => 40,
    };

    /// <summary>The Pattern an Attempt targets when the Problem is opened outside the Daily Plan.</summary>
    public int? DefaultTargetPatternId =>
        Patterns.Count == 0 ? null : Patterns.MinBy(p => p.Position)!.PatternId;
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

public sealed class Hint
{
    public int Id { get; set; }

    public int ProblemId { get; set; }

    /// <summary>1-based; Hints are revealed in this order.</summary>
    public int Order { get; set; }

    public required string Text { get; set; }
}
