using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Judging;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>
/// Sequence objects (spec §12.5) through the real judge: each check (<c>maxPasses</c>, <c>maxRead</c> with <c>items</c> and
/// with <c>cycle</c>, and <c>deferred</c>) fails a solution that breaks it and passes one that doesn't. A violation is a
/// Sequence Misuse wherever it happens (inside the method, while its lazy result is read, on another thread, or in a
/// solution that catches it), and an endless sequence never needs the Time Limit to stop an eager solution.
/// </summary>
public sealed class SequenceCheckTests : IDisposable
{
    private const string Ints = "IEnumerable<int>";

    private readonly ChildProcessCodeRunner _runner = Runner.Create();

    public void Dispose() => _runner.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Max_passes_refuses_a_second_enumeration_and_marks_its_line()
    {
        const string code = """
            public class Solution
            {
                public int Solve(IEnumerable<int> numbers)
                {
                    var count = numbers.Count();
                    return count == 0 ? 0 : numbers.Sum() / count;
                }
            }
            """;

        var result = await RunAsync("int", Ints, code, ("""[{"items": [2, 4, 6], "maxPasses": 1}]""", "4"));

        var failure = AssertMisuse(result, "'numbers' was enumerated twice; at most once is allowed.");
        Assert.Equal(6, failure.Error!.Line);
        Assert.Null(failure.ActualDisplay);
    }

    [Fact]
    public async Task Max_passes_accepts_a_single_enumeration()
    {
        const string code = """
            public class Solution
            {
                public int Solve(IEnumerable<int> numbers) =>
                    numbers.Aggregate((Sum: 0, Count: 0), (s, n) => (s.Sum + n, s.Count + 1), s => s.Count == 0 ? 0 : s.Sum / s.Count);
            }
            """;

        AssertAllPassed(await RunAsync("int", Ints, code, ("""[{"items": [2, 4, 6], "maxPasses": 1}]""", "4"), ("""[{"items": [], "maxPasses": 1}]""", "0")));
    }

