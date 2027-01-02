using LeetCoach.Core.Generation;
using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;
using Microsoft.EntityFrameworkCore;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>Spec §8.2, step 3, against the real judge: what verification accepts, and how it explains what it doesn't.</summary>
public sealed class ProblemVerifierTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// The Catalogue's one check of each Algorithms Problem's Brute Force (spec §8.2): verification fails unless it passes
    /// every small case, never disagrees, and exceeds the Time Limit on a large case, and a Problem without one has no
    /// timeouts. <see cref="CatalogueTests"/> leaves this to here rather than run every Brute Force a second time.
    /// </summary>
    [Fact]
    public async Task Every_catalogue_problem_verifies_and_reproduces_its_stored_large_case_outputs()
    {
        await using var world = await GenerationWorld.CreateAsync();
        List<Problem> problems;
        await using (var db = await world.Database.Contexts.CreateDbContextAsync(Token))
        {
            problems = await db.Problems.Include(p => p.TestCases).Include(p => p.Patterns).Include(p => p.Hints).AsSplitQuery().ToListAsync(Token);
        }

        Assert.NotEmpty(problems);

        // Each Problem by its own Problem Set's profile (spec §12.3); the LINQ ones are covered by CatalogueTests.
        var algorithmic = (await world.Patterns.ListAsync(Token)).Where(p => p.ProblemSetId == ProblemSet.AlgorithmsId).Select(p => p.Id).ToHashSet();
        problems = problems.Where(p => p.Patterns.All(l => algorithmic.Contains(l.PatternId))).ToList();
        Assert.NotEmpty(problems);

        // Collected, not asserted in the loop, so one run names every Problem that fails.
        var failures = new List<string>();
        foreach (var problem in problems)
        {
            failures.AddRange(await CatalogueFailuresAsync(world, problem));
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>Everything wrong with one Algorithms Problem of the Catalogue; empty when it verifies as stored.</summary>
    private static async Task<List<string>> CatalogueFailuresAsync(GenerationWorld world, Problem problem)
    {
        // Forget the stored outputs, as a fresh draft has none, and let verification compute them again.
        var fresh = problem.Clone();
        foreach (var large in fresh.TestCases.Where(t => t.IsLarge))
        {
            large.ExpectedJson = DraftValidator.PendingExpectedJson;
        }

        var result = await world.Verifier.VerifyAsync(fresh, null, Token);

        if (result.Problem is null)
        {
            return [$"{problem.Slug}: {string.Join(" | ", result.Errors)}"];
        }

        var failures = new List<string>();
        foreach (var stored in problem.TestCases.Where(t => t.IsLarge))
        {
            var computed = result.Problem.TestCases.Single(t => t.Order == stored.Order).ExpectedJson;
            if (stored.ExpectedJson != computed)
            {
                failures.Add($"{problem.Slug}: test case {stored.Order} stores {stored.ExpectedJson} but verification computed {computed}.");
            }
        }

        if (result.Summary!.BruteForceTimeouts < 1)
        {
            failures.Add($"{problem.Slug}: the brute force never exceeded the Time Limit.");
        }

        if (result.Problem.TimeLimitMs < ProblemVerifier.MinTimeLimitMs)
        {
            failures.Add($"{problem.Slug}: the Time Limit is {result.Problem.TimeLimitMs} ms, below the minimum.");
        }

        // Verification ran the Brute Force against the limit it worked out, which says nothing about a higher stored one.
        if (problem.TimeLimitMs > result.Problem.TimeLimitMs && !await BruteForceExceedsStoredLimitAsync(world.Runner, problem))
        {
            failures.Add($"{problem.Slug}: the brute force never exceeded the stored {problem.TimeLimitMs} ms Time Limit on a large case.");
        }

        return failures;
    }

    private static async Task<bool> BruteForceExceedsStoredLimitAsync(Judging.ChildProcessCodeRunner runner, Problem problem)
    {
        var large = problem.TestCases.Where(t => t.IsLarge).OrderBy(t => t.Order)
            .Select(t => RunCase.FromTestCase(t, $"Large test case {t.Order}"))
            .ToList();
        var result = await runner.RunAsync(RunRequest.For(problem, problem.BruteForceSolution!, large, RunMode.Run), Token);
        return result.Cases.Any(c => c.Verdict is CaseVerdict.TimeLimitExceeded or CaseVerdict.MemoryLimitExceeded);
    }

    [Fact]
    public async Task A_good_draft_gets_computed_large_outputs_and_a_time_limit()
    {
        await using var world = await GenerationWorld.CreateAsync(seed: false);

        var result = await world.Verifier.VerifyAsync(Convert(Drafts.LongestRun()), null, Token);

        Assert.Empty(result.Errors);
        var large = Assert.Single(result.Problem!.TestCases, t => t.IsLarge);
        Assert.Equal("150000", large.ExpectedJson);
        Assert.True(result.Problem.TimeLimitMs is >= ProblemVerifier.MinTimeLimitMs and <= 20_000);
        Assert.Equal(1, result.Summary!.BruteForceTimeouts);
        Assert.Equal(8, result.Summary.SmallCases);
    }

    [Fact]
    public async Task A_wrong_expected_value_names_the_case_and_both_outputs()
    {
        await using var world = await GenerationWorld.CreateAsync(seed: false);
        var draft = Drafts.LongestRun() with { HiddenTestCases = [.. Drafts.LongestRun().HiddenTestCases.Take(5), new("[[-1,-1,0,0,0,-1]]", "2")] };

        var result = await world.Verifier.VerifyAsync(Convert(draft), null, Token);

        Assert.Null(result.Problem);
        var error = Assert.Single(result.Errors);
        Assert.Contains("Hidden test case 6", error, StringComparison.Ordinal);
        Assert.Contains("returned 3", error, StringComparison.Ordinal);
        Assert.Contains("expected output is 2", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reference_solution_that_does_not_compile_is_reported_with_its_line()
    {
        await using var world = await GenerationWorld.CreateAsync(seed: false);
        var draft = Drafts.LongestRun() with { ReferenceSolution = "public class Solution\n{\n    public int LongestRun(int[] values) => values.Lenght;\n}" };

        var result = await world.Verifier.VerifyAsync(Convert(draft), null, Token);

        Assert.Contains("`referenceSolution` doesn't compile:", result.Errors);
        Assert.Contains(result.Errors, e => e.Contains("line 3", StringComparison.Ordinal) && e.Contains("Lenght", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_generator_that_returns_the_wrong_type_is_reported()
    {
        await using var world = await GenerationWorld.CreateAsync(seed: false);
        var draft = Drafts.LongestRun() with { LargeTestCaseGenerators = ["var values = new List<int> { 1, 2 };\nreturn [values];"] };

        var result = await world.Verifier.VerifyAsync(Convert(draft), null, Token);

        var error = Assert.Single(result.Errors);
        Assert.Contains("Large test case 1: the generator failed", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_generator_that_does_not_compile_is_reported()
    {
        await using var world = await GenerationWorld.CreateAsync(seed: false);
        var draft = Drafts.LongestRun() with { LargeTestCaseGenerators = ["return [undefinedValues];"] };

        var result = await world.Verifier.VerifyAsync(Convert(draft), null, Token);

        Assert.Null(result.Problem);
        Assert.Contains(result.Errors, e => e.Contains("test data failed to compile", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Large_cases_too_small_to_slow_the_brute_force_are_reported()
    {
        await using var world = await GenerationWorld.CreateAsync(seed: false);
        var draft = Drafts.LongestRun() with { LargeTestCaseGenerators = ["var values = new int[300];\nreturn [values];"] };

        var result = await world.Verifier.VerifyAsync(Convert(draft), null, Token);

        var error = Assert.Single(result.Errors);
        Assert.Contains("brute force finished every large case", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_brute_force_that_disagrees_on_a_small_case_casts_doubt_on_its_expected_value()
    {
        await using var world = await GenerationWorld.CreateAsync(seed: false);
        var draft = Drafts.LongestRun() with { BruteForceSolution = Drafts.BruteForce.Replace("var best = 0;", "var best = values.Length == 0 ? -1 : 0;", StringComparison.Ordinal) };

        var result = await world.Verifier.VerifyAsync(Convert(draft), null, Token);

        var error = Assert.Single(result.Errors);
        Assert.StartsWith("The brute force disagrees on Hidden test case 1", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reference_solution_too_slow_for_its_own_large_case_is_reported()
    {
        await using var world = await GenerationWorld.CreateAsync(seed: false);
        var draft = Drafts.LongestRun() with { ReferenceSolution = Drafts.BruteForce, BruteForceSolution = Drafts.Reference };

        var result = await world.Verifier.VerifyAsync(Convert(draft), null, Token);

        var error = Assert.Single(result.Errors);
        Assert.Contains("Large test case 1", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_checker_problem_verifies_and_a_checker_that_rejects_the_reference_answer_does_not()
    {
        await using var world = await GenerationWorld.CreateAsync(seed: false);
        const string checker = """
            public static class Checker
            {
                // Any index of a maximum value is a valid answer.
                public static bool Check(JsonElement input, JsonElement expected, JsonElement actual)
                {
                    var values = input[0].EnumerateArray().Select(v => v.GetInt32()).ToArray();
                    if (actual.ValueKind != JsonValueKind.Number || !actual.TryGetInt32(out var index)) return false;
                    return index >= 0 && index < values.Length && values[index] == values.Max();
                }
            }
            """;
        var draft = Drafts.LongestRun() with
        {
            Signature = new ProblemSignature { MethodName = "PeakIndex", ReturnType = "int", Parameters = [new SignatureParameter("values", "int[]")] },
            Comparison = ComparisonMode.Checker,
            CheckerCode = checker,
            VisibleTestCases = [new("[[1,3,2]]", "1"), new("[[4,4]]", "0")],
            HiddenTestCases = [new("[[7]]", "0"), new("[[1,2,3]]", "2"), new("[[3,2,1]]", "0"), new("[[2,9,9,2]]", "1"), new("[[-5,-1]]", "1"), new("[[0,0,0]]", "2")],
            // Rising values put the only peak last, where the brute force reaches it after about n² steps.
            LargeTestCaseGenerators = ["var values = new int[100_000];\nfor (var i = 0; i < values.Length; i++) values[i] = i;\nreturn [values];"],
            ReferenceSolution = "public class Solution { public int PeakIndex(int[] values) { var best = 0; for (var i = 1; i < values.Length; i++) if (values[i] > values[best]) best = i; return best; } }",
            BruteForceSolution = "public class Solution { public int PeakIndex(int[] values) { for (var i = 0; i < values.Length; i++) { var top = true; for (var j = 0; j < values.Length; j++) if (values[j] > values[i]) top = false; if (top) return i; } return 0; } }",
        };

        var good = await world.Verifier.VerifyAsync(Convert(draft), null, Token);
        var strict = await world.Verifier.VerifyAsync(Convert(draft with { CheckerCode = checker.Replace("values[index] == values.Max()", "index == 0", StringComparison.Ordinal) }), null, Token);

        Assert.True(good.Problem is not null, string.Join(" | ", good.Errors));
        Assert.Null(strict.Problem);
    }

    private static Problem Convert(ProblemDraft draft)
    {
        var pattern = new Pattern { Id = 1, Slug = "sliding-window", Name = "Sliding window" };
        var request = new GenerationRequest(pattern, draft.Difficulty, null, [], [], []);
        var conversion = DraftValidator.ToProblem(draft, request, [pattern], new HashSet<string>(), DateTime.UtcNow);
        return conversion.Problem ?? throw new InvalidOperationException(string.Join(" | ", conversion.Errors));
    }
}
