using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Generation;

/// <summary>A small Test Case as the model writes it: both values are JSON text.</summary>
public sealed record DraftTestCase(string Input, string Expected);

/// <summary>
/// A Problem as drafted by <see cref="IProblemGenerator"/> (spec §8.2, step 1), before it is checked.
/// Nothing here is trusted: <see cref="DraftValidator"/> turns it into a <see cref="Problem"/> or explains what's wrong.
/// </summary>
public sealed record ProblemDraft
{
    public string Title { get; init; } = "";

    public string Slug { get; init; } = "";

    public Difficulty Difficulty { get; init; }

    public int ExpectedMinutes { get; init; }

    public string StatementMarkdown { get; init; } = "";

    public ProblemSignature? Signature { get; init; }

    public ComparisonMode Comparison { get; init; }

    public string? CheckerCode { get; init; }

    public IReadOnlyList<DraftTestCase> VisibleTestCases { get; init; } = [];

    public IReadOnlyList<DraftTestCase> HiddenTestCases { get; init; } = [];

    /// <summary>Bodies of <c>static object?[] Generate(Random rng)</c>, one per large Test Case.</summary>
    public IReadOnlyList<string> LargeTestCaseGenerators { get; init; } = [];

    public IReadOnlyList<string> Hints { get; init; } = [];

    public string ReferenceSolution { get; init; } = "";

    public string BruteForceSolution { get; init; } = "";

    public string? SimilarLeetCodeUrl { get; init; }

    /// <summary>Slugs of the Patterns the Problem practises, the requested one first.</summary>
    public IReadOnlyList<string> PatternSlugs { get; init; } = [];
}
