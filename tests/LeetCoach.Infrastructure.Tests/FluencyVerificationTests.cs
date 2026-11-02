using LeetCoach.Core.Generation;
using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Judging;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>
/// The Fluency Verification Profile (spec §12.3, ADR 0008) through the real judge: what it accepts, and each way a
/// Problem can fail it, with an explanation the author (or, later, the model) can act on.
/// </summary>
public sealed class FluencyVerificationTests : IDisposable
{
    private const string Linq = "public class Solution { public int[] Double(int[] values) => values.Select(v => v * 2).ToArray(); }";

    private const string Loop = """
        public class Solution
        {
            public int[] Double(int[] values)
            {
                var doubled = new int[values.Length];
                for (var i = 0; i < values.Length; i++)
                {
                    doubled[i] = values[i] * 2;
                }

                return doubled;
            }
        }
        """;

    private readonly ChildProcessCodeRunner _runner = Runner.Create();

    public void Dispose() => _runner.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<Verification> VerifyAsync(Problem problem) =>
        new ProblemVerifier(_runner).VerifyAsync(problem, VerificationProfile.Fluency, null, Token);

    [Fact]
    public async Task A_problem_whose_plain_solution_agrees_and_breaks_a_rule_verifies_with_a_flat_time_limit()
    {
        var problem = Doubling();
        problem.TimeLimitMs = 9000;

        var verification = await VerifyAsync(problem);

        Assert.True(verification.Problem is not null, string.Join(" ", verification.Errors));
        Assert.Equal(ProblemVerifier.MinTimeLimitMs, verification.Problem.TimeLimitMs);
        Assert.Equal(3, verification.Summary!.SmallCases);
        Assert.Equal(0, verification.Summary.LargeCases);
    }

    [Fact]
    public async Task A_plain_solution_that_keeps_the_rules_proves_nothing_and_is_refused()
    {
        var verification = await VerifyAsync(Doubling(plain: Linq));

        Assert.Null(verification.Problem);
        Assert.Contains("satisfies every Answer Rule", Assert.Single(verification.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reference_solution_that_breaks_its_own_rules_is_refused_with_the_line()
    {
        var verification = await VerifyAsync(Doubling(reference: Loop));

        Assert.Null(verification.Problem);
        Assert.Contains("breaks its own Answer Rules", verification.Errors[0], StringComparison.Ordinal);
        Assert.Contains("line 6", verification.Errors[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_plain_solution_that_disagrees_points_at_the_case()
    {
        var verification = await VerifyAsync(Doubling(plain: Loop.Replace("values[i] * 2", "values[i] + 2", StringComparison.Ordinal)));

        Assert.Null(verification.Problem);
        Assert.Contains(verification.Errors, e => e.StartsWith("The Plain Solution disagrees on Visible test case 1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_wrong_expected_output_is_caught_by_the_reference_solution()
    {
        var problem = Doubling();
        problem.TestCases[1].ExpectedJson = "[7]";

        var verification = await VerifyAsync(problem);

        Assert.Null(verification.Problem);
        Assert.Contains("Hidden test case 1", verification.Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_problem_without_rules_a_plain_solution_or_with_large_cases_is_refused_before_running_anything()
    {
        var noRules = Doubling();
        noRules.AnswerRules = AnswerRules.None;
        var noPlain = Doubling(plain: null);
        var large = Doubling();
        large.TestCases.Add(new TestCase { Order = 9, GeneratorCode = "return [new int[10]];", ExpectedJson = "[]", IsHidden = true, IsLarge = true });

        Assert.Contains("Answer Rule", Assert.Single((await VerifyAsync(noRules)).Errors), StringComparison.Ordinal);
        Assert.Contains("plainSolution", Assert.Single((await VerifyAsync(noPlain)).Errors), StringComparison.Ordinal);
        Assert.Contains("no large", Assert.Single((await VerifyAsync(large)).Errors), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_profile_is_refused_not_thrown()
    {
        var verification = await new ProblemVerifier(_runner).VerifyAsync(Doubling(), (VerificationProfile)42, null, Token);

        Assert.Null(verification.Problem);
        Assert.NotEmpty(verification.Errors);
    }

    private static Problem Doubling(string reference = Linq, string? plain = Loop) => new()
    {
        Slug = "doubling",
        Title = "Doubling",
        Difficulty = Difficulty.Easy,
        ExpectedMinutes = 5,
        StatementMarkdown = "Double every value.",
        Signature = new ProblemSignature
        {
            MethodName = "Double",
            ReturnType = "int[]",
            Parameters = [new SignatureParameter("values", "int[]")],
        },
        Comparison = ComparisonMode.Exact,
        ReferenceSolution = reference,
        PlainSolution = plain,
        AnswerRules = AnswerRules.NoLoops,
        TimeLimitMs = 2000,
        TestCases =
        [
            new TestCase { Order = 1, InputJson = "[[1,2]]", ExpectedJson = "[2,4]" },
            new TestCase { Order = 2, InputJson = "[[5]]", ExpectedJson = "[10]", IsHidden = true },
            new TestCase { Order = 3, InputJson = "[[]]", ExpectedJson = "[]", IsHidden = true },
        ],
    };
}
