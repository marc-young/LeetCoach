using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Judging;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>
/// Answer Rules (spec §12.6) through the real judge: a broken rule is a compile error at the offending keyword, checked
/// once the code compiles and before any case runs; code that keeps the rules runs as usual.
/// </summary>
public sealed class AnswerRuleTests : IDisposable
{
    private readonly ChildProcessCodeRunner _runner = Runner.Create();

    public void Dispose() => _runner.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<RunResult> RunAsync(string code, AnswerRules rules = AnswerRules.NoLoops) =>
        _runner.RunAsync(Runner.PlusOne(code, inputs: [1, 2]) with { AnswerRules = rules }, Token);

    [Theory]
    [InlineData("for (var i = 0; i < 1; i++) { x++; }", "for")]
    [InlineData("foreach (var _ in new[] { 1 }) { x++; }", "foreach")]
    [InlineData("foreach (var (a, b) in new[] { (1, 2) }) { x += a; }", "foreach")]
    [InlineData("while (x < 0) { x++; } x++;", "while")]
    [InlineData("do { x++; } while (false);", "do")]
    [InlineData("again: if (x < 0) { goto again; } x++;", "goto")]
    public async Task Every_kind_of_loop_is_refused_at_its_keyword(string body, string keyword)
    {
        var code = $"public class Solution\n{{\n    public int Solve(int x)\n    {{\n        {body}\n        return x;\n    }}\n}}\n";

        var result = await RunAsync(code);

        Assert.Equal(RunStatus.CompileError, result.Status);
        Assert.Empty(result.Cases);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("LC0101", diagnostic.Id);
        Assert.Equal(5, diagnostic.Line);
        Assert.Equal(code.Split('\n')[4].IndexOf(keyword + (keyword == "goto" ? " " : ""), StringComparison.Ordinal) + 1, diagnostic.Column);
        Assert.Contains("No loops", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains($"`{keyword}`", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Loops_in_helpers_and_lambdas_count_too()
    {
        const string code = """
            public class Solution
            {
                public int Solve(int x) => Helper(x) + new[] { 1 }.Select(v => { var t = 0; for (var i = 0; i < v; i++) t++; return t; }).Sum() - 1;

                private static int Helper(int x)
                {
                    while (false) { }
                    return x;
                }
            }
            """;

        var result = await RunAsync(code);

        Assert.Equal(RunStatus.CompileError, result.Status);
        Assert.Equal([3, 7], result.Diagnostics.Select(d => d.Line));
    }

    [Fact]
    public async Task Linq_and_recursion_keep_the_rule_and_run()
    {
        const string code = """
            public class Solution
            {
                public int Solve(int x) => Enumerable.Range(0, Count(x)).Count() + 1;

                private static int Count(int x) => x <= 0 ? 0 : 1 + Count(x - 1);
            }
            """;

        var result = await RunAsync(code);

        Assert.True(result.AllPassed, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
    }

    [Fact]
    public async Task Without_rules_a_loop_is_fine()
    {
        var result = await RunAsync("public class Solution { public int Solve(int x) { for (var i = 0; i < 1; i++) { x++; } return x; } }", AnswerRules.None);

        Assert.True(result.AllPassed);
    }

    [Fact]
    public async Task A_real_compile_error_is_reported_before_any_rule()
    {
        var result = await RunAsync("public class Solution { public int Solve(int x) { for (;;) { } return y; } }");

        Assert.Equal(RunStatus.CompileError, result.Status);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "LC0101");
        Assert.Contains(result.Diagnostics, d => d.Id == "CS0103");
    }

    [Fact]
    public async Task Many_loops_are_reported_but_not_flooded()
    {
        var loops = string.Concat(Enumerable.Repeat("for (var i = 0; i < 0; i++) { } ", 30));
        var result = await RunAsync($"public class Solution {{ public int Solve(int x) {{ {loops} return x + 1; }} }}");

        Assert.Equal(RunStatus.CompileError, result.Status);
        Assert.Equal(10, result.Diagnostics.Count);
    }

    [Fact]
    public async Task An_unknown_rule_flag_is_ignored_rather_than_refusing_everything()
    {
        var result = await RunAsync("public class Solution { public int Solve(int x) { for (var i = 0; i < 1; i++) { x++; } return x; } }", (AnswerRules)64);

        Assert.True(result.AllPassed);
    }
}
