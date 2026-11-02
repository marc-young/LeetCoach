using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Judging;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>
/// The types slice 2 adds (spec §12.4) through the real judge: <c>decimal</c>, <c>Dictionary&lt;K, V&gt;</c>, Provided Types
/// and <c>IEnumerable&lt;T&gt;</c> each round-trip from a Test Case's JSON to the solution and back. Bad data is reported
/// against its case, and a lazy result is read under the Time Limit, so neither can hang or crash the judge.
/// </summary>
public sealed class DomainTypeTests : IDisposable
{
    private const string Staff = "public record Employee(string Name, string Department, decimal Salary, int? Grade);";

    private readonly ChildProcessCodeRunner _runner = Runner.Create();

    public void Dispose() => _runner.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Decimal_arguments_and_results_are_exact()
    {
        // With double, 0.1 + 0.2 is 0.30000000000000004, which wouldn't equal 0.3.
        var result = await RunAsync(
            "decimal", [("values", "decimal[]")], null,
            "public class Solution { public decimal Solve(decimal[] values) => values.Sum(); }",
            ("[[0.1, 0.2]]", "0.3"), ("[[150, 0.00]]", "150.00"), ("[[]]", "0"), ("[[79228162514264337593543950335]]", "79228162514264337593543950335"));

        AssertAllPassed(result);
        Assert.Equal(["0.3", "150.00", "0", "79228162514264337593543950335"], result.Cases.Select(c => c.ActualJson));
    }

    [Theory]
    [InlineData("[[\"1.5\"]]", "decimal number")]
    [InlineData("[[1e400]]", "decimal number")]
    [InlineData("[[true]]", "decimal number")]
    public async Task A_value_that_isnt_a_decimal_is_reported_against_its_case(string input, string message)
    {
        var result = await RunAsync(
            "decimal", [("values", "decimal[]")], null,
            "public class Solution { public decimal Solve(decimal[] values) => values.Sum(); }",
            (input, "0"));

        AssertRefusedInput(result, message);
    }

    [Fact]
    public async Task Dictionaries_round_trip_with_every_key_type()
    {
        const string code = """
            public class Solution
            {
                public Dictionary<char, int> Solve(Dictionary<string, int> byName, Dictionary<int, string> byId, Dictionary<long, decimal> totals) =>
                    byName.Keys.Concat(byId.Values).Concat(totals.Keys.Select(k => k.ToString()))
                        .CountBy(text => text[0])
                        .ToDictionary(p => p.Key, p => p.Value);
            }
            """;

        var result = await RunAsync(
            "Dictionary<char, int>", [("byName", "Dictionary<string, int>"), ("byId", "Dictionary<int, string>"), ("totals", "Dictionary<long, decimal>")], null, code,
            ("""[{"ann": 1, "bo": 2}, {"-3": "amy", "7": "zed"}, {"9000000000": 1.5}]""", """{"b": 1, "a": 2, "z": 1, "9": 1}"""),
            ("[{}, {}, {}]", "{}"));

        AssertAllPassed(result);
    }

    [Theory]
    [InlineData("""[{"x": 1}]""", "Dictionary<int, int>", "isn't a whole number")]
    [InlineData("""[{"99999999999": 1}]""", "Dictionary<int, int>", "isn't a whole number")]
    [InlineData("""[{" 1": 1}]""", "Dictionary<int, int>", "isn't a whole number")]
    [InlineData("""[{"ab": 1}]""", "Dictionary<char, int>", "single character")]
    [InlineData("""[{"1": 1, "01": 2}]""", "Dictionary<int, int>", "more than once")]
    [InlineData("""[{"a": 1, "a": 2}]""", "Dictionary<string, int>", "more than once")]
    [InlineData("""[[1, 2]]""", "Dictionary<string, int>", "expected an object")]
    [InlineData("""[{"a": "one"}]""", "Dictionary<string, int>", "expected an int")]
    public async Task A_dictionary_with_bad_keys_or_values_is_reported_against_its_case(string input, string type, string message)
    {
        var result = await RunAsync(
            "int", [("map", type)], null,
            $"public class Solution {{ public int Solve({type} map) => map.Count; }}",
            (input, "0"));

        AssertRefusedInput(result, message);
    }

    [Fact]
    public async Task Records_are_built_from_objects_ignoring_case_and_written_back_in_camel_case()
    {
        const string code = """
            public class Solution
            {
                public Employee[] Solve(IList<Employee> staff) => staff.Select(e => e with { Salary = e.Salary * 2 }).ToArray();
            }
            """;

        var result = await RunAsync(
            "Employee[]", [("staff", "IList<Employee>")], Staff, code,
            ("""[[{"Name": "Ann", "DEPARTMENT": "IT", "salary": 10.25, "grade": null}, {"name": null, "department": "", "salary": 0, "grade": 3}]]""",
             """[{"name": "Ann", "department": "IT", "salary": 20.5, "grade": null}, {"grade": 3, "name": null, "department": "", "salary": 0}]"""));

        AssertAllPassed(result);
        Assert.Equal("""[{"name":"Ann","department":"IT","salary":20.50,"grade":null},{"name":null,"department":"","salary":0,"grade":3}]""", result.Cases[0].ActualJson);
    }

