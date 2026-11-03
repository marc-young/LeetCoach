using System.Text.Json;
using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Tests;

/// <summary>
/// Sequence objects (spec §12.5) as data: their shape is checked when a Problem is stored, so a mistake is explained then
/// rather than as broken test data when it runs, and test feedback shows them as elements followed by limits.
/// </summary>
public sealed class SequenceInputsTests
{
    [Theory]
    [InlineData("IEnumerable<int>", true)]
    [InlineData("IEnumerable< Employee >", true)]
    [InlineData("IEnumerable<IEnumerable<int>>", true)]
    [InlineData("int[]", false)]
    [InlineData("IList<int>", false)]
    [InlineData("Dictionary<string, IEnumerable<int>>", false)]
    [InlineData("IEnumerable", false)]
    public void Only_a_top_level_IEnumerable_takes_a_sequence_object(string type, bool expected) =>
        Assert.Equal(expected, SequenceInputs.IsSequenceType(type));

    [Theory]
    [InlineData("""{"items": [1, 2]}""")]
    [InlineData("""{"items": [], "maxPasses": 0, "maxRead": 0}""")]
    [InlineData("""{"cycle": [1], "maxRead": 5, "maxPasses": 1, "deferred": true}""")]
    [InlineData("""{"items": [{"name": "Ann"}], "deferred": false}""")]
    public void A_well_formed_sequence_object_is_accepted(string json) =>
        Assert.Empty(Validate(json, returnsSequence: true));

    [Theory]
    [InlineData("""{"items": [1], "maxReads": 2}""", "no property \"maxReads\"")]
    [InlineData("""{"Items": [1]}""", "no property \"Items\"")]
    [InlineData("""{"cycle": [1]}""", "needs maxRead")]
    [InlineData("""{"cycle": [], "maxRead": 1}""", "at least one element")]
    [InlineData("""{"cycle": 3, "maxRead": 1}""", "cycle must be an array")]
    [InlineData("""{"items": {"a": 1}}""", "items must be an array")]
    [InlineData("""{"items": [1], "cycle": [1], "maxRead": 1}""", "exactly one of items and cycle")]
    [InlineData("""{"maxRead": 1}""", "exactly one of items and cycle")]
    [InlineData("""{"items": [1], "maxPasses": -1}""", "maxPasses must be a whole number")]
    [InlineData("""{"items": [1], "maxPasses": 1.5}""", "maxPasses must be a whole number")]
    [InlineData("""{"items": [1], "maxRead": "2"}""", "maxRead must be a whole number")]
    [InlineData("""{"items": [1], "maxRead": 99999999999}""", "maxRead must be a whole number")]
    [InlineData("""{"items": [1], "deferred": 1}""", "deferred must be true or false")]
    [InlineData("""{"items": [1], "items": [2]}""", "more than once")]
    public void A_malformed_sequence_object_is_explained(string json, string message) =>
        Assert.Contains(Validate(json, returnsSequence: true), e => e.Contains(message, StringComparison.Ordinal));

    [Fact]
    public void Deferred_needs_a_method_that_returns_a_sequence()
    {
        Assert.Contains(Validate("""{"items": [1], "deferred": true}""", returnsSequence: false), e => e.Contains("IEnumerable<T>", StringComparison.Ordinal));
        Assert.Empty(Validate("""{"items": [1], "deferred": false}""", returnsSequence: false));
    }

    [Theory]
    [InlineData("""{"cycle": [1, 2, 3], "maxRead": 10}""", "[1, 2, 3, …] repeating · read at most 10")]
    [InlineData("""{"items": [1,2,3]}""", "[1, 2, 3]")]
    [InlineData("""{"items": [], "maxPasses": 1, "deferred": true}""", "[] · enumerated at most once · deferred")]
    [InlineData("""{"items": ["a"], "maxPasses": 2, "maxRead": 0, "deferred": false}""", """["a"] · enumerated at most twice · read at most 0""")]
    [InlineData("""{"items": [1], "maxPasses": 3}""", "[1] · enumerated at most 3 times")]
    [InlineData("""{"items": [1], "maxPasses": 0}""", "[1] · never enumerated")]
    [InlineData("""{"maxRead": 1}""", """{"maxRead": 1}""")]
    [InlineData("""[1, 2]""", "[1, 2]")]
    public void A_sequence_object_is_shown_as_its_elements_then_its_limits(string json, string expected)
    {
        using var document = JsonDocument.Parse(json);
        Assert.Equal(expected, SequenceInputs.Describe(document.RootElement));
    }

