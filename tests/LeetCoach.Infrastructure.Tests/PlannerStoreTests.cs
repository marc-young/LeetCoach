using System.Text.Json;
using LeetCoach.Core.Attempts;
using LeetCoach.Core.Planning;
using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Catalogue;
using LeetCoach.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>The planner's stores against SQLite: merging Patterns, teaching order, Settings, and importing after a merge.</summary>
public sealed class PlannerStoreTests
{
    private static readonly DateTime Now = new(2026, 3, 2, 8, 0, 0, DateTimeKind.Utc);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Merging_repoints_attempts_and_links_and_keeps_link_order()
    {
        await using var database = await TestDatabase.CreateAsync();
        await ImportAsync(database, Catalogue(("both", ["a", "b"]), ("only-a", ["a"]), ("b-then-c", ["b", "c"])));
        var ids = await PatternIdsAsync(database);
        var store = new EfPatternStore(database.Contexts);
        var attempts = new EfAttemptStore(database.Contexts);
        var problems = await ProblemIdsAsync(database);

        var ended = Attempt.Start(problems["only-a"], ids["a"], "code", Now);
        ended = await attempts.AddOrGetOpenAsync(ended, Token);
        ended.GiveUp(Now.AddMinutes(5));
        Assert.True(await attempts.TryUpdateAsync(ended, Token));
        var open = await attempts.AddOrGetOpenAsync(Attempt.Start(problems["both"], ids["a"], "code", Now), Token);

        var error = await store.MergeAsync(ids["a"], ids["c"], Token);

        Assert.Null(error);
        await using var db = await database.Contexts.CreateDbContextAsync(Token);
        Assert.All(await db.Attempts.ToListAsync(Token), a => Assert.Equal(ids["c"], a.TargetPatternId));
        Assert.Equal(ids["c"], (await db.Patterns.SingleAsync(p => p.Slug == "a", Token)).MergedIntoId);
        Assert.Equal([ids["c"], ids["b"]], await LinksAsync(db, problems["both"]));
        Assert.Equal([ids["c"]], await LinksAsync(db, problems["only-a"]));
        Assert.Equal([ids["b"], ids["c"]], await LinksAsync(db, problems["b-then-c"]));

        // A workspace tab still holding the open Attempt can't write the old Target Pattern back.
        open.SaveCode("stale tab", Now.AddMinutes(1));
        Assert.False(await attempts.TryUpdateAsync(open, Token));
    }

    [Fact]
    public async Task Merging_twice_flattens_the_chain_and_refuses_merged_patterns()
    {
        await using var database = await TestDatabase.CreateAsync();
        await ImportAsync(database, Catalogue(("p", ["a"])));
        var ids = await PatternIdsAsync(database);
        var store = new EfPatternStore(database.Contexts);

        Assert.Null(await store.MergeAsync(ids["a"], ids["b"], Token));
        Assert.Null(await store.MergeAsync(ids["b"], ids["c"], Token));
        Assert.NotNull(await store.MergeAsync(ids["a"], ids["c"], Token));
        Assert.NotNull(await store.MergeAsync(ids["c"], ids["c"], Token));
        Assert.NotNull(await store.MergeAsync(ids["c"], 999, Token));

        var all = await store.ListAsync(Token);
        Assert.Equal(ids["c"], all.Single(p => p.Slug == "a").MergedIntoId);
        Assert.Equal(ids["c"], all.Single(p => p.Slug == "b").MergedIntoId);
    }

    [Fact]
    public async Task The_catalogue_links_problems_to_the_pattern_a_merged_slug_now_belongs_to()
    {
        await using var database = await TestDatabase.CreateAsync();
        await ImportAsync(database, Catalogue(("first", ["a"])));
        var ids = await PatternIdsAsync(database);
        Assert.Null(await new EfPatternStore(database.Contexts).MergeAsync(ids["a"], ids["b"], Token));

        var report = await ImportAsync(database, Catalogue(("first", ["a"]), ("later", ["a", "b"])));

        Assert.Empty(report.Errors);
        Assert.Equal(1, report.ProblemsAdded);
        Assert.Equal(0, report.PatternsAdded);
        await using var db = await database.Contexts.CreateDbContextAsync(Token);
        Assert.Equal([ids["b"]], await LinksAsync(db, (await ProblemIdsAsync(database))["later"]));
    }