    [Theory]
    [InlineData("""[[{"name": "Ann", "department": "IT", "salary": 1}]]""", "is missing \"grade\"")]
    [InlineData("""[[{"name": "Ann", "department": "IT", "salary": 1, "grade": 1, "manager": "Bo"}]]""", "has no member \"manager\"")]
    [InlineData("""[[{"name": "Ann", "Name": "Bo", "department": "IT", "salary": 1, "grade": 1}]]""", "\"Name\" more than once")]
    [InlineData("""[[{"name": "Ann", "department": "IT", "salary": "lots", "grade": 1}]]""", "Employee.salary: expected a decimal number")]
    [InlineData("""[[{"name": "Ann", "department": "IT", "salary": null, "grade": 1}]]""", "Employee.salary: expected a decimal number")]
    [InlineData("""[["Ann"]]""", "expected a Employee object")]
    public async Task A_record_that_doesnt_match_its_declaration_is_reported_against_its_case(string input, string message)
    {
        var result = await RunAsync(
            "int", [("staff", "Employee[]")], Staff,
            "public class Solution { public int Solve(Employee[] staff) => staff.Length; }",
            (input, "1"));

        AssertRefusedInput(result, message);
    }

    [Fact]
    public async Task Null_records_nested_records_and_dictionaries_of_records_round_trip()
    {
        const string types = """
            public record Customer(string Name);
            public record Order(Customer? Buyer, IList<decimal> Prices);
            """;
        const string code = """
            public class Solution
            {
                public Dictionary<string, Order?> Solve(Order?[] orders) =>
                    orders.Select((order, i) => (order, i)).ToDictionary(p => $"o{p.i}", p => p.order);
            }
            """;

        var result = await RunAsync(
            "Dictionary<string, Order?>", [("orders", "Order?[]")], types, code,
            ("""[[null, {"buyer": {"name": "Kim"}, "prices": [1.5, 2]}, {"buyer": null, "prices": []}]]""",
             """{"o0": null, "o1": {"buyer": {"name": "Kim"}, "prices": [1.5, 2]}, "o2": {"buyer": null, "prices": []}}"""));

        AssertAllPassed(result);
    }

    [Fact]
    public async Task A_lazy_result_is_read_after_the_method_returns()
    {
        const string code = """
            public class Solution
            {
                public IEnumerable<string> Solve(IEnumerable<Employee> staff) =>
                    staff.Where(e => e.Salary > 100).OrderBy(e => e.Name).Select(e => e.Name.ToUpperInvariant());
            }
            """;

        var result = await RunAsync(
            "IEnumerable<string>", [("staff", "IEnumerable<Employee>")], Staff, code,
            ("""[[{"name": "zed", "department": "A", "salary": 500, "grade": 1}, {"name": "amy", "department": "B", "salary": 200, "grade": null}, {"name": "cy", "department": "B", "salary": 50, "grade": 2}]]""", """["AMY", "ZED"]"""),
            ("[[]]", "[]"));

        AssertAllPassed(result);
    }

    [Fact]
    public async Task An_exception_inside_a_lazy_result_is_reported_against_its_case_and_line()
    {
        const string code = """
            public class Solution
            {
                public IEnumerable<int> Solve(int[] values) =>
                    values.Select(v =>
                        100 / v);
            }
            """;

        var result = await RunAsync("IEnumerable<int>", [("values", "int[]")], null, code, ("[[5, 0]]", "[20, 0]"), ("[[4]]", "[25]"));

        var failure = Assert.Single(result.Cases, c => c.IsFailure);
        Assert.Equal(CaseVerdict.RuntimeError, failure.Verdict);
        Assert.Equal(0, failure.Index);
        Assert.Equal(("DivideByZeroException", 5), (failure.Error!.Type, failure.Error.Line));
        Assert.Equal(CaseVerdict.Passed, result.Cases[1].Verdict);
    }

    [Fact]
    public async Task An_endless_lazy_result_hits_the_time_limit_instead_of_hanging_the_judge()
    {
        const string code = """
            public class Solution
            {
                public IEnumerable<int> Solve(int[] values) => Enumerable.Repeat(1, int.MaxValue).Concat(Endless());

                private static IEnumerable<int> Endless()
                {
                    while (true)
                    {
                        yield return 1;
                    }
                }
            }
            """;

        var result = await RunAsync("IEnumerable<int>", [("values", "int[]")], null, code, timeLimitMs: 1000, cases: [("[[1]]", "[1]"), ("[[2]]", "[1]")]);

        Assert.Equal(RunStatus.Completed, result.Status);
        Assert.All(result.Cases, c => Assert.Contains(c.Verdict, new[] { CaseVerdict.TimeLimitExceeded, CaseVerdict.MemoryLimitExceeded, CaseVerdict.RuntimeError }));
        Assert.Equal(2, result.Cases.Count);
    }

