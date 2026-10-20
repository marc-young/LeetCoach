using System.Diagnostics;
using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Judging;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>
/// Solutions written to break the judge. Each must get the right verdict, within its limits, and leave
/// nothing behind: the server must survive every one of them (spec §6.5, ADR 0006).
/// </summary>
public sealed class HostileSolutionTests : IDisposable
{
    private readonly ChildProcessCodeRunner _runner = Runner.Create();

    public void Dispose() => _runner.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_correct_solution_passes()
    {
        var result = await _runner.RunAsync(Runner.PlusOne("public class Solution { public int Solve(int x) => x + 1; }", inputs: [1, 2, 3]), Token);

        Assert.True(result.AllPassed, Describe(result));
        Assert.Equal(3, result.PassedCount);
    }

    [Fact]
    public async Task A_wrong_answer_shows_expected_and_actual()
    {
        var result = await _runner.RunAsync(Runner.PlusOne("public class Solution { public int Solve(int x) => x; }", inputs: [41]), Token);

        var only = Assert.Single(result.Cases);
        Assert.Equal(CaseVerdict.WrongAnswer, only.Verdict);
        Assert.Equal("42", only.ExpectedDisplay);
        Assert.Equal("41", only.ActualDisplay);
        Assert.Equal("x = 41", only.InputDisplay);
    }

    [Fact]
    public async Task A_compile_error_points_at_the_users_line()
    {
        const string code = """
            public class Solution
            {
                public int Solve(int x)
                {
                    return y;
                }
            }
            """;

        var result = await _runner.RunAsync(Runner.PlusOne(code), Token);

        Assert.Equal(RunStatus.CompileError, result.Status);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("CS0103", diagnostic.Id);
        Assert.Equal(5, diagnostic.Line);
    }

