using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Judging;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>
/// The judge runs solutions under a culture that exposes culture-sensitive code (ADR 0009). A solution that
/// would give a different answer on another machine must fail here, not pass by accident; and the judge's own
/// reading and writing of values must not depend on that culture.
/// </summary>
public sealed class JudgeCultureTests : IDisposable
{
    private readonly ChildProcessCodeRunner _runner = Runner.Create();

    public void Dispose() => _runner.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RunRequest Request(string returnType, string parameterType, string code, string inputJson, string expectedJson) =>
        new(
            new ProblemSignature { MethodName = "Solve", ReturnType = returnType, Parameters = [new SignatureParameter("x", parameterType)] },
            ComparisonMode.Exact,
            null,
            2000,
            code,
            [new RunCase("Case 1", inputJson, null, expectedJson, IsHidden: false, IsCustom: false)],
            RunMode.Run);

    [Fact]
    public async Task Culture_sensitive_upper_casing_fails()
    {
        var result = await _runner.RunAsync(
            Request("string", "string", "public class Solution { public string Solve(string x) => x.ToUpper(); }", """["pink"]""", "\"PINK\""),
            Token);

        Assert.False(result.AllPassed, "ToUpper() used the judge's culture, so it should not have produced PINK.");
    }

    [Fact]
    public async Task Invariant_upper_casing_passes()
    {
        var result = await _runner.RunAsync(
            Request("string", "string", "public class Solution { public string Solve(string x) => x.ToUpperInvariant(); }", """["pink"]""", "\"PINK\""),
            Token);

        Assert.True(result.AllPassed, Describe(result));
    }

    [Fact]
    public async Task Sorting_strings_with_the_default_comparer_is_not_ordinal()
    {
        var result = await _runner.RunAsync(
            Request("string[]", "string[]", "public class Solution { public string[] Solve(string[] x) => x.OrderBy(w => w).ToArray(); }", """[["a", "B"]]""", """["B", "a"]"""),
            Token);

        Assert.False(result.AllPassed, "A culture-aware sort puts \"a\" before \"B\"; only an ordinal sort gives B, a.");
    }

    [Fact]
    public async Task Sorting_strings_with_an_ordinal_comparer_passes()
    {
        var result = await _runner.RunAsync(
            Request("string[]", "string[]", "public class Solution { public string[] Solve(string[] x) => x.OrderBy(w => w, StringComparer.Ordinal).ToArray(); }", """[["a", "B"]]""", """["B", "a"]"""),
            Token);

        Assert.True(result.AllPassed, Describe(result));
    }

    [Fact]
    public async Task Culture_sensitive_number_formatting_fails()
    {
        var result = await _runner.RunAsync(
            Request("string", "double", "public class Solution { public string Solve(double x) => x.ToString(); }", "[1.5]", "\"1.5\""),
            Token);

        Assert.False(result.AllPassed, "double.ToString() used the judge's culture, so it should not have produced 1.5.");
    }

    [Fact]
    public async Task The_judge_reads_and_writes_numbers_the_same_under_any_culture()
    {
        var result = await _runner.RunAsync(
            Request("double", "double", "public class Solution { public double Solve(double x) => x * 2; }", "[1.25]", "2.5"),
            Token);

        Assert.True(result.AllPassed, Describe(result));
        Assert.Equal("2.5", Assert.Single(result.Cases).ActualDisplay);
    }

    private static string Describe(RunResult result) =>
        $"{result.Status} {result.InternalError} " + string.Join("; ", result.Diagnostics.Select(d => d.Message))
        + string.Join("; ", result.Cases.Select(c => $"{c.Label}: {c.Verdict} {c.Error?.Type} {c.Error?.Message} {c.Message} expected={c.ExpectedDisplay} actual={c.ActualDisplay}"));
}
