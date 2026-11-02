using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Tests;

public sealed class ProblemTests
{
    private static ProblemSignature Signature(string returnType = "int", int? outputIndex = null, params (string Name, string Type)[] parameters) => new()
    {
        MethodName = "Solve",
        ReturnType = returnType,
        Parameters = parameters.Select(p => new SignatureParameter(p.Name, p.Type)).ToList(),
        OutputParameterIndex = outputIndex,
    };

    [Theory]
    [InlineData("int", true)]
    [InlineData("string", true)]
    [InlineData("int[]", true)]
    [InlineData("char[][]", true)]
    [InlineData("IList<int>", true)]
    [InlineData("IList<IList<string>>", true)]
    [InlineData("ListNode", true)]
    [InlineData("TreeNode", true)]
    [InlineData("int[][][]", false)]
    [InlineData("Dictionary<int,int>", false)]
    [InlineData("IList<IList<IList<int>>>", false)]
    [InlineData("float", false)]
    [InlineData("", false)]
    public void Supported_types(string type, bool supported) => Assert.Equal(supported, SignatureTypes.IsSupported(type));

    [Fact]
    public void A_void_method_must_name_the_argument_it_modifies()
    {
        Assert.NotEmpty(Signature("void", null, ("values", "int[]")).Validate());
        Assert.Empty(Signature("void", 0, ("values", "int[]")).Validate());
        Assert.NotEmpty(Signature("int", 0, ("values", "int[]")).Validate());
    }

    [Fact]
    public void Parameter_names_must_be_unique_identifiers()
    {
        Assert.NotEmpty(Signature("int", null, ("a", "int"), ("a", "int")).Validate());
        Assert.NotEmpty(Signature("int", null, ("1a", "int")).Validate());
    }

    [Fact]
    public void Signatures_with_equal_parts_are_equal()
    {
        Assert.Equal(Signature("int", null, ("x", "int")), Signature("int", null, ("x", "int")));
        Assert.NotEqual(Signature("int", null, ("x", "int")), Signature("int", null, ("y", "int")));
    }