    [Fact]
    public async Task A_catalogue_pattern_the_user_already_added_by_name_is_not_duplicated()
    {
        await using var database = await TestDatabase.CreateAsync();
        var store = new EfPatternStore(database.Contexts);
        var mine = await store.AddAsync(new Pattern { Slug = "my-trie", Name = "Trie", TeachingOrder = 1 }, Token);

        var file = Catalogue(("words", ["trie"]));
        file.Patterns.Add(new CataloguePattern { Slug = "trie", Name = "trie", TeachingOrder = 9 });
        var report = await ImportAsync(database, file);

        Assert.Empty(report.Errors);
        var all = await store.ListAsync(Token);
        Assert.Single(all, p => p.Name.Equals("trie", StringComparison.OrdinalIgnoreCase));
        await using var db = await database.Contexts.CreateDbContextAsync(Token);
        Assert.Equal([mine!.Id], await LinksAsync(db, (await ProblemIdsAsync(database))["words"]));
    }

    [Fact]
    public async Task Patterns_can_be_added_renamed_and_renumbered()
    {
        await using var database = await TestDatabase.CreateAsync();
        var store = new EfPatternStore(database.Contexts);
        var x = (await store.AddAsync(new Pattern { Slug = "x", Name = "X", TeachingOrder = 5 }, Token))!;
        var y = (await store.AddAsync(new Pattern { Slug = "y", Name = "Y", TeachingOrder = 6 }, Token))!;

        Assert.Null(await store.AddAsync(new Pattern { Slug = "x", Name = "Another X" }, Token));
        Assert.True(await store.UpdateAsync(x.Id, "Ex", "described", Token));
        Assert.False(await store.UpdateAsync(999, "Nobody", "", Token));
        await store.SetTeachingOrderAsync([y.Id, x.Id], Token);

        var all = await store.ListAsync(Token);
        Assert.Equal(["Y", "Ex"], all.Select(p => p.Name));
        Assert.Equal([1, 2], all.Select(p => p.TeachingOrder));
        Assert.Equal("described", all[1].Description);
    }

    [Fact]
    public async Task Settings_default_until_saved_then_round_trip()
    {
        await using var database = await TestDatabase.CreateAsync();
        var store = new EfSettingsStore(database.Contexts);

        var defaults = await store.GetAsync(Token);
        Assert.Equal(0.9, defaults.DesiredRetention);

        defaults.DesiredRetention = 0.85;
        await store.SaveAsync(defaults, Token);
        defaults.AnthropicModel = "another-model";
        await store.SaveAsync(defaults, Token);

        var saved = await new EfSettingsStore(database.Contexts).GetAsync(Token);
        Assert.Equal(0.85, saved.DesiredRetention);
        Assert.Equal("another-model", saved.AnthropicModel);
    }

    [Fact]
    public async Task A_problem_sets_plan_settings_round_trip_and_nothing_else_about_it_changes()
    {
        await using var database = await TestDatabase.CreateAsync();
        var store = new EfPatternStore(database.Contexts);

        var algorithms = Assert.Single(await store.ListProblemSetsAsync(Token));
        Assert.Equal((3, 1, Difficulties.All, true), (algorithms.ProblemsPerDay, algorithms.NewPatternsPerDay, algorithms.PracticeDifficulties, algorithms.IsActive));

        var changed = algorithms.Copy();
        changed.ProblemsPerDay = 5;
        changed.NewPatternsPerDay = 2;
        changed.PracticeDifficulties = Difficulties.Medium | Difficulties.Hard;
        changed.IsActive = false;
        changed.Name = "Renamed";
        changed.Verification = VerificationProfile.Fluency;
        Assert.True(await store.UpdateProblemSetSettingsAsync(changed, Token));
        Assert.False(await store.UpdateProblemSetSettingsAsync(new ProblemSet { Id = 99, Slug = "none", Name = "None" }, Token));

        var saved = Assert.Single(await store.ListProblemSetsAsync(Token));
        Assert.Equal((5, 2, Difficulties.Medium | Difficulties.Hard, false), (saved.ProblemsPerDay, saved.NewPatternsPerDay, saved.PracticeDifficulties, saved.IsActive));
        Assert.Equal(("Algorithms", VerificationProfile.Algorithmic), (saved.Name, saved.Verification));
    }

