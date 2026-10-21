using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;
using LeetCoach.Core.Workspace;
using LeetCoach.Infrastructure.Catalogue;
using LeetCoach.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>
/// Checks the real <c>data/catalogue.json</c>: every entry imports, every Reference Solution passes every
/// Test Case, and the large cases actually separate efficient solutions from brute force.
/// </summary>
public sealed class CatalogueTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_entry_imports_without_errors_and_a_second_import_adds_nothing()
    {
        await using var database = await TestDatabase.CreateAsync();
        var importer = Importer(database);

        var first = await importer.ImportAsync(Repo.CataloguePath, Token);
        var second = await importer.ImportAsync(Repo.CataloguePath, Token);

        Assert.Empty(first.Errors);
        Assert.True(first.ProblemsAdded > 0);
        Assert.Equal(0, second.ProblemsAdded);
        Assert.Equal(0, second.PatternsAdded);
    }

    [Fact]
    public async Task A_problem_without_its_own_expected_time_gets_its_difficultys_default()
    {
        // Quiet Stretch leaves expectedMinutes out of the Catalogue file.
        var quietStretch = (await LoadProblemsAsync()).Single(p => p.Slug == "quiet-stretch");
        Assert.Equal(Problem.DefaultExpectedMinutes(quietStretch.Difficulty), quietStretch.ExpectedMinutes);
    }

    [Fact]
    public async Task Every_reference_solution_passes_every_test_case_with_headroom()
    {
        using var runner = Runner.Create();
        foreach (var problem in await LoadProblemsAsync())
        {
            var request = new RunRequest(
                problem.Signature, problem.Comparison, problem.CheckerCode, problem.TimeLimitMs,
                problem.ReferenceSolution, WorkspaceService.AllCases(problem), RunMode.Submit);

            var result = await runner.RunAsync(request, Token);

            Assert.True(result.AllPassed, $"{problem.Slug}: " + string.Join("; ", result.Cases.Where(c => c.IsFailure).Select(c => $"{c.Label} {c.Verdict} expected={c.ExpectedDisplay} actual={c.ActualDisplay}")) + result.InternalError);

            // Spec §7.3: the Time Limit is at least 10x the Reference Solution's slowest case.
            var slowest = result.Cases.Max(c => c.ElapsedMs);
            Assert.True(slowest * 10 <= problem.TimeLimitMs, $"{problem.Slug}: slowest case took {slowest:F0} ms of a {problem.TimeLimitMs} ms limit.");
        }
    }

    [Fact]
    public async Task Brute_force_fails_Quiet_Stretch_on_a_large_case_only()
    {
        var problem = (await LoadProblemsAsync()).Single(p => p.Slug == "quiet-stretch");
        const string bruteForce = """
            public class Solution
            {
                public int LongestQuietStretch(int[] noise, int limit)
                {
                    var best = 0;
                    for (var i = 0; i < noise.Length; i++)
                    {
                        long total = 0;
                        for (var j = i; j < noise.Length; j++)
                        {
                            total += noise[j];
                            if (total > limit) break;
                            best = Math.Max(best, j - i + 1);
                        }
                    }

                    return best;
                }
            }
            """;
        using var runner = Runner.Create();

        var result = await runner.RunAsync(
            new RunRequest(problem.Signature, problem.Comparison, null, problem.TimeLimitMs, bruteForce, WorkspaceService.AllCases(problem), RunMode.Submit),
            Token);

        var failure = Assert.IsType<CaseResult>(result.FirstFailure);
        Assert.Equal(CaseVerdict.TimeLimitExceeded, failure.Verdict);
        Assert.Contains("large input", failure.Label, StringComparison.Ordinal);
        Assert.Contains("(200,000 values)", failure.InputDisplay, StringComparison.Ordinal);
        Assert.StartsWith("noise = [", failure.InputDisplay, StringComparison.Ordinal);
        Assert.All(result.Cases.Where(c => !c.Label.Contains("large", StringComparison.Ordinal)), c => Assert.Equal(CaseVerdict.Passed, c.Verdict));
    }

    public static TheoryData<string, string> BruteForces => new()
    {
        {
            "gift-pairs", """
            public class Solution
            {
                public long CountPairs(int[] prices, int budget)
                {
                    long count = 0;
                    for (var i = 0; i < prices.Length; i++)
                        for (var j = i + 1; j < prices.Length; j++)
                            if (prices[i] + prices[j] <= budget) count++;
                    return count;
                }
            }
            """
        },
        {
            "low-weight-triples", """
            public class Solution
            {
                public long CountTriples(int[] weights, int capacity)
                {
                    long count = 0;
                    for (var i = 0; i < weights.Length; i++)
                        for (var j = i + 1; j < weights.Length; j++)
                            for (var k = j + 1; k < weights.Length; k++)
                                if ((long)weights[i] + weights[j] + weights[k] <= capacity) count++;
                    return count;
                }
            }
            """
        },
        {
            "snack-run", """
            public class Solution
            {
                public int LongestRun(string snacks, int k)
                {
                    var best = 0;
                    for (var i = 0; i < snacks.Length; i++)
                    {
                        var kinds = new HashSet<char>();
                        for (var j = i; j < snacks.Length; j++)
                        {
                            kinds.Add(snacks[j]);
                            if (kinds.Count > k) break;
                            best = Math.Max(best, j - i + 1);
                        }
                    }

                    return best;
                }
            }
            """
        },
        {
            "exact-budget-days", """
            public class Solution
            {
                public long CountRuns(int[] changes, int target)
                {
                    long count = 0;
                    for (var i = 0; i < changes.Length; i++)
                    {
                        long total = 0;
                        for (var j = i; j < changes.Length; j++)
                        {
                            total += changes[j];
                            if (total == target) count++;
                        }
                    }

                    return count;
                }
            }
            """
        },
        {
            "first-unmatched-ticket", """
            public class Solution
            {
                public string FirstUnmatched(string[] tickets)
                {
                    for (var i = 0; i < tickets.Length; i++)
                    {
                        var repeated = false;
                        for (var j = 0; j < tickets.Length && !repeated; j++)
                            repeated = j != i && tickets[j] == tickets[i];
                        if (!repeated) return tickets[i];
                    }

                    return "";
                }
            }
            """
        },
    };

    [Theory]
    [MemberData(nameof(BruteForces))]
    public async Task Brute_force_passes_every_small_case_and_exceeds_the_time_limit_on_a_large_one(string slug, string bruteForce)
    {
        var problem = (await LoadProblemsAsync()).Single(p => p.Slug == slug);
        using var runner = Runner.Create();

        var result = await runner.RunAsync(
            new RunRequest(problem.Signature, problem.Comparison, null, problem.TimeLimitMs, bruteForce, WorkspaceService.AllCases(problem), RunMode.Submit),
            Token);

        var failure = Assert.IsType<CaseResult>(result.FirstFailure);
        Assert.Equal(CaseVerdict.TimeLimitExceeded, failure.Verdict);
        Assert.Contains("large input", failure.Label, StringComparison.Ordinal);
        Assert.All(result.Cases.Where(c => !c.Label.Contains("large", StringComparison.Ordinal)), c => Assert.Equal(CaseVerdict.Passed, c.Verdict));
    }

    [Fact]
    public async Task An_invalid_entry_is_skipped_and_reported_while_valid_ones_load()
    {
        await using var database = await TestDatabase.CreateAsync();
        var file = new CatalogueFile
        {
            Patterns = [new CataloguePattern { Slug = "p", Name = "P" }],
            Problems =
            [
                new CatalogueProblem { Slug = "broken", Title = "Broken", Patterns = ["missing-pattern"] },
            ],
        };

        var report = await Importer(database).ImportAsync(file, Token);

        Assert.Equal(1, report.PatternsAdded);
        Assert.Equal(0, report.ProblemsAdded);
        Assert.NotEmpty(report.Errors);
    }

    [Fact]
    public async Task A_missing_catalogue_file_is_reported_not_thrown()
    {
        await using var database = await TestDatabase.CreateAsync();

        var report = await Importer(database).ImportAsync(Path.Combine(Repo.Root, "no-such-file.json"), Token);

        Assert.NotEmpty(report.Errors);
    }

    private static CatalogueImporter Importer(TestDatabase database) =>
        new(database.Contexts, new FixedClock(DateTime.UtcNow), NullLogger<CatalogueImporter>.Instance);

    private static async Task<List<Problem>> LoadProblemsAsync()
    {
        await using var database = await TestDatabase.CreateAsync();
        await Importer(database).ImportAsync(Repo.CataloguePath, Token);
        await using var db = await database.Contexts.CreateDbContextAsync(Token);
        return await db.Problems
            .Include(p => p.TestCases)
            .Include(p => p.Hints)
            .Include(p => p.Patterns)
            .AsSplitQuery()
            .ToListAsync(Token);
    }
}
