using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Catalogue;
using LeetCoach.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>
/// Importing Problem Sets (spec §12.8): new ones arrive switched off, existing ones and the user's settings for them are
/// never touched, Patterns join their Problem Set, and a Problem must keep its Patterns in one Problem Set and meet that
/// set's Verification Profile. Bad entries are skipped and reported, never thrown.
/// </summary>
public sealed class CatalogueProblemSetTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_problem_set_arrives_off_and_a_reimport_keeps_the_users_settings_for_it()
    {
        await using var database = await TestDatabase.CreateAsync();
        var store = new EfPatternStore(database.Contexts);

        var first = await Importer(database).ImportAsync(File(), Token);
        var linq = (await store.ListProblemSetsAsync(Token)).Single(s => s.Slug == "linq");
        Assert.Empty(first.Errors);
        Assert.Equal((1, false, 1, 1, 5), (first.ProblemSetsAdded, linq.IsActive, linq.ProblemsPerDay, linq.NewPatternsPerDay, linq.EasyMinutes));

        linq.IsActive = true;
        linq.ProblemsPerDay = 4;
        Assert.True(await store.UpdateProblemSetSettingsAsync(linq, Token));
        var second = await Importer(database).ImportAsync(File(), Token);

        var after = (await store.ListProblemSetsAsync(Token)).Single(s => s.Slug == "linq");
        Assert.Equal((0, true, 4), (second.ProblemSetsAdded, after.IsActive, after.ProblemsPerDay));
    }

    [Fact]
    public async Task A_pattern_joins_its_problem_set_and_an_unknown_one_is_reported()
    {
        await using var database = await TestDatabase.CreateAsync();
        var file = File();
        file.Patterns.Add(new CataloguePattern { Slug = "lost", Name = "Lost", ProblemSet = "no-such-set" });

        var report = await Importer(database).ImportAsync(file, Token);

        var patterns = await new EfPatternStore(database.Contexts).ListAsync(Token);
        var linqId = (await new EfPatternStore(database.Contexts).ListProblemSetsAsync(Token)).Single(s => s.Slug == "linq").Id;
        Assert.Equal(linqId, patterns.Single(p => p.Slug == "linq-filter").ProblemSetId);
        Assert.Equal(ProblemSet.AlgorithmsId, patterns.Single(p => p.Slug == "algo").ProblemSetId);
        Assert.DoesNotContain(patterns, p => p.Slug == "lost");
        Assert.Contains(report.Errors, e => e.Contains("no-such-set", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_hand_made_pattern_with_the_same_name_is_reused_only_within_its_own_problem_set()
    {
        await using var database = await TestDatabase.CreateAsync();
        var store = new EfPatternStore(database.Contexts);
        var mine = (await store.AddAsync(new Pattern { Slug = "my-filtering", Name = "Filtering", TeachingOrder = 9 }, Token))!;

        await Importer(database).ImportAsync(File(), Token);

        var patterns = await store.ListAsync(Token);
        var imported = patterns.Single(p => p.Slug == "linq-filter");
        Assert.NotEqual(mine.Id, imported.Id);
        Assert.Equal(ProblemSet.AlgorithmsId, patterns.Single(p => p.Id == mine.Id).ProblemSetId);
    }

    [Fact]
    public async Task A_problem_whose_patterns_span_two_problem_sets_is_skipped()
    {
        await using var database = await TestDatabase.CreateAsync();
        var file = File();
        file.Problems[0].Patterns = ["linq-filter", "algo"];

        var report = await Importer(database).ImportAsync(file, Token);

        Assert.Equal(0, report.ProblemsAdded);
        Assert.Contains(report.Errors, e => e.Contains("more than one Problem Set", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("NoRecursion", "Unknown Answer Rule")]
    [InlineData(null, "at least one Answer Rule")]
    public async Task A_fluency_problem_with_bad_rules_is_skipped_and_reported(string? rule, string error)
    {
        await using var database = await TestDatabase.CreateAsync();
        var file = File();
        file.Problems[0].AnswerRules = rule is null ? [] : [rule];

        var report = await Importer(database).ImportAsync(file, Token);

        Assert.Equal(0, report.ProblemsAdded);
        Assert.Contains(report.Errors, e => e.Contains(error, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_fluency_problem_imports_with_its_rules_plain_solution_and_the_sets_expected_time()
    {
        await using var database = await TestDatabase.CreateAsync();

        var report = await Importer(database).ImportAsync(File(), Token);

        Assert.Equal(1, report.ProblemsAdded);
        await using var db = await database.Contexts.CreateDbContextAsync(Token);
        var problem = await db.Problems.SingleAsync(Token);
        Assert.Equal((AnswerRules.NoLoops, "plain", 5), (problem.AnswerRules, problem.PlainSolution, problem.ExpectedMinutes));
    }

    [Fact]
    public async Task A_problem_imports_its_provided_types_and_one_with_broken_ones_is_skipped()
    {
        await using var database = await TestDatabase.CreateAsync();
        var file = File();
        file.Problems[0].ProvidedTypes = new MultilineText("public record Reading(string Sensor, decimal Value);");
        file.Problems[0].Signature = file.Problems[0].Signature! with { Parameters = [new SignatureParameter("values", "IEnumerable<Reading>")] };
        var broken = File().Problems[0];
        broken.Slug = "broken";
        broken.ProvidedTypes = new MultilineText("public class Reading { }");
        file.Problems.Add(broken);

        var report = await Importer(database).ImportAsync(file, Token);

        Assert.Equal(1, report.ProblemsAdded);
        Assert.Contains(report.Errors, e => e.Contains("broken", StringComparison.Ordinal) && e.Contains("positional records", StringComparison.Ordinal));
        await using var db = await database.Contexts.CreateDbContextAsync(Token);
        Assert.Equal("public record Reading(string Sensor, decimal Value);", (await db.Problems.SingleAsync(Token)).ProvidedTypes);
    }

    [Fact]
    public async Task Problem_set_entries_with_holes_are_reported_not_thrown()
    {
        await using var database = await TestDatabase.CreateAsync();
        var file = File();
        file.ProblemSets.Add(new CatalogueProblemSet { Slug = "", Name = "Nameless" });
        file.ProblemSets.Add(new CatalogueProblemSet { Slug = "odd", Name = "Odd", Verification = (VerificationProfile)9 });
        file.ProblemSets.Add(null!);
        file.Patterns.Add(null!);
        file.Problems.Add(null!);

        var report = await Importer(database).ImportAsync(file, Token);

        Assert.Equal(1, report.ProblemsAdded);
        Assert.Equal(5, report.Errors.Count);
    }

    private static CatalogueImporter Importer(TestDatabase database) =>
        new(database.Contexts, new FixedClock(DateTime.UtcNow), NullLogger<CatalogueImporter>.Instance);

    private static CatalogueFile File() => new()
    {
        ProblemSets =
        [
            new CatalogueProblemSet { Slug = "algorithms", Name = "Algorithms", Order = 1 },
            new CatalogueProblemSet { Slug = "linq", Name = "LINQ", Order = 2, Verification = VerificationProfile.Fluency, EasyMinutes = 5, MediumMinutes = 10, HardMinutes = 20 },
        ],
        Patterns =
        [
            new CataloguePattern { Slug = "algo", Name = "Algo", TeachingOrder = 1 },
            new CataloguePattern { Slug = "linq-filter", Name = "Filtering", ProblemSet = "linq", TeachingOrder = 1 },
        ],
        Problems =
        [
            new CatalogueProblem
            {
                Slug = "evens",
                Title = "Evens",
                Difficulty = Difficulty.Easy,
                Patterns = ["linq-filter"],
                Statement = new MultilineText("Keep the even numbers."),
                Signature = new ProblemSignature { MethodName = "Evens", ReturnType = "int[]", Parameters = [new SignatureParameter("values", "int[]")] },
                ReferenceSolution = new MultilineText("reference"),
                AnswerRules = ["NoLoops"],
                PlainSolution = new MultilineText("plain"),
                TestCases =
                [
                    new CatalogueTestCase { Input = Json("[[1,2]]"), Expected = Json("[2]")!.Value },
                    new CatalogueTestCase { Input = Json("[[]]"), Expected = Json("[]")!.Value, Hidden = true },
                ],
            },
        ],
    };

    private static System.Text.Json.JsonElement? Json(string json) => System.Text.Json.JsonDocument.Parse(json).RootElement.Clone();
}
