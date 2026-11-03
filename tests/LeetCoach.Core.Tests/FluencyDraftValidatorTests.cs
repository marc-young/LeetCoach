using LeetCoach.Core.Generation;
using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Tests;

/// <summary>
/// Spec §12.7: a LINQ draft is checked by the Fluency profile's requirements (spec §12.3). It has Answer Rules, a Plain
/// Solution and maybe Provided Types and sequence objects, and no large cases, Brute Force or LeetCode link.
/// </summary>
public sealed class FluencyDraftValidatorTests
{
    private static readonly DateTime Now = new(2026, 11, 3, 9, 0, 0, DateTimeKind.Utc);

    private static readonly ProblemSet Linq = new()
    {
        Id = 2, Slug = "linq", Name = "LINQ", Verification = VerificationProfile.Fluency, EasyMinutes = 5, MediumMinutes = 10, HardMinutes = 20,
    };

    private static readonly Pattern Filtering = new() { Id = 20, Slug = "linq-filtering-projection", Name = "Filtering and projection", ProblemSetId = 2 };
    private static readonly Pattern Ordering = new() { Id = 21, Slug = "linq-ordering-partitioning", Name = "Ordering and partitioning", ProblemSetId = 2 };
    private static readonly Pattern[] Patterns = [Filtering, Ordering];

    private const string Reference = "public class Solution { public IEnumerable<string> Overdue(IEnumerable<Loan> loans, int limit) => loans.Where(l => l.DaysOut > limit).Select(l => l.Title); }";
    private const string Plain = "public class Solution { /* a loop */ }";

    private static ProblemDraft Good => new()
    {
        Title = "Overdue Shelf",
        Slug = "overdue-shelf",
        ExpectedMinutes = 6,
        StatementMarkdown = "Return the overdue titles. `loans` can be enumerated only once.",
        ProvidedTypes = "  public record Loan(string Member, string Title, int DaysOut);\r\n",
        Signature = new ProblemSignature
        {
            MethodName = "Overdue",
            ReturnType = "IEnumerable< string >",
            Parameters = [new SignatureParameter("loans", "IEnumerable<Loan>"), new SignatureParameter("limit", "int")],
        },
        AnswerRules = ["NoLoops", " querysyntax "],
        VisibleTestCases =
        [
            new("""[[{"member":"A","title":"X","daysOut":3}], 1]""", """["X"]"""),
            new("""[{"items":[{"member":"A","title":"X","daysOut":3}],"maxPasses":1}, 5]""", "[]"),
        ],
        HiddenTestCases = [new("[[], 0]", "[]"), new("[[], 1]", "[]"), new("[[], 2]", "[]"), new("[[], 3]", "[]"), new("[[], 4]", "[]"), new("[[], 5]", "[]")],
        Hints = ["One.", "Two."],
        ReferenceSolution = Reference,
        PlainSolution = Plain,
        PatternSlugs = ["linq-filtering-projection", "linq-ordering-partitioning", "two-pointers"],
    };

    private static GenerationRequest Request(Difficulty difficulty = Difficulty.Easy) => new(Filtering, difficulty, null, [], [Ordering], [], Linq);

    private static DraftValidator.Conversion Convert(ProblemDraft draft, Difficulty difficulty = Difficulty.Easy) =>
        DraftValidator.ToProblem(draft, Request(difficulty), Patterns, new HashSet<string>(), Now);

    [Fact]
    public void A_good_linq_draft_becomes_a_fluency_draft_problem()
    {
        var result = Convert(Good);

        var problem = Assert.IsType<Problem>(result.Problem, exactMatch: true);
        Assert.Empty(result.Errors);
        Assert.Equal(AnswerRules.NoLoops | AnswerRules.QuerySyntax, problem.AnswerRules);
        Assert.Equal(Plain, problem.PlainSolution);
        Assert.Equal("public record Loan(string Member, string Title, int DaysOut);", problem.ProvidedTypes);
        Assert.Equal("IEnumerable<string>", problem.Signature.ReturnType);
        Assert.Null(problem.BruteForceSolution);
        Assert.Null(problem.SimilarLeetCodeUrl);
        Assert.DoesNotContain(problem.TestCases, t => t.IsLarge);
        Assert.Equal(6, problem.ExpectedMinutes);
        Assert.Equal([Filtering.Id, Ordering.Id], problem.Patterns.OrderBy(p => p.Position).Select(p => p.PatternId));
        Assert.Empty(ProblemValidator.Validate(problem, VerificationProfile.Fluency));
    }