    [Fact]
    public async Task Max_passes_of_zero_refuses_any_enumeration()
    {
        const string code = """
            public class Solution
            {
                public int Solve(int limit, IEnumerable<int> numbers) => limit <= 0 ? 0 : numbers.Take(limit).Sum();
            }
            """;

        var result = await RunAsync(
            "int", [("limit", "int"), ("numbers", Ints)], code,
            ("""[0, {"items": [1, 2], "maxPasses": 0}]""", "0"),
            ("""[1, {"items": [1, 2], "maxPasses": 0}]""", "1"));

        Assert.Equal(CaseVerdict.Passed, result.Cases[0].Verdict);
        Assert.Equal(CaseVerdict.SequenceMisuse, result.Cases[1].Verdict);
        Assert.Contains("doesn't allow it to be enumerated at all", result.Cases[1].Error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Max_read_with_items_refuses_reading_past_the_answer()
    {
        const string code = """
            public class Solution
            {
                public int Solve(IEnumerable<int> numbers) => numbers.ToList().First(n => n > 2);
            }
            """;

        var result = await RunAsync("int", Ints, code, ("""[{"items": [1, 3, 5, 7], "maxRead": 2}]""", "3"));

        AssertMisuse(result, "'numbers' was read past its first 2 elements; at most 2 may be read.");
    }

    [Fact]
    public async Task Max_read_with_items_accepts_stopping_at_the_answer()
    {
        const string code = """
            public class Solution
            {
                public int Solve(IEnumerable<int> numbers) => numbers.First(n => n > 2);
            }
            """;

        AssertAllPassed(await RunAsync("int", Ints, code, ("""[{"items": [1, 3, 5, 7], "maxRead": 2}]""", "3")));
    }

    [Fact]
    public async Task Max_read_with_a_cycle_stops_an_eager_solution_at_once_instead_of_at_the_time_limit()
    {
        const string code = """
            public class Solution
            {
                public int Solve(IEnumerable<int> numbers) => numbers.OrderBy(n => n).First(n => n > 2);
            }
            """;

        var result = await RunAsync("int", Ints, code, ("""[{"cycle": [1, 3], "maxRead": 2}]""", "3"));

        var failure = AssertMisuse(result, "'numbers' was read past its first 2 elements");
        Assert.True(failure.ElapsedMs < 1000, $"took {failure.ElapsedMs} ms");
    }

    [Fact]
    public async Task Max_read_with_a_cycle_accepts_a_solution_that_stops_early()
    {
        const string code = """
            public class Solution
            {
                public int Solve(IEnumerable<int> numbers) => numbers.First(n => n > 2);
            }
            """;

        AssertAllPassed(await RunAsync("int", Ints, code, ("""[{"cycle": [1, 3], "maxRead": 2}]""", "3"), ("""[{"cycle": [5], "maxRead": 1, "maxPasses": 1}]""", "5")));
    }

    [Fact]
    public async Task Deferred_refuses_a_result_built_before_the_method_returns()
    {
        const string code = """
            public class Solution
            {
                public IEnumerable<int> Solve(IEnumerable<int> numbers)
                {
                    return numbers.Where(n => n % 2 == 0).ToList();
                }
            }
            """;

        var result = await RunAsync(Ints, Ints, code, ("""[{"items": [1, 2, 3, 4], "deferred": true}]""", "[2, 4]"));

        var failure = AssertMisuse(result, "'numbers' was read before the result was enumerated, so the query isn't deferred.");
        Assert.Equal(5, failure.Error!.Line);
    }

    [Fact]
    public async Task Deferred_catches_an_eager_read_of_an_empty_sequence()
    {
        // ToList finds no elements, but it still asked for one, so it would read a non-empty sequence too.
        const string code = """
            public class Solution
            {
                public IEnumerable<int> Solve(IEnumerable<int> numbers) => numbers.ToList();
            }
            """;

        AssertMisuse(await RunAsync(Ints, Ints, code, ("""[{"items": [], "deferred": true}]""", "[]")), "isn't deferred");
    }

    [Fact]
    public async Task Deferred_accepts_a_lazy_query_and_an_iterator_method()
    {
        const string query = """
            public class Solution
            {
                public IEnumerable<int> Solve(IEnumerable<int> numbers) => numbers.Where(n => n % 2 == 0).Select(n => n * 10);
            }
            """;
        const string iterator = """
            public class Solution
            {
                public IEnumerable<int> Solve(IEnumerable<int> numbers)
                {
                    foreach (var n in numbers)
                    {
                        if (n % 2 == 0)
                        {
                            yield return n * 10;
                        }
                    }
                }
            }
            """;
        (string, string)[] cases =
        [
            ("""[{"items": [1, 2, 3, 4], "deferred": true, "maxPasses": 1}]""", "[20, 40]"),
            ("""[{"items": [], "deferred": true}]""", "[]"),
        ];

        AssertAllPassed(await RunAsync(Ints, Ints, query, cases));
        AssertAllPassed(await RunAsync(Ints, Ints, iterator, cases));
    }

    [Fact]
    public async Task A_lazy_result_that_reads_an_endless_input_too_far_is_misuse_not_a_timeout()
    {
        // The method returns at once; the harness enumerates the result, which reads the cycle until maxRead stops it.
        const string code = """
            public class Solution
            {
                public IEnumerable<int> Solve(IEnumerable<int> numbers) => numbers.Where(n => n > 100);
            }
            """;

        var result = await RunAsync(Ints, Ints, code, ("""[{"cycle": [1, 2, 3], "maxRead": 50, "deferred": true}]""", "[]"));

        var failure = AssertMisuse(result, "read past its first 50 elements");
        Assert.True(failure.ElapsedMs < 1000, $"took {failure.ElapsedMs} ms");
    }

    [Fact]
    public async Task A_solution_that_catches_the_misuse_still_fails_even_with_the_right_answer()
    {
        const string code = """
            public class Solution
            {
                public int Solve(IEnumerable<int> numbers)
                {
                    try
                    {
                        return numbers.ToList().First();
                    }
                    catch (InvalidOperationException)
                    {
                        return 1;
                    }
                }
            }
            """;

        AssertMisuse(await RunAsync("int", Ints, code, ("""[{"cycle": [1], "maxRead": 1}]""", "1")), "read past its first element");
    }

    [Fact]
    public async Task A_solution_that_catches_the_misuse_and_spins_is_reported_as_misuse_not_a_timeout()
    {
        const string code = """
            public class Solution
            {
                public int Solve(IEnumerable<int> numbers)
                {
                    try
                    {
                        numbers.Count();
                        numbers.Count();
                    }
                    catch (InvalidOperationException)
                    {
                    }

                    while (true)
                    {
                    }
                }
            }
            """;

        var result = await _runner.RunAsync(Request("int", [("numbers", Ints)], code, [("""[{"items": [1], "maxPasses": 1}]""", "1")]) with { TimeLimitMs = 500 }, Token);

        AssertMisuse(result, "enumerated twice");
    }

    [Fact]
    public async Task Misuse_on_a_thread_the_solution_started_is_still_reported_as_misuse()
    {
        const string code = """
            using System.Threading;

            public class Solution
            {
                public int Solve(IEnumerable<int> numbers)
                {
                    var worker = new Thread(() => numbers.Count());
                    worker.Start();
                    worker.Join();
                    return 0;
                }
            }
            """;

        AssertMisuse(await RunAsync("int", Ints, code, ("""[{"items": [1, 2], "maxPasses": 0}]""", "0")), "enumerated");
    }

    [Fact]
    public async Task Misuse_inside_plinq_is_reported_as_misuse()
    {
        const string code = """
            public class Solution
            {
                public int Solve(IEnumerable<int> numbers) => numbers.AsParallel().Sum() + numbers.AsParallel().Sum();
            }
            """;

        AssertMisuse(await RunAsync("int", Ints, code, ("""[{"items": [1, 2], "maxPasses": 1}]""", "6")), "enumerated twice");
    }

    [Fact]
    public async Task The_sequence_hides_its_count_so_Count_really_enumerates()
    {
        // A List<T> would let Count() and ElementAt answer without enumerating; the instrumented sequence mustn't.
        const string code = """
            public class Solution
            {
                public int Solve(IEnumerable<int> numbers) => numbers is ICollection<int> ? -1 : numbers.ElementAt(1) + numbers.Count();
            }
            """;

        AssertMisuse(await RunAsync("int", Ints, code, ("""[{"items": [5, 6, 7], "maxPasses": 1}]""", "9")), "enumerated twice");
        AssertAllPassed(await RunAsync("int", Ints, code, ("""[{"items": [5, 6, 7]}]""", "9")));
    }

    [Fact]
    public async Task A_plain_array_is_an_ordinary_sequence_with_nothing_checked()
    {
        const string code = """
            public class Solution
            {
                public IEnumerable<int> Solve(IEnumerable<int> numbers) => numbers.Count() > 1 ? numbers.Skip(1).ToList() : numbers;
            }
            """;

        AssertAllPassed(await RunAsync(Ints, Ints, code, ("[[1, 2, 3]]", "[2, 3]"), ("[[]]", "[]")));
    }

    [Fact]
    public async Task Sequences_of_provided_types_and_several_sequence_parameters_are_checked_independently()
    {
        const string types = "public record Order(string Customer, decimal Total);";
        const string code = """
            public class Solution
            {
                public IEnumerable<string> Solve(IEnumerable<Order> orders, IEnumerable<string> vip) =>
                    orders.Where(o => vip.Contains(o.Customer)).Select(o => o.Customer + ":" + o.Total.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            """;

        var result = await _runner.RunAsync(
            Request(
                "IEnumerable<string>", [("orders", "IEnumerable<Order>"), ("vip", "IEnumerable<string>")], code,
                [
                    ("""[{"items": [{"customer": "ann", "total": 5.50}, {"customer": "bo", "total": 2}], "deferred": true, "maxPasses": 1}, ["ann"]]""", """["ann:5.50"]"""),
                    ("""[{"items": [{"customer": "ann", "total": 1}, {"customer": "bo", "total": 2}], "maxPasses": 1}, {"items": ["ann"], "maxPasses": 1}]""", """["ann:1"]"""),
                ],
                types),
            Token);

        Assert.Equal(CaseVerdict.Passed, result.Cases[0].Verdict);

        // vip.Contains runs once per order, so the second case enumerates vip twice.
        var failure = Assert.Single(result.Cases, c => c.IsFailure);
        Assert.Equal(CaseVerdict.SequenceMisuse, failure.Verdict);
        Assert.Contains("'vip' was enumerated twice", failure.Error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Test_feedback_shows_a_sequence_objects_elements_and_limits()
    {
        const string code = "public class Solution { public int Solve(IEnumerable<int> numbers) => numbers.First(); }";

        var result = await RunAsync(
            "int", Ints, code,
            ("""[{"cycle": [1, 2, 3], "maxRead": 10}]""", "9"),
            ("""[{"items": [4], "maxPasses": 1, "maxRead": 1}]""", "9"));

        Assert.Equal("numbers = [1, 2, 3, …] repeating · read at most 10", result.Cases[0].InputDisplay);
        Assert.Equal("numbers = [4] · enumerated at most once · read at most 1", result.Cases[1].InputDisplay);
        Assert.All(result.Cases, c => Assert.Equal(CaseVerdict.WrongAnswer, c.Verdict));
    }

    [Theory]
    [InlineData("""[{"items": [1], "maxReads": 2}]""", "no property \"maxReads\"")]
    [InlineData("""[{"cycle": [1]}]""", "needs maxRead")]
    [InlineData("""[{"cycle": [], "maxRead": 3}]""", "at least one element")]
    [InlineData("""[{"items": [1], "cycle": [1], "maxRead": 3}]""", "exactly one of items and cycle")]
    [InlineData("""[{"maxPasses": 1}]""", "exactly one of items and cycle")]
    [InlineData("""[{"items": [1], "maxPasses": -1}]""", "maxPasses: expected a whole number")]
    [InlineData("""[{"items": [1], "maxRead": 1.5}]""", "maxRead: expected a whole number")]
    [InlineData("""[{"items": [1], "deferred": "yes"}]""", "deferred: expected true or false")]
    [InlineData("""[{"items": "123"}]""", "items: expected an array")]
    [InlineData("""[{"items": ["one"]}]""", "expected an int")]
    [InlineData("""[{"items": [1], "items": [2]}]""", "more than once")]
    public async Task A_bad_sequence_object_is_reported_against_its_case(string input, string message)
    {
        const string code = "public class Solution { public int Solve(IEnumerable<int> numbers) => numbers.Sum(); }";

        var result = await RunAsync("int", Ints, code, (input, "0"));

        var failure = Assert.Single(result.Cases);
        Assert.Equal(CaseVerdict.RuntimeError, failure.Verdict);
        Assert.Equal("InvalidTestData", failure.Error!.Type);
        Assert.Contains(message, failure.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sequence_object_is_only_for_an_IEnumerable_parameter()
    {
        const string code = "public class Solution { public int Solve(int[] numbers) => numbers.Sum(); }";

        var result = await RunAsync("int", [("numbers", "int[]")], code, ("""[{"items": [1]}]""", "1"));

        Assert.Contains("expected an array", Assert.Single(result.Cases).Error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_custom_input_can_use_a_sequence_object()
    {
        const string code = "public class Solution { public int Solve(IEnumerable<int> numbers) => numbers.Count() + numbers.Count(); }";
        var request = Request("int", [("numbers", Ints)], code, []) with
        {
            Cases = [RunCase.Custom("Custom 1", """[{"items": [1, 2], "maxPasses": 1}]"""), RunCase.Custom("Custom 2", "[[1, 2]]")],
        };

        var result = await _runner.RunAsync(request, Token);

        Assert.Equal(CaseVerdict.SequenceMisuse, result.Cases[0].Verdict);
        Assert.Equal(CaseVerdict.Executed, result.Cases[1].Verdict);
        Assert.Equal("4", result.Cases[1].ActualJson);
    }

    [Fact]
    public async Task A_generic_method_is_explained_rather_than_failing_inside_the_judge()
    {
        const string code = "public class Solution { public int Solve<T>(IEnumerable<T> numbers) => numbers.Count(); }";

        var result = await RunAsync("int", Ints, code, ("""[{"items": [1]}]""", "1"));

        Assert.Equal(RunStatus.InternalError, result.Status);
        Assert.Contains("must not be generic", result.InternalError, StringComparison.Ordinal);
    }

    private Task<RunResult> RunAsync(string returnType, string parameterType, string code, params (string Input, string Expected)[] cases) =>
        RunAsync(returnType, [("numbers", parameterType)], code, cases);

    private Task<RunResult> RunAsync(string returnType, (string Name, string Type)[] parameters, string code, params (string Input, string Expected)[] cases) =>
        _runner.RunAsync(Request(returnType, parameters, code, cases), Token);

    private static RunRequest Request(string returnType, (string Name, string Type)[] parameters, string code, (string Input, string Expected)[] cases, string? providedTypes = null)
    {
        var signature = new ProblemSignature
        {
            MethodName = "Solve",
            ReturnType = returnType,
            Parameters = parameters.Select(p => new SignatureParameter(p.Name, p.Type)).ToList(),
        };
        Assert.Empty(signature.Validate(ProvidedTypes.Parse(providedTypes).Names));

        return new RunRequest(
            signature,
            ComparisonMode.Exact,
            null,
            2000,
            code,
            cases.Select((c, i) => new RunCase($"Case {i + 1}", c.Input, null, c.Expected, IsHidden: false, IsCustom: false)).ToList(),
            RunMode.Run,
            ProvidedTypes: providedTypes);
    }

    private static CaseResult AssertMisuse(RunResult result, string message)
    {
        Assert.Equal(RunStatus.Completed, result.Status);
        var failure = Assert.Single(result.Cases);
        Assert.True(
            failure.Verdict == CaseVerdict.SequenceMisuse,
            $"{failure.Verdict}: {failure.Error?.Type} {failure.Error?.Message} {failure.Message} actual={failure.ActualDisplay}");
        Assert.Equal("SequenceMisuse", failure.Error!.Type);
        Assert.Contains(message, failure.Error.Message, StringComparison.Ordinal);
        Assert.True(failure.IsFailure);
        return failure;
    }

    private static void AssertAllPassed(RunResult result) =>
        Assert.True(
            result.AllPassed,
            $"{result.Status} {result.InternalError} {string.Join("; ", result.Diagnostics.Select(d => $"{d.Line}: {d.Message}"))} "
            + string.Join("; ", result.Cases.Where(c => c.IsFailure).Select(c => $"{c.Label} {c.Verdict} expected={c.ExpectedDisplay} actual={c.ActualDisplay} {c.Error?.Message} {c.Message}")));
}