    [Fact]
    public void An_algorithms_problem_has_no_answer_rules_or_plain_solution()
    {
        var problem = ValidProblem();
        problem.AnswerRules = AnswerRules.NoLoops;
        problem.PlainSolution = "loops";

        var errors = ProblemValidator.Validate(problem);

        Assert.Contains(errors, e => e.Contains("Answer Rules", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Plain Solution", StringComparison.Ordinal));
    }

    [Fact]
    public void A_fluency_problem_needs_rules_and_a_plain_solution_and_has_no_brute_force_or_large_cases()
    {
        var valid = ValidProblem();
        valid.AnswerRules = AnswerRules.NoLoops;
        valid.PlainSolution = "loops";
        Assert.Empty(ProblemValidator.Validate(valid, VerificationProfile.Fluency));

        var bare = ValidProblem();
        bare.BruteForceSolution = "slow";
        bare.TestCases.Add(new TestCase { Order = 9, GeneratorCode = "return [1];", ExpectedJson = "1", IsHidden = true, IsLarge = true });
        var errors = ProblemValidator.Validate(bare, VerificationProfile.Fluency);

        Assert.Contains(errors, e => e.Contains("at least one Answer Rule", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("needs a Plain Solution", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("no Brute Force", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("no large", StringComparison.Ordinal));
    }

    [Fact]
    public void A_fluency_problem_with_an_unknown_answer_rule_is_refused()
    {
        var problem = ValidProblem();
        problem.AnswerRules = AnswerRules.NoLoops | (AnswerRules)64;
        problem.PlainSolution = "loops";

        Assert.Contains(ProblemValidator.Validate(problem, VerificationProfile.Fluency), e => e.Contains("doesn't know", StringComparison.Ordinal));
        Assert.Contains(ProblemValidator.Validate(problem, (VerificationProfile)7), e => e.Contains("Unknown Verification Profile", StringComparison.Ordinal));
    }

    [Fact]
    public void A_clone_keeps_the_answer_rules_and_plain_solution()
    {
        var problem = ValidProblem();
        problem.AnswerRules = AnswerRules.NoLoops;
        problem.PlainSolution = "loops";

        var clone = problem.Clone();

        Assert.Equal((AnswerRules.NoLoops, "loops"), (clone.AnswerRules, clone.PlainSolution));
    }

    [Fact]
    public void Starter_code_declares_the_method_and_mentions_provided_types()
    {
        var code = StarterCode.For(Signature("ListNode", null, ("head", "ListNode"), ("k", "int")));

        Assert.Contains("public class Solution", code, StringComparison.Ordinal);
        Assert.Contains("public ListNode Solve(ListNode head, int k)", code, StringComparison.Ordinal);
        Assert.Contains("public class ListNode", code, StringComparison.Ordinal);
        Assert.DoesNotContain("TreeNode", code, StringComparison.Ordinal);
    }

    [Fact]
    public void A_complete_problem_is_valid()
    {
        Assert.Empty(ProblemValidator.Validate(ValidProblem()));
    }

    [Fact]
    public void A_problem_without_hidden_tests_or_patterns_is_invalid()
    {
        var problem = ValidProblem();
        problem.TestCases.RemoveAll(t => t.IsHidden);
        problem.Patterns.Clear();

        var errors = ProblemValidator.Validate(problem);

        Assert.Contains(errors, e => e.Contains("hidden", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Pattern", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(ProblemValidator.MaxExpectedMinutes + 1)]
    public void The_expected_time_must_be_sensible(int minutes)
    {
        var problem = ValidProblem();
        problem.ExpectedMinutes = minutes;

        Assert.Contains(ProblemValidator.Validate(problem), e => e.Contains("Expected Time", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(Difficulty.Easy, 15)]
    [InlineData(Difficulty.Medium, 25)]
    [InlineData(Difficulty.Hard, 40)]
    public void The_default_expected_time_follows_difficulty(Difficulty difficulty, int minutes)
    {
        Assert.Equal(minutes, Problem.DefaultExpectedMinutes(difficulty));
    }

    [Fact]
    public void A_test_case_needs_exactly_one_of_input_or_generator_and_generated_ones_are_hidden()
    {
        var problem = ValidProblem();
        problem.TestCases.Add(new TestCase { Order = 3, InputJson = "[1]", GeneratorCode = "return [1];", ExpectedJson = "1", IsHidden = true });
        problem.TestCases.Add(new TestCase { Order = 4, GeneratorCode = "return [1];", ExpectedJson = "1", IsHidden = false });

        var errors = ProblemValidator.Validate(problem);

        Assert.Contains(errors, e => e.Contains("exactly one", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("must be hidden", StringComparison.Ordinal));
    }

    [Fact]
    public void Inputs_must_have_one_value_per_parameter()
    {
        var problem = ValidProblem();
        problem.TestCases[0].InputJson = "[1, 2]";

        Assert.Contains(ProblemValidator.Validate(problem), e => e.Contains("array of 1", StringComparison.Ordinal));
    }

    [Fact]
    public void The_default_target_pattern_is_the_first_linked_pattern()
    {
        var problem = ValidProblem();
        problem.Patterns = [new ProblemPattern { PatternId = 9, Position = 1 }, new ProblemPattern { PatternId = 4, Position = 0 }];

        Assert.Equal(4, problem.DefaultTargetPatternId);
    }

    internal static Problem ValidProblem() => new()
    {
        Id = 1,
        Slug = "double-it",
        Title = "Double It",
        StatementMarkdown = "Return twice `x`.",
        ReferenceSolution = "public class Solution { public int Solve(int x) => x * 2; }",
        ExpectedMinutes = 20,
        TimeLimitMs = 1000,
        Status = ProblemStatus.Accepted,
        Signature = Signature("int", null, ("x", "int")),
        Patterns = [new ProblemPattern { PatternId = 7, Position = 0 }],
        Hints = [new Hint { Order = 1, Text = "Multiply." }],
        TestCases =
        [
            new TestCase { Order = 1, InputJson = "[2]", ExpectedJson = "4" },
            new TestCase { Order = 2, InputJson = "[5]", ExpectedJson = "10", IsHidden = true },
        ],
    };
}
