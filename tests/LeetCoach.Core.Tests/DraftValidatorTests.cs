using LeetCoach.Core.Common;
using LeetCoach.Core.Generation;
using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Tests;

/// <summary>Spec §8.2, step 2: what a draft must get right, and the slips that are fixed without a repair.</summary>
public sealed class DraftValidatorTests
{
    private static readonly DateTime Now = new(2026, 10, 21, 9, 0, 0, DateTimeKind.Utc);

    private static readonly Pattern Window = new() { Id = 2, Slug = "sliding-window", Name = "Sliding window" };
    private static readonly Pattern Hashing = new() { Id = 3, Slug = "hash-map-counting", Name = "Hash map counting" };
    private static readonly Pattern Merged = new() { Id = 4, Slug = "old-hashing", Name = "Old hashing", MergedIntoId = 3 };
    private static readonly Pattern[] Patterns = [Window, Hashing, Merged];

    private static ProblemDraft Good => new()
    {
        Title = "  Steady Signal ",
        Slug = "Steady Signal!",
        Difficulty = Difficulty.Hard,
        ExpectedMinutes = 18,
        StatementMarkdown = "Return the longest run.",
        Signature = new ProblemSignature { MethodName = "LongestRun", ReturnType = "IList< int >", Parameters = [new SignatureParameter("values", "int [ ]")] },
        Comparison = ComparisonMode.Exact,
        CheckerCode = "public static class Checker { }",
        VisibleTestCases = [new("[[1,1]]", "[2]"), new("[ [ 2 ] ]", "[1]")],
        HiddenTestCases = [new("[[]]", "[]"), new("[[3]]", "[1]"), new("[[4,4]]", "[2]"), new("[[5,6]]", "[1]"), new("[[7,7,7]]", "[3]"), new("[[8,9,9]]", "[2]")],
        LargeTestCaseGenerators = ["return [new int[100]];"],
        Hints = ["One.", "Two."],
        ReferenceSolution = "public class Solution { /* fast */ }",
        BruteForceSolution = "public class Solution { /* slow */ }",
        SimilarLeetCodeUrl = "https://leetcode.com/problems/max-consecutive-ones/?tab=description",
        PatternSlugs = ["old-hashing", "made-up", "sliding-window"],
    };

    private static GenerationRequest Request(Difficulty difficulty = Difficulty.Easy) => new(Window, difficulty, null, [], [], []);

    [Fact]
    public void A_good_draft_becomes_a_generated_draft_problem()
    {
        var result = DraftValidator.ToProblem(Good, Request(), Patterns, new HashSet<string>(), Now);

        var problem = Assert.IsType<Problem>(result.Problem);
        Assert.Empty(result.Errors);
        Assert.Equal("Steady Signal", problem.Title);
        Assert.Equal("steady-signal", problem.Slug);
        Assert.Equal(ProblemStatus.Draft, problem.Status);
        Assert.Equal(ProblemSource.Generated, problem.Source);
        Assert.Equal(Now, problem.CreatedAt);
        Assert.Equal(Difficulty.Easy, problem.Difficulty);
        Assert.Equal("IList<int>", problem.Signature.ReturnType);
        Assert.Equal("int[]", problem.Signature.Parameters[0].Type);
        Assert.Null(problem.CheckerCode);

        // The requested Pattern first; a merged slug resolves to its target; unknown slugs are dropped.
        Assert.Equal([Window.Id, Hashing.Id], problem.Patterns.OrderBy(p => p.Position).Select(p => p.PatternId));

        // Visible, then hidden, then the large case awaiting its computed output.
        Assert.Equal(Enumerable.Range(1, 9), problem.TestCases.Select(t => t.Order));
        Assert.Equal("[[2]]", problem.TestCases[1].InputJson);
        Assert.Equal(2, problem.TestCases.Count(t => !t.IsHidden));
        var large = problem.TestCases[^1];
        Assert.True(large is { IsLarge: true, IsHidden: true, InputJson: null });
        Assert.Equal(DraftValidator.PendingExpectedJson, large.ExpectedJson);
        Assert.Equal("https://leetcode.com/problems/max-consecutive-ones/", problem.SimilarLeetCodeUrl);
        Assert.Equal(DraftValidator.VerificationTimeLimitMs, problem.TimeLimitMs);
    }

    [Fact]
    public void A_taken_slug_is_numbered_and_an_odd_expected_time_falls_back_to_the_default()
    {
        var result = DraftValidator.ToProblem(Good with { ExpectedMinutes = 900 }, Request(Difficulty.Medium), Patterns, new HashSet<string> { "steady-signal", "steady-signal-2" }, Now);

        Assert.Equal("steady-signal-3", result.Problem!.Slug);
        Assert.Equal(Problem.DefaultExpectedMinutes(Difficulty.Medium), result.Problem.ExpectedMinutes);
    }