    [Fact]
    public void Only_an_IEnumerable_parameters_object_is_described()
    {
        var signature = Signature("int", ("orders", "Order"), ("numbers", "IEnumerable<int>"));
        using var document = JsonDocument.Parse("""[{"items": [1]}, {"items": [1]}]""");
        var values = document.RootElement.EnumerateArray().ToList();

        Assert.Equal("""{"items": [1]}""", SequenceInputs.DescribeArgument(signature, 0, values[0]));
        Assert.Equal("[1]", SequenceInputs.DescribeArgument(signature, 1, values[1]));
        Assert.Equal("""{"items": [1]}""", SequenceInputs.DescribeArgument(signature, 5, values[1]));
    }

    [Fact]
    public void The_validator_checks_sequence_objects_in_test_cases_and_names_the_case_and_parameter()
    {
        var problem = ProblemTests.ValidProblem();
        problem.Signature = Signature("int", ("numbers", "IEnumerable<int>"));
        problem.ReferenceSolution = "public class Solution { public int Solve(IEnumerable<int> numbers) => numbers.Sum(); }";
        problem.TestCases =
        [
            new TestCase { Order = 1, InputJson = """[{"items": [2], "maxPasses": 1}]""", ExpectedJson = "2" },
            new TestCase { Order = 2, InputJson = """[{"cycle": [1]}]""", ExpectedJson = "1", IsHidden = true },
            new TestCase { Order = 3, InputJson = """[{"items": [1], "deferred": true}]""", ExpectedJson = "1", IsHidden = true },
        ];

        var errors = ProblemValidator.Validate(problem);

        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.StartsWith("Test Case 2, 'numbers': ", StringComparison.Ordinal) && e.Contains("needs maxRead", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("Test Case 3, 'numbers': ", StringComparison.Ordinal) && e.Contains("deferred", StringComparison.Ordinal));
    }

    [Fact]
    public void An_object_for_a_parameter_that_isnt_a_sequence_is_left_to_the_harness()
    {
        // It may be a Provided Type's record or a dictionary; the harness converts it against the real type.
        var problem = ProblemTests.ValidProblem();
        problem.Signature = Signature("int", ("counts", "Dictionary<string, int>"));
        problem.TestCases =
        [
            new TestCase { Order = 1, InputJson = """[{"items": 1}]""", ExpectedJson = "1" },
            new TestCase { Order = 2, InputJson = """[{"cycle": 2}]""", ExpectedJson = "2", IsHidden = true },
        ];

        Assert.Empty(ProblemValidator.Validate(problem));
    }

    [Fact]
    public void An_input_of_the_wrong_length_is_reported_once_without_looking_inside()
    {
        var problem = ProblemTests.ValidProblem();
        problem.Signature = Signature("int", ("numbers", "IEnumerable<int>"));
        problem.TestCases =
        [
            new TestCase { Order = 1, InputJson = """[{"cycle": []}, 1]""", ExpectedJson = "1" },
            new TestCase { Order = 2, InputJson = "{}", ExpectedJson = "2", IsHidden = true },
        ];

        var errors = ProblemValidator.Validate(problem);

        Assert.Equal(2, errors.Count);
        Assert.All(errors, e => Assert.Contains("must be a JSON array of 1 argument(s)", e, StringComparison.Ordinal));
    }

    private static IReadOnlyList<string> Validate(string json, bool returnsSequence)
    {
        using var document = JsonDocument.Parse(json);
        return SequenceInputs.Validate(document.RootElement, returnsSequence);
    }

    private static ProblemSignature Signature(string returnType, params (string Name, string Type)[] parameters) => new()
    {
        MethodName = "Solve",
        ReturnType = returnType,
        Parameters = parameters.Select(p => new SignatureParameter(p.Name, p.Type)).ToList(),
    };
}