    [Fact]
    public async Task A_lazy_result_counts_against_the_time_limit()
    {
        const string code = """
            public class Solution
            {
                public IEnumerable<int> Solve(int[] values) => values.Select(v => { System.Threading.Thread.Sleep(3000); return v; });
            }
            """;

        var result = await RunAsync("IEnumerable<int>", [("values", "int[]")], null, code, timeLimitMs: 500, cases: [("[[1]]", "[1]")]);

        Assert.Equal(CaseVerdict.TimeLimitExceeded, Assert.Single(result.Cases).Verdict);
    }

    [Fact]
    public async Task A_solution_that_declares_a_provided_type_again_is_told_so_in_its_own_code()
    {
        const string code = """
            public class Solution { public int Solve(Employee[] staff) => staff.Length; }

            public record Employee(string Name);
            """;

        var result = await RunAsync("int", [("staff", "Employee[]")], Staff, code, ("[[]]", "0"));

        Assert.Equal(RunStatus.CompileError, result.Status);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(("LC0004", 3), (diagnostic.Id, diagnostic.Line));
        Assert.Contains("`Employee` is provided for you", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_solutions_own_types_of_other_names_or_in_a_namespace_are_fine()
    {
        const string code = """
            public class Solution { public int Solve(Employee[] staff) => new Helper().Count(staff) + new Mine.Employee().Extra; }

            public class Helper { public int Count(Employee[] staff) => staff.Length; }

            namespace Mine { public class Employee { public int Extra => 0; } }
            """;

        AssertAllPassed(await RunAsync("int", [("staff", "Employee[]")], Staff, code, ("[[]]", "0")));
    }

    [Fact]
    public async Task Provided_types_that_dont_compile_are_reported_as_the_problems_fault()
    {
        var result = await RunAsync("int", [("x", "int")], "public record Broken(Missing Thing);", "public class Solution { public int Solve(int x) => x; }", ("[1]", "1"));

        Assert.Equal(RunStatus.InternalError, result.Status);
        Assert.Contains("Provided Types failed to compile", result.InternalError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_custom_input_with_a_record_shows_its_output()
    {
        var request = Request(
            "Employee", [("name", "string")], Staff,
            "public class Solution { public Employee Solve(string name) => new(name, \"New\", 0m, null); }",
            []) with
        {
            Cases = [RunCase.Custom("Custom", "[\"Lee\"]")],
        };

        var result = await _runner.RunAsync(request, Token);

        var custom = Assert.Single(result.Cases);
        Assert.Equal(CaseVerdict.Executed, custom.Verdict);
        Assert.Equal("""{"name":"Lee","department":"New","salary":0,"grade":null}""", custom.ActualJson);
    }

    private Task<RunResult> RunAsync(string returnType, (string Name, string Type)[] parameters, string? providedTypes, string code, params (string Input, string Expected)[] cases) =>
        RunAsync(returnType, parameters, providedTypes, code, 2000, cases);

    private Task<RunResult> RunAsync(string returnType, (string Name, string Type)[] parameters, string? providedTypes, string code, int timeLimitMs, (string Input, string Expected)[] cases) =>
        _runner.RunAsync(Request(returnType, parameters, providedTypes, code, cases) with { TimeLimitMs = timeLimitMs }, Token);

    private static RunRequest Request(string returnType, (string Name, string Type)[] parameters, string? providedTypes, string code, (string Input, string Expected)[] cases)
    {
        var signature = new ProblemSignature
        {
            MethodName = "Solve",
            ReturnType = returnType,
            Parameters = parameters.Select(p => new SignatureParameter(p.Name, p.Type)).ToList(),
        };
        var provided = ProvidedTypes.Parse(providedTypes);
        Assert.Empty(signature.Validate(provided.Names));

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

    private static void AssertAllPassed(RunResult result) =>
        Assert.True(
            result.AllPassed,
            $"{result.Status} {result.InternalError} {string.Join("; ", result.Diagnostics.Select(d => $"{d.Line}: {d.Message}"))} "
            + string.Join("; ", result.Cases.Where(c => c.IsFailure).Select(c => $"{c.Label} {c.Verdict} expected={c.ExpectedDisplay} actual={c.ActualDisplay} {c.Error?.Message} {c.Message}")));

    private static void AssertRefusedInput(RunResult result, string message)
    {
        var failure = Assert.Single(result.Cases);
        Assert.True(failure.IsFailure);
        var text = $"{failure.Message} {failure.Error?.Message}";
        Assert.Contains(message, text, StringComparison.Ordinal);
    }
}
