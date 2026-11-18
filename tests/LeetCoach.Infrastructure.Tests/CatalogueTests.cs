using LeetCoach.Core.Generation;
using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;
using LeetCoach.Core.Workspace;
using LeetCoach.Infrastructure.Catalogue;
using LeetCoach.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>
/// Checks the real <c>data/catalogue.json</c>: every entry imports, every Reference Solution passes every Test Case,
/// and each Problem meets its Problem Set's Verification Profile (spec §12.3, §13.2): for Algorithms, the large cases
/// separate efficient solutions from brute force; for LINQ, the Plain Solution agrees and breaks an Answer Rule; for SQL,
/// the Alternative Solution agrees and the hidden cases catch every Plausible Mistake. SQL needs LocalDB; without it those
/// checks are skipped, with the reason, never passed (spec §13.8).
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
    public async Task A_linq_problem_without_its_own_expected_time_gets_the_linq_default()
    {
        var problems = await LoadProblemsAsync();
        Assert.Equal(5, problems.Single(p => p.Slug == "banner-words").ExpectedMinutes);
        Assert.Equal(10, problems.Single(p => p.Slug == "readings-for-a-key").ExpectedMinutes);
    }

    [Fact]
    public async Task The_linq_problem_set_and_its_patterns_import_switched_off()
    {
        await using var database = await TestDatabase.CreateAsync();
        var report = await Importer(database).ImportAsync(Repo.CataloguePath, Token);

        Assert.Equal(2, report.ProblemSetsAdded);
        var store = new EfPatternStore(database.Contexts);
        var linq = (await store.ListProblemSetsAsync(Token)).Single(s => s.Slug == "linq");
        Assert.Equal((VerificationProfile.Fluency, false, 1, 1), (linq.Verification, linq.IsActive, linq.ProblemsPerDay, linq.NewPatternsPerDay));
        Assert.Equal(
            ["linq-filtering-projection", "linq-flattening", "linq-ordering-partitioning", "linq-element-operators", "linq-set-operations", "linq-indexed-paired", "linq-aggregation", "linq-grouping", "linq-joins", "linq-deferred-execution"],
            (await store.ListAsync(Token)).Where(p => p.ProblemSetId == linq.Id).OrderBy(p => p.TeachingOrder).Select(p => p.Slug));
    }

    [Fact]
    public async Task The_sql_problem_set_and_its_patterns_import_switched_off_and_its_problems_keep_their_evidence()
    {
        await using var database = await TestDatabase.CreateAsync();
        await Importer(database).ImportAsync(Repo.CataloguePath, Token);

        var store = new EfPatternStore(database.Contexts);
        var sql = (await store.ListProblemSetsAsync(Token)).Single(s => s.Slug == "sql");
        Assert.Equal((VerificationProfile.Relational, false, 1, 1), (sql.Verification, sql.IsActive, sql.ProblemsPerDay, sql.NewPatternsPerDay));
        Assert.Equal((5, 12, 25), (sql.EasyMinutes, sql.MediumMinutes, sql.HardMinutes));
        Assert.Equal(
            [
                "sql-filtering-null-logic", "sql-joins", "sql-semi-anti-joins", "sql-aggregation", "sql-subqueries", "sql-set-operations",
                "sql-strings-dates", "sql-ranking-top-n", "sql-window-aggregates", "sql-gaps-islands", "sql-recursive-ctes", "sql-pivoting",
            ],
            (await store.ListAsync(Token)).Where(p => p.ProblemSetId == sql.Id).OrderBy(p => p.TeachingOrder).Select(p => p.Slug));

        var problems = (await LoadProblemsAsync()).Where(p => p.IsSql).ToList();
        Assert.All(problems, p =>
        {
            Assert.Equal(ProblemSignature.SqlQuery, p.Signature);
            Assert.False(string.IsNullOrWhiteSpace(p.AlternativeSolution));
            Assert.InRange(p.PlausibleMistakes.Count, 2, 4);
            Assert.NotNull(p.SimilarLeetCodeUrl);
        });
    }

    /// <summary>Spec §13.9: one Easy and one Medium hand-written Problem for each of the twelve SQL Patterns.</summary>
    [Fact]
    public void The_catalogue_has_an_easy_and_a_medium_sql_problem_for_each_of_its_patterns()
    {
        using var stream = File.OpenRead(Repo.CataloguePath);
        var file = System.Text.Json.JsonSerializer.Deserialize<CatalogueFile>(stream, CatalogueFile.JsonOptions)!;
        var sqlPatterns = file.Patterns.Where(p => p.ProblemSet == "sql").Select(p => p.Slug).ToList();

        Assert.Equal(12, sqlPatterns.Count);
        Assert.All(sqlPatterns, pattern =>
        {
            var difficulties = file.Problems.Where(p => p.Patterns[0] == pattern).Select(p => p.Difficulty).ToList();
            Assert.Contains(Difficulty.Easy, difficulties);
            Assert.Contains(Difficulty.Medium, difficulties);
        });
    }

    [Fact]
    public async Task Every_reference_solution_passes_every_test_case_with_headroom()
    {
        using var csharp = Runner.Create();
        var runner = SqlJudge.CreateRouter(csharp);
        var sqlAvailable = SqlJudge.Host.UnavailableReason is null;
        foreach (var problem in (await LoadProblemsAsync()).Where(p => sqlAvailable || !p.IsSql))
        {
            // With the Problem's own Answer Rules, as a Submit would judge it.
            var request = RunRequest.For(problem, problem.ReferenceSolution, WorkspaceService.AllCases(problem), RunMode.Submit);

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
        var bruteForce = problem.BruteForceSolution!;
        using var runner = Runner.Create();

        var result = await runner.RunAsync(
            new RunRequest(problem.Signature, problem.Comparison, problem.CheckerCode, problem.TimeLimitMs, bruteForce, WorkspaceService.AllCases(problem), RunMode.Submit),
            Token);

        var failure = Assert.IsType<CaseResult>(result.FirstFailure);
        Assert.Equal(CaseVerdict.TimeLimitExceeded, failure.Verdict);
        Assert.Contains("large input", failure.Label, StringComparison.Ordinal);
        Assert.Contains("(200,000 values)", failure.InputDisplay, StringComparison.Ordinal);
        Assert.StartsWith("noise = [", failure.InputDisplay, StringComparison.Ordinal);
        Assert.All(result.Cases.Where(c => !c.Label.Contains("large", StringComparison.Ordinal)), c => Assert.Equal(CaseVerdict.Passed, c.Verdict));
    }

    /// <summary>Every Algorithms problem: each has a brute force (spec §8.2), and the large cases must defeat it.</summary>
    public static TheoryData<string> Slugs() => [.. SlugsIn(VerificationProfile.Algorithmic)];

    /// <summary>Every LINQ problem (spec §12.3).</summary>
    public static TheoryData<string> FluencySlugs() => [.. SlugsIn(VerificationProfile.Fluency)];

    /// <summary>Every SQL problem (spec §13.2).</summary>
    public static TheoryData<string> RelationalSlugs() => [.. SlugsIn(VerificationProfile.Relational)];

    private static List<string> SlugsIn(VerificationProfile profile)
    {
        using var stream = File.OpenRead(Repo.CataloguePath);
        var file = System.Text.Json.JsonSerializer.Deserialize<CatalogueFile>(stream, CatalogueFile.JsonOptions)!;
        var profiles = file.ProblemSets.ToDictionary(s => s.Slug, s => s.Verification);
        var patternSets = file.Patterns.ToDictionary(p => p.Slug, p => p.ProblemSet ?? Core.Problems.ProblemSet.AlgorithmsSlug);
        return file.Problems
            .Where(p => profiles.GetValueOrDefault(patternSets.GetValueOrDefault(p.Patterns[0], ""), VerificationProfile.Algorithmic) == profile)
            .Select(p => p.Slug)
            .ToList();
    }

    [Fact]
    public void The_catalogue_has_ten_linq_problems_of_each_difficulty_for_each_of_its_ten_patterns()
    {
        using var stream = File.OpenRead(Repo.CataloguePath);
        var file = System.Text.Json.JsonSerializer.Deserialize<CatalogueFile>(stream, CatalogueFile.JsonOptions)!;
        var linqPatterns = file.Patterns.Where(p => p.ProblemSet == "linq").Select(p => p.Slug).ToList();

        // A Problem counts for the Pattern it was written for: its first.
        var linqProblems = file.Problems.Where(p => linqPatterns.Contains(p.Patterns[0])).ToList();

        Assert.Equal(10, linqPatterns.Count);
        Assert.All(linqPatterns, pattern =>
        {
            var difficulties = linqProblems.Where(p => p.Patterns[0] == pattern).Select(p => p.Difficulty).ToList();
            Assert.All(Enum.GetValues<Difficulty>(), d => Assert.Equal(10, difficulties.Count(x => x == d)));
        });
    }

    [Theory]
    [MemberData(nameof(FluencySlugs))]
    public async Task A_linq_problem_passes_fluency_verification_unchanged(string slug)
    {
        var problem = (await LoadProblemsAsync()).Single(p => p.Slug == slug);
        using var runner = Runner.Create();

        var verification = await new ProblemVerifier(runner).VerifyAsync(problem, VerificationProfile.Fluency, null, Token);

        Assert.True(verification.Problem is not null, $"{slug}: {string.Join(" ", verification.Errors)}");
        Assert.Equal(problem.TimeLimitMs, verification.Problem.TimeLimitMs);
        Assert.Equal(problem.TestCases.Select(t => t.ExpectedJson), verification.Problem.TestCases.Select(t => t.ExpectedJson));
    }

    [Theory]
    [MemberData(nameof(FluencySlugs))]
    public async Task A_linq_problems_plain_solution_is_refused_by_its_answer_rules_at_the_loop(string slug)
    {
        var problem = (await LoadProblemsAsync()).Single(p => p.Slug == slug);
        using var runner = Runner.Create();

        var result = await runner.RunAsync(
            new RunRequest(problem.Signature, problem.Comparison, problem.CheckerCode, problem.TimeLimitMs, problem.PlainSolution!, WorkspaceService.AllCases(problem), RunMode.Submit, problem.AnswerRules, problem.ProvidedTypes),
            Token);

        Assert.Equal(RunStatus.CompileError, result.Status);
        var lines = problem.PlainSolution!.Split('\n');
        if (problem.AnswerRules.HasFlag(LeetCoach.Core.Problems.AnswerRules.NoLoops))
        {
            Assert.Contains(result.Diagnostics, d => d.Id == "LC0101");
        }
        else
        {
            // Only an iterator may go without NoLoops: Deferred execution teaches building laziness by hand with
            // `yield return`, which needs a loop. Its Plain Solution then breaks a syntax rule instead (spec §12.3).
            Assert.Contains("yield return", problem.ReferenceSolution, StringComparison.Ordinal);
            Assert.NotEmpty(result.Diagnostics);
        }

        Assert.All(result.Diagnostics, d =>
        {
            Assert.True(AnswerRuleCatalog.IsAnswerRuleDiagnostic(d.Id), $"{slug}: {d.Id} {d.Message}");
            if (d.Id == "LC0101")
            {
                // The marker sits on the loop's keyword itself.
                Assert.Matches(@"^(for|foreach|while|do|goto)\b", lines[d.Line - 1][(d.Column - 1)..]);
            }
        });
    }

    [Theory]
    [MemberData(nameof(RelationalSlugs))]
    public async Task A_sql_problem_passes_relational_verification_unchanged(string slug)
    {
        SqlJudge.SkipUnlessAvailable();
        var problem = (await LoadProblemsAsync()).Single(p => p.Slug == slug);

        var verification = await new ProblemVerifier(SqlJudge.Create()).VerifyAsync(problem, VerificationProfile.Relational, null, Token);

        Assert.True(verification.Problem is not null, $"{slug}: {string.Join(" ", verification.Errors)}");
        Assert.Equal(problem.TimeLimitMs, verification.Problem.TimeLimitMs);
        Assert.Equal(problem.TestCases.Select(t => t.ExpectedJson), verification.Problem.TestCases.Select(t => t.ExpectedJson));
    }

    [Theory]
    [MemberData(nameof(Slugs))]
    public async Task Brute_force_passes_every_small_case_and_exceeds_the_time_limit_on_a_large_one(string slug)
    {
        var problem = (await LoadProblemsAsync()).Single(p => p.Slug == slug);
        Assert.False(string.IsNullOrWhiteSpace(problem.BruteForceSolution), $"{slug} has no brute force.");
        var bruteForce = problem.BruteForceSolution;
        using var runner = Runner.Create();

        var result = await runner.RunAsync(
            new RunRequest(problem.Signature, problem.Comparison, problem.CheckerCode, problem.TimeLimitMs, bruteForce, WorkspaceService.AllCases(problem), RunMode.Submit),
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