    [Fact]
    public void Algorithmic_fields_a_linq_draft_should_not_have_are_dropped_not_repaired()
    {
        var draft = Good with
        {
            LargeTestCaseGenerators = ["return [new Loan[0], 1];"],
            BruteForceSolution = "public class Solution { }",
            SimilarLeetCodeUrl = "https://leetcode.com/problems/two-sum/",
        };

        var problem = Convert(draft).Problem!;

        Assert.DoesNotContain(problem.TestCases, t => t.IsLarge || t.GeneratorCode is not null);
        Assert.Null(problem.BruteForceSolution);
        Assert.Null(problem.SimilarLeetCodeUrl);
    }

    [Theory]
    [InlineData(1, Difficulty.Easy, 5)]
    [InlineData(90, Difficulty.Medium, 10)]
    [InlineData(25, Difficulty.Hard, 25)]
    public void An_odd_expected_time_falls_back_to_the_problem_sets_default(int minutes, Difficulty difficulty, int expected) =>
        Assert.Equal(expected, Convert(Good with { ExpectedMinutes = minutes }, difficulty).Problem!.ExpectedMinutes);

    [Fact]
    public void An_algorithms_draft_still_ignores_fluency_fields()
    {
        var algorithms = new GenerationRequest(Filtering, Difficulty.Easy, null, [], [], [], ProblemSet.CreateAlgorithms());

        var result = DraftValidator.ToProblem(Good, algorithms, Patterns, new HashSet<string>(), Now);

        // Without Provided Types the record in the signature is unknown, and an Algorithms draft needs large cases.
        Assert.Null(result.Problem);
        Assert.Contains(result.Errors, e => e.Contains("Loan", StringComparison.Ordinal));
        Assert.Contains(result.Errors, e => e.Contains("`largeTestCaseGenerators`", StringComparison.Ordinal));
    }

    public static TheoryData<string, Func<ProblemDraft, ProblemDraft>> Mistakes => new()
    {
        { "`answerRules` is empty", d => d with { AnswerRules = [] } },
        { "“NoForLoops” isn't an Answer Rule. Choose from NoLoops, SingleExpression, QuerySyntax, MethodSyntax", d => d with { AnswerRules = ["NoForLoops"] } },
        { "both QuerySyntax and MethodSyntax", d => d with { AnswerRules = ["QuerySyntax", "MethodSyntax"] } },
        { "`plainSolution` is empty", d => d with { PlainSolution = " " } },
        { "`plainSolution` must define `public class Solution`", d => d with { PlainSolution = "class Plain { }" } },
        { "`plainSolution` must be a different solution", d => d with { PlainSolution = Reference } },
        { "`providedTypes`:", d => d with { ProvidedTypes = "public class Loan { }" } },
        { "`signature`: Parameter type 'IEnumerable<Loan>' is not supported", d => d with { ProvidedTypes = null } },
        { "'loans': ", d => d with { HiddenTestCases = [new("""[{"items":[],"maxReads":1}, 0]""", "[]"), .. d.HiddenTestCases.Skip(1)] } },
    };

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void A_mistake_is_explained_for_the_repair_prompt(string expected, Func<ProblemDraft, ProblemDraft> mistake)
    {
        var result = Convert(mistake(Good));

        Assert.Null(result.Problem);
        Assert.Contains(result.Errors, e => e.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void A_linq_draft_full_of_nulls_is_reported_not_thrown()
    {
        var empty = new ProblemDraft
        {
            Title = null!,
            StatementMarkdown = null!,
            ReferenceSolution = null!,
            PlainSolution = null!,
            ProvidedTypes = null,
            AnswerRules = [null!, " "],
            Signature = new ProblemSignature { MethodName = null!, ReturnType = null!, Parameters = [new SignatureParameter(null!, null!)] },
            VisibleTestCases = [null!],
            Hints = [null!],
            PatternSlugs = [null!],
        };

        var result = Convert(empty);

        Assert.Null(result.Problem);
        Assert.NotEmpty(result.Errors);
    }
}