    [Fact]
    public void Windows_line_endings_become_plain_newlines_so_an_export_round_trips()
    {
        var draft = Good with { StatementMarkdown = "Line one.\r\nLine two.", ReferenceSolution = "public class Solution\r\n{\r\n}\r\n" };

        var problem = DraftValidator.ToProblem(draft, Request(), Patterns, new HashSet<string>(), Now).Problem!;

        Assert.Equal("Line one.\nLine two.", problem.StatementMarkdown);
        Assert.Equal("public class Solution\n{\n}", problem.ReferenceSolution);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("http://leetcode.com/problems/two-sum/")]
    [InlineData("https://evil.example/problems/two-sum/")]
    [InlineData("https://leetcode.com/contest/")]
    [InlineData("not a url")]
    public void Only_https_leetcode_problem_links_are_kept(string url) => Assert.Null(DraftValidator.SafeLeetCodeUrl(url));

    public static TheoryData<string, Func<ProblemDraft, ProblemDraft>> Mistakes => new()
    {
        { "`title` is empty", d => d with { Title = " " } },
        { "`signature` is missing", d => d with { Signature = null } },
        { "Parameter type 'HashSet<int>' is not supported", d => d with { Signature = d.Signature! with { Parameters = [new SignatureParameter("values", "HashSet<int>")] } } },
        { "`visibleTestCases` has 1 item(s)", d => d with { VisibleTestCases = [d.VisibleTestCases[0]] } },
        { "`hiddenTestCases` has 2 item(s)", d => d with { HiddenTestCases = [.. d.HiddenTestCases.Take(2)] } },
        { "`largeTestCaseGenerators` has 0 item(s)", d => d with { LargeTestCaseGenerators = [] } },
        { "`hints` has 4 item(s)", d => d with { Hints = ["a", "b", "c", "d"] } },
        { "Visible test case 1: `input` isn't valid JSON", d => d with { VisibleTestCases = [new("[[1,1]", "[2]"), d.VisibleTestCases[1]] } },
        { "Hidden test case 2: `input` must be a JSON array with exactly 1 element(s)", d => d with { HiddenTestCases = [d.HiddenTestCases[0], new("[[3], 4]", "[1]"), .. d.HiddenTestCases.Skip(2)] } },
        { "Hidden test case 1: `expected` isn't valid JSON", d => d with { HiddenTestCases = [new("[[]]", "nope"), .. d.HiddenTestCases.Skip(1)] } },
        { "Hidden test case 6 has the same input as Visible test case 1", d => d with { HiddenTestCases = [.. d.HiddenTestCases.Take(5), new("[[1, 1]]", "[2]")] } },
        { "Large test case generator 1 must be a method body", d => d with { LargeTestCaseGenerators = ["var x = 1;"] } },
        { "`referenceSolution` must define `public class Solution`", d => d with { ReferenceSolution = "class Answer { }" } },
        { "`bruteForceSolution` is empty", d => d with { BruteForceSolution = "" } },
        { "must be a different, slower approach", d => d with { BruteForceSolution = d.ReferenceSolution } },
        { "`comparison` is Checker, so `checkerCode` must define", d => d with { Comparison = ComparisonMode.Checker, CheckerCode = null } },
    };

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void A_mistake_is_explained_for_the_repair_prompt(string expected, Func<ProblemDraft, ProblemDraft> mistake)
    {
        var result = DraftValidator.ToProblem(mistake(Good), Request(), Patterns, new HashSet<string>(), Now);

        Assert.Null(result.Problem);
        Assert.Contains(result.Errors, e => e.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void A_draft_full_of_nulls_is_reported_not_thrown()
    {
        var empty = new ProblemDraft
        {
            Title = null!,
            StatementMarkdown = null!,
            ReferenceSolution = null!,
            BruteForceSolution = null!,
            Signature = new ProblemSignature { MethodName = null!, ReturnType = null!, Parameters = [new SignatureParameter(null!, null!)] },
            VisibleTestCases = [null!, new(null!, null!)],
            LargeTestCaseGenerators = [null!],
            Hints = [null!, null!],
            PatternSlugs = [null!],
        };

        var result = DraftValidator.ToProblem(empty, Request(), Patterns, new HashSet<string>(), Now);

        Assert.Null(result.Problem);
        Assert.NotEmpty(result.Errors);
    }

    [Theory]
    [InlineData("Two Sum", "two-sum")]
    [InlineData("  ¿Qué pasa? -- Hard!! ", "qu-pasa-hard")]
    [InlineData("!!!", "fallback")]
    public void Slugs_are_lowercase_words_joined_by_hyphens(string text, string slug) => Assert.Equal(slug, Slugs.From(text, "fallback"));
}