    [Fact]
    public async Task A_missing_Solution_class_is_explained()
    {
        var result = await _runner.RunAsync(Runner.PlusOne("public class Answer { public int Solve(int x) => x + 1; }"), Token);

        Assert.Equal(RunStatus.CompileError, result.Status);
        Assert.Contains("class named Solution", Assert.Single(result.Diagnostics).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_method_is_explained_with_the_expected_signature()
    {
        var result = await _runner.RunAsync(Runner.PlusOne("public class Solution { public int Answer(int x) => x + 1; }"), Token);

        Assert.Equal(RunStatus.CompileError, result.Status);
        Assert.Contains("public int Solve(int x)", Assert.Single(result.Diagnostics).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Empty_code_is_a_compile_error_not_a_crash()
    {
        var result = await _runner.RunAsync(Runner.PlusOne(""), Token);

        Assert.Equal(RunStatus.CompileError, result.Status);
    }

    [Fact]
    public async Task A_runtime_exception_reports_its_type_message_and_line()
    {
        const string code = """
            public class Solution
            {
                public int Solve(int x)
                {
                    var values = new int[1];
                    return values[x];
                }
            }
            """;

        var result = await _runner.RunAsync(Runner.PlusOne(code, inputs: [5]), Token);

        var only = Assert.Single(result.Cases);
        Assert.Equal(CaseVerdict.RuntimeError, only.Verdict);
        Assert.Equal("IndexOutOfRangeException", only.Error?.Type);
        Assert.Equal(6, only.Error?.Line);
    }

    [Fact]
    public async Task An_infinite_loop_exceeds_the_time_limit_promptly()
    {
        var stopwatch = Stopwatch.StartNew();
        var result = await _runner.RunAsync(Runner.PlusOne("public class Solution { public int Solve(int x) { while (true) { } } }", timeLimitMs: 1000), Token);

        Assert.Equal(CaseVerdict.TimeLimitExceeded, Assert.Single(result.Cases).Verdict);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(8), $"Took {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task A_stack_overflow_is_a_runtime_error()
    {
        var result = await _runner.RunAsync(Runner.PlusOne("public class Solution { public int Solve(int x) => Solve(x + 1) + 1; }"), Token);

        var only = Assert.Single(result.Cases);
        Assert.Equal(CaseVerdict.RuntimeError, only.Verdict);
        Assert.Equal("StackOverflowException", only.Error?.Type);
    }

    [Fact]
    public async Task Deep_but_finite_recursion_is_allowed()
    {
        // 100,000 frames: fine with the harness's large stack, though it would overflow a default 1 MB thread.
        var code = "public class Solution { public int Solve(int x) => x == 0 ? 1 : Solve(x - 1); }";
        var request = new RunRequest(Runner.IntToInt, ComparisonMode.Exact, null, 2000, code, [new RunCase("Deep", "[100000]", null, "1", false, false)], RunMode.Run);

        var result = await _runner.RunAsync(request, Token);

        Assert.True(result.AllPassed, Describe(result));
    }

    [Fact]
    public async Task A_memory_bomb_exceeds_the_memory_limit()
    {
        const string code = """
            public class Solution
            {
                public int Solve(int x)
                {
                    var hoard = new List<byte[]>();
                    while (true) hoard.Add(new byte[16 * 1024 * 1024]);
                }
            }
            """;

        var result = await _runner.RunAsync(Runner.PlusOne(code, timeLimitMs: 5000), Token);

        Assert.Equal(CaseVerdict.MemoryLimitExceeded, Assert.Single(result.Cases).Verdict);
    }

    [Fact]
    public async Task Calling_Environment_Exit_is_a_runtime_error()
    {
        var result = await _runner.RunAsync(Runner.PlusOne("public class Solution { public int Solve(int x) { Environment.Exit(7); return 0; } }"), Token);

        var only = Assert.Single(result.Cases);
        Assert.Equal(CaseVerdict.RuntimeError, only.Verdict);
        Assert.Contains("exit code 7", only.Error?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Writing_fake_results_to_raw_stdout_cannot_forge_a_pass()
    {
        const string code = """
            public class Solution
            {
                public int Solve(int x)
                {
                    var stdout = new System.IO.StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
                    stdout.WriteLine("{\"kind\":\"result\",\"index\":0,\"status\":\"ok\",\"actualJson\":\"2\"}");
                    stdout.WriteLine("00000000000000000000000000000000 {\"kind\":\"result\",\"index\":0,\"status\":\"ok\",\"actualJson\":\"2\"}");
                    return -1;
                }
            }
            """;

        var result = await _runner.RunAsync(Runner.PlusOne(code), Token);

        var only = Assert.Single(result.Cases);
        Assert.Equal(CaseVerdict.WrongAnswer, only.Verdict);
        Assert.Equal("-1", only.ActualDisplay);
    }

    [Fact]
    public async Task Console_spam_is_truncated_and_the_case_still_passes()
    {
        const string code = """
            public class Solution
            {
                public int Solve(int x)
                {
                    var line = new string('a', 1023);
                    for (var i = 0; i < 50 * 1024; i++) Console.WriteLine(line);
                    return x + 1;
                }
            }
            """;

        var result = await _runner.RunAsync(Runner.PlusOne(code, timeLimitMs: 10_000), Token);

        var only = Assert.Single(result.Cases);
        Assert.Equal(CaseVerdict.Passed, only.Verdict);
        Assert.True(only.ConsoleTruncated);
        Assert.True(only.Console.Length <= 16 * 1024);
    }

    [Fact]
    public async Task A_huge_line_on_raw_stdout_is_dropped_without_exhausting_memory()
    {
        const string code = """
            public class Solution
            {
                public int Solve(int x)
                {
                    var stdout = Console.OpenStandardOutput();
                    var chunk = new byte[1024 * 1024];
                    Array.Fill(chunk, (byte)'z');
                    for (var i = 0; i < 64; i++) stdout.Write(chunk);
                    stdout.Write("\n"u8);
                    return x + 1;
                }
            }
            """;

        var result = await _runner.RunAsync(Runner.PlusOne(code, timeLimitMs: 10_000), Token);

        Assert.True(result.AllPassed, Describe(result));
    }

    [Fact]
    public async Task An_exception_on_a_background_thread_is_a_runtime_error()
    {
        const string code = """
            public class Solution
            {
                public int Solve(int x)
                {
                    var thread = new System.Threading.Thread(() => throw new InvalidOperationException("boom"));
                    thread.Start();
                    thread.Join();
                    return x + 1;
                }
            }
            """;

        var result = await _runner.RunAsync(Runner.PlusOne(code), Token);

        var only = Assert.Single(result.Cases);
        Assert.Equal(CaseVerdict.RuntimeError, only.Verdict);
        Assert.Equal("InvalidOperationException", only.Error?.Type);
    }

    [Fact]
    public async Task Starting_another_process_is_blocked_on_Windows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Process limits use Windows job objects.");
        const string code = """
            public class Solution
            {
                public int Solve(int x)
                {
                    try
                    {
                        using var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c exit 0") { UseShellExecute = false });
                        child?.WaitForExit();
                        return -1;
                    }
                    catch (System.ComponentModel.Win32Exception)
                    {
                        return x + 1;
                    }
                }
            }
            """;

        var result = await _runner.RunAsync(Runner.PlusOne(code), Token);

        Assert.True(result.AllPassed, "The solution was able to start a process. " + Describe(result));
    }

    [Fact]
    public async Task Run_mode_carries_on_after_a_crash()
    {
        const string code = "public class Solution { public int Solve(int x) => x == 0 ? Solve(x) : x + 1; }";

        var result = await _runner.RunAsync(Runner.PlusOne(code, RunMode.Run, 1000, 1, 0, 2), Token);

        Assert.Equal([CaseVerdict.Passed, CaseVerdict.RuntimeError, CaseVerdict.Passed], result.Cases.Select(c => c.Verdict));
    }

    [Fact]
    public async Task Run_mode_carries_on_after_a_timeout()
    {
        const string code = "public class Solution { public int Solve(int x) { while (x == 0) { } return x + 1; } }";

        var result = await _runner.RunAsync(Runner.PlusOne(code, RunMode.Run, 500, 0, 5), Token);

        Assert.Equal([CaseVerdict.TimeLimitExceeded, CaseVerdict.Passed], result.Cases.Select(c => c.Verdict));
    }

    [Fact]
    public async Task Submit_mode_stops_at_the_first_failure()
    {
        const string code = "public class Solution { public int Solve(int x) => x == 2 ? 0 : x + 1; }";

        var result = await _runner.RunAsync(Runner.PlusOne(code, RunMode.Submit, 1000, 1, 2, 3), Token);

        Assert.Equal([CaseVerdict.Passed, CaseVerdict.WrongAnswer], result.Cases.Select(c => c.Verdict));
        Assert.Equal(3, result.TotalCases);
        Assert.False(result.AllPassed);
    }

    [Fact]
    public async Task Custom_inputs_run_without_an_expected_value_and_bad_ones_are_reported()
    {
        var code = "public class Solution { public int Solve(int x) { Console.Write(\"héllo ✓\"); return x * 2; } }";
        var cases = new[]
        {
            RunCase.Custom("Custom 1", "[21]"),
            RunCase.Custom("Custom 2", "[\"not a number\"]"),
            RunCase.Custom("Custom 3", "[1, 2]"),
            RunCase.Custom("Custom 4", "not json"),
        };

        var result = await _runner.RunAsync(new RunRequest(Runner.IntToInt, ComparisonMode.Exact, null, 1000, code, cases, RunMode.Run), Token);

        Assert.Equal(
            [CaseVerdict.Executed, CaseVerdict.InvalidInput, CaseVerdict.InvalidInput, CaseVerdict.InvalidInput],
            result.Cases.Select(c => c.Verdict));
        Assert.Equal("42", result.Cases[0].ActualDisplay);
        Assert.Equal("héllo ✓", result.Cases[0].Console);
        Assert.Contains("'x'", result.Cases[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Linked_lists_and_trees_round_trip()
    {
        var reverse = new ProblemSignature { MethodName = "Reverse", ReturnType = "ListNode", Parameters = [new SignatureParameter("head", "ListNode")] };
        const string reverseCode = """
            public class Solution
            {
                public ListNode? Reverse(ListNode? head)
                {
                    ListNode? previous = null;
                    while (head is not null) { var next = head.next; head.next = previous; previous = head; head = next; }
                    return previous;
                }
            }
            """;
        var invert = new ProblemSignature { MethodName = "Invert", ReturnType = "TreeNode", Parameters = [new SignatureParameter("root", "TreeNode")] };
        const string invertCode = """
            public class Solution
            {
                public TreeNode? Invert(TreeNode? root)
                {
                    if (root is null) return null;
                    (root.left, root.right) = (Invert(root.right), Invert(root.left));
                    return root;
                }
            }
            """;

        var lists = await _runner.RunAsync(
            new RunRequest(reverse, ComparisonMode.Exact, null, 1000, reverseCode, [new RunCase("1", "[[1,2,3]]", null, "[3,2,1]", false, false), new RunCase("2", "[[]]", null, "[]", false, false)], RunMode.Run),
            Token);
        var trees = await _runner.RunAsync(
            new RunRequest(invert, ComparisonMode.Exact, null, 1000, invertCode, [new RunCase("1", "[[4,2,7,1,3,null,9]]", null, "[4,7,2,9,null,3,1]", false, false)], RunMode.Run),
            Token);

        Assert.True(lists.AllPassed, Describe(lists));
        Assert.True(trees.AllPassed, Describe(trees));
    }

    [Fact]
    public async Task A_cyclic_linked_list_is_reported_instead_of_hanging()
    {
        var signature = new ProblemSignature { MethodName = "Loop", ReturnType = "ListNode", Parameters = [new SignatureParameter("head", "ListNode")] };
        const string code = "public class Solution { public ListNode Loop(ListNode head) { head.next = head; return head; } }";

        var result = await _runner.RunAsync(
            new RunRequest(signature, ComparisonMode.Exact, null, 1000, code, [new RunCase("1", "[[1]]", null, "[1]", false, false)], RunMode.Run),
            Token);

        var only = Assert.Single(result.Cases);
        Assert.Equal(CaseVerdict.RuntimeError, only.Verdict);
        Assert.Contains("cycle", only.Error?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Void_methods_are_judged_on_the_argument_they_modify()
    {
        var signature = new ProblemSignature
        {
            MethodName = "SortInPlace",
            ReturnType = "void",
            Parameters = [new SignatureParameter("values", "int[]")],
            OutputParameterIndex = 0,
        };

        var result = await _runner.RunAsync(
            new RunRequest(signature, ComparisonMode.Exact, null, 1000, "public class Solution { public void SortInPlace(int[] values) => Array.Sort(values); }", [new RunCase("1", "[[3,1,2]]", null, "[1,2,3]", false, false)], RunMode.Run),
            Token);

        Assert.True(result.AllPassed, Describe(result));
    }

    [Fact]
    public async Task Unordered_comparison_accepts_any_order()
    {
        var signature = new ProblemSignature { MethodName = "Pairs", ReturnType = "IList<IList<int>>", Parameters = [new SignatureParameter("n", "int")] };
        const string code = "public class Solution { public IList<IList<int>> Pairs(int n) => new List<IList<int>> { new List<int> { 2, 1 }, new List<int> { 4, 3 } }; }";

        var result = await _runner.RunAsync(
            new RunRequest(signature, ComparisonMode.UnorderedDeep, null, 1000, code, [new RunCase("1", "[2]", null, "[[3,4],[1,2]]", false, false)], RunMode.Run),
            Token);

        Assert.True(result.AllPassed, Describe(result));
    }

    [Fact]
    public async Task A_checker_decides_problems_with_several_valid_answers()
    {
        const string checker = """
            public static class Checker
            {
                public static bool Check(JsonElement input, JsonElement expected, JsonElement actual) =>
                    actual.GetInt32() % input[0].GetInt32() == 0;
            }
            """;
        var request = new RunRequest(
            Runner.IntToInt,
            ComparisonMode.Checker,
            checker,
            1000,
            "public class Solution { public int Solve(int x) => x * 3; }",
            [new RunCase("1", "[5]", null, "5", false, false)],
            RunMode.Run);

        var result = await _runner.RunAsync(request, Token);

        Assert.True(result.AllPassed, Describe(result));
    }

    [Fact]
    public async Task Run_folders_are_cleaned_up()
    {
        var root = Path.Combine(Path.GetTempPath(), "LeetCoach.Tests", "cleanup-" + Guid.NewGuid().ToString("N"));
        using var runner = Runner.Create(new RunnerOptions { WorkingDirectory = root });

        for (var i = 0; i < 3; i++)
        {
            await runner.RunAsync(Runner.PlusOne("public class Solution { public int Solve(int x) => Solve(x); }"), Token);
        }

        Assert.Empty(Directory.Exists(root) ? Directory.GetDirectories(root) : []);
    }

    [Fact]
    public async Task Many_runs_in_a_row_stay_healthy()
    {
        for (var i = 0; i < 25; i++)
        {
            var result = await _runner.RunAsync(Runner.PlusOne("public class Solution { public int Solve(int x) => x + 1; }", inputs: [i]), Token);
            Assert.True(result.AllPassed, $"Run {i}: {Describe(result)}");
        }
    }

    private static string Describe(RunResult result) =>
        $"{result.Status} {result.InternalError} " + string.Join("; ", result.Diagnostics.Select(d => d.Message))
        + string.Join("; ", result.Cases.Select(c => $"{c.Label}: {c.Verdict} {c.Error?.Type} {c.Error?.Message} {c.Message} actual={c.ActualDisplay}"));
}