    [Fact]
    public async Task The_real_catalogue_gives_a_first_day_plan()
    {
        await using var database = await TestDatabase.CreateAsync();
        await new CatalogueImporter(database.Contexts, new FixedClock(Now), NullLogger<CatalogueImporter>.Instance).ImportAsync(Repo.CataloguePath, Token);
        var clock = new FixedClock(Now);
        var attempts = new EfAttemptStore(database.Contexts);
        var problems = new EfProblemStore(database.Contexts);
        using var runner = Runner.Create();
        var workspace = new Core.Workspace.WorkspaceService(problems, attempts, runner, clock, new Core.Workspace.PauseBroadcast());
        var planner = new PlannerService(new EfPatternStore(database.Contexts), problems, attempts, new EfSettingsStore(database.Contexts), workspace, clock);

        var snapshot = await planner.GetSnapshotAsync(Token);

        // LINQ starts switched off (spec §12.2), so the first day is v1's: one Algorithms section.
        var plan = Assert.Single(snapshot.Plans);
        Assert.Equal(ProblemSet.AlgorithmsSlug, plan.ProblemSet.Slug);
        var item = Assert.Single(plan.Items);
        Assert.Equal("two-pointers", item.Pattern.Pattern.Slug);
        // An Unseen Problem of the preferred difficulty, primary-linked, then by title: Badge Overlap Log is the first
        // Easy Two Pointers title, so the ten-Easy-Problems Catalogue moved it ahead of Gift Pairs.
        Assert.Equal("badge-overlap-log", item.Problem!.Slug);
        Assert.Equal(17, snapshot.Patterns.Count(p => p.ProblemSet.Slug == ProblemSet.AlgorithmsSlug));
        Assert.Equal(0, plan.UnstartedWithoutProblems); // The Catalogue has problems for every Pattern.
    }

    [Fact]
    public async Task A_later_catalogue_fills_in_a_missing_brute_force_but_never_replaces_one()
    {
        await using var database = await TestDatabase.CreateAsync();
        await ImportAsync(database, Catalogue(("p1", ["a"]), ("p2", ["a"])));
        await using (var db = await database.Contexts.CreateDbContextAsync(Token))
        {
            (await db.Problems.SingleAsync(p => p.Slug == "p2", Token)).BruteForceSolution = "mine";
            await db.SaveChangesAsync(Token);
        }

        var later = Catalogue(("p1", ["a"]), ("p2", ["a"]));
        foreach (var problem in later.Problems)
        {
            problem.BruteForceSolution = new MultilineText("from the file");
        }

        await ImportAsync(database, later);

        await using var check = await database.Contexts.CreateDbContextAsync(Token);
        Assert.Equal("from the file", (await check.Problems.SingleAsync(p => p.Slug == "p1", Token)).BruteForceSolution);
        Assert.Equal("mine", (await check.Problems.SingleAsync(p => p.Slug == "p2", Token)).BruteForceSolution);
    }

    private static async Task<CatalogueImportReport> ImportAsync(TestDatabase database, CatalogueFile file) =>
        await new CatalogueImporter(database.Contexts, new FixedClock(Now), NullLogger<CatalogueImporter>.Instance).ImportAsync(file, Token);

    /// <summary>Patterns a, b and c, plus valid Problems linked to the given Pattern slugs.</summary>
    private static CatalogueFile Catalogue(params (string Slug, string[] Patterns)[] problems) => new()
    {
        Patterns =
        [
            new CataloguePattern { Slug = "a", Name = "A", TeachingOrder = 1 },
            new CataloguePattern { Slug = "b", Name = "B", TeachingOrder = 2 },
            new CataloguePattern { Slug = "c", Name = "C", TeachingOrder = 3 },
        ],
        Problems = problems.Select(p => new CatalogueProblem
        {
            Slug = p.Slug,
            Title = p.Slug,
            Difficulty = Difficulty.Easy,
            Patterns = [.. p.Patterns],
            Statement = new MultilineText("Add one."),
            Signature = new ProblemSignature { MethodName = "Solve", ReturnType = "int", Parameters = [new SignatureParameter("x", "int")] },
            ReferenceSolution = new MultilineText("public class Solution { public int Solve(int x) => x + 1; }"),
            TestCases =
            [
                new CatalogueTestCase { Input = Json("[1]"), Expected = Json("2") },
                new CatalogueTestCase { Input = Json("[2]"), Expected = Json("3"), Hidden = true },
            ],
        }).ToList(),
    };

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static async Task<Dictionary<string, int>> PatternIdsAsync(TestDatabase database)
    {
        await using var db = await database.Contexts.CreateDbContextAsync(Token);
        return await db.Patterns.ToDictionaryAsync(p => p.Slug, p => p.Id, Token);
    }

    private static async Task<Dictionary<string, int>> ProblemIdsAsync(TestDatabase database)
    {
        await using var db = await database.Contexts.CreateDbContextAsync(Token);
        return await db.Problems.ToDictionaryAsync(p => p.Slug, p => p.Id, Token);
    }

    private static async Task<List<int>> LinksAsync(LeetCoachDbContext db, int problemId) =>
        (await db.Set<ProblemPattern>().Where(l => l.ProblemId == problemId).ToListAsync(Token))
            .OrderBy(l => l.Position)
            .Select(l => l.PatternId)
            .ToList();
}
