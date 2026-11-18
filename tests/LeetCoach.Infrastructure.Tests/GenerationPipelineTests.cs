using LeetCoach.Core.Generation;
using LeetCoach.Core.Planning;
using LeetCoach.Core.Problems;
using LeetCoach.Core.Workspace;
using LeetCoach.Infrastructure.Catalogue;
using Microsoft.Extensions.Logging.Abstractions;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>
/// The generation pipeline (spec §8.2) with fixed drafts in place of Claude, and everything else real: validation,
/// the judge, the database, review, the Daily Plan and the Catalogue export.
/// </summary>
public sealed class GenerationPipelineTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_generated_linq_problem_is_verified_accepted_planned_in_its_section_and_exported()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var linq = (await world.Patterns.ListProblemSetsAsync(Token)).Single(s => s.Slug == "linq");

        // A new LINQ Pattern, first in LINQ's teaching order and with no problems, so the plan can only introduce it with a generated one.
        var fresh = (await world.Patterns.AddAsync(new Pattern { Slug = "linq-fresh", Name = "Fresh operators", TeachingOrder = 0, ProblemSetId = linq.Id }, Token))!;
        var generator = new ScriptedGenerator(ScriptedGenerator.Reply(Drafts.OverdueLoans("linq-fresh")));
        var progress = new List<string>();

        var result = await world.Service(generator).GenerateAsync(new GenerationOrder(fresh.Id, Difficulty.Easy, null), new ListProgress(progress), Token);

        // Verified by the Fluency profile (spec §12.3): Answer Rules and a Plain Solution, no large cases, a flat Time Limit.
        Assert.True(result.Succeeded, result.Error + string.Join(" | ", result.Details));
        var draft = result.Problem!;
        Assert.Equal(ProblemStatus.Draft, draft.Status);
        Assert.Equal(AnswerRules.NoLoops, draft.AnswerRules);
        Assert.Equal(Drafts.OverduePlain, draft.PlainSolution);
        Assert.Equal("public record Loan(string Member, string Title, int DaysOut);", draft.ProvidedTypes);
        Assert.Null(draft.BruteForceSolution);
        Assert.DoesNotContain(draft.TestCases, t => t.IsLarge);
        Assert.Equal(ProblemVerifier.MinTimeLimitMs, draft.TimeLimitMs);
        Assert.Contains(progress, p => p.Contains("Plain Solution", StringComparison.Ordinal));

        // The request told the generator which Problem Set, so it used the Fluency prompt and schema.
        var request = Assert.Single(generator.Calls).Request;
        Assert.Equal(VerificationProfile.Fluency, request.Profile);
        Assert.Equal("linq", request.ProblemSet!.Slug);
        Assert.NotEmpty(request.OtherPatterns);
        Assert.All(request.OtherPatterns, p => Assert.Equal(linq.Id, p.ProblemSetId));

        // Stored with its Fluency fields.
        var stored = (await world.Problems.GetBySlugAsync(draft.Slug, Token))!;
        Assert.Equal(AnswerRules.NoLoops, stored.AnswerRules);
        Assert.Equal(draft.ProvidedTypes, stored.ProvidedTypes);
        Assert.Equal(draft.PlainSolution, stored.PlainSolution);

        // Accepted: the LINQ section of the plan introduces its Pattern with it.
        Assert.True((await world.Review().AcceptAsync(draft.Id, Token)).Succeeded);
        var planner = await PlannerAsync(world, "linq");
        var item = Assert.Single((await planner.GetSnapshotAsync(Token)).PlanFor(linq.Id)!.Items, i => i.Pattern.Pattern.Id == fresh.Id);
        Assert.Equal(draft.Id, item.Problem!.Id);
        Assert.Equal(ProblemChoice.Unseen, item.Choice);

        // Exported with its Fluency fields.
        var path = Path.Combine(Path.GetTempPath(), "LeetCoach.Tests", $"pipeline-linq-{Guid.NewGuid():N}.json");
        try
        {
            var exporter = new CatalogueExporter(world.Database.Contexts, new CatalogueLocations(Repo.CataloguePath, path), NullLogger<CatalogueExporter>.Instance);
            var export = await exporter.ExportAsync(Token);
            Assert.True(export.Succeeded, export.Error);
            using var file = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(path, Token));
            var exported = file.RootElement.GetProperty("problems").EnumerateArray().Single(p => p.GetProperty("slug").GetString() == draft.Slug);
            Assert.Equal("NoLoops", exported.GetProperty("answerRules")[0].GetString());
            Assert.True(exported.TryGetProperty("plainSolution", out _));
            Assert.True(exported.TryGetProperty("providedTypes", out _));
            Assert.False(exported.TryGetProperty("bruteForceSolution", out _));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_linq_draft_whose_plain_solution_keeps_the_rules_is_sent_back_and_the_repaired_draft_is_stored()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var pattern = await world.PatternAsync("linq-filtering-projection");
        var good = Drafts.OverdueLoans();
        var unconstrained = good with { PlainSolution = Drafts.OverdueReference.Replace("loan =>", "l =>", StringComparison.Ordinal).Replace("loan.", "l.", StringComparison.Ordinal) };
        var generator = new ScriptedGenerator(ScriptedGenerator.Reply(unconstrained), ScriptedGenerator.Reply(good));

        var result = await world.Service(generator).GenerateAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), null, Token);

        Assert.True(result.Succeeded, result.Error + string.Join(" | ", result.Details));
        Assert.Equal(2, generator.Calls.Count);
        var repair = Assert.Single(generator.Calls[1].Repairs);
        Assert.Contains(repair.Errors, e => e.Contains("Plain Solution satisfies every Answer Rule", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_linq_draft_without_answer_rules_costs_a_repair_and_names_the_choices()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var pattern = await world.PatternAsync("linq-filtering-projection");
        var generator = new ScriptedGenerator(ScriptedGenerator.Reply(Drafts.OverdueLoans() with { AnswerRules = [] }), ScriptedGenerator.Reply(Drafts.OverdueLoans()));

        var result = await world.Service(generator).GenerateAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), null, Token);

        Assert.True(result.Succeeded, result.Error + string.Join(" | ", result.Details));
        var repair = Assert.Single(generator.Calls[1].Repairs);
        Assert.Contains(repair.Errors, e => e.Contains("`answerRules` is empty", StringComparison.Ordinal) && e.Contains("NoLoops", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_algorithms_draft_is_not_verified_by_the_fluency_profile_or_the_reverse()
    {
        // An Algorithmic draft (large cases, a Brute Force) for a LINQ Pattern fails as a LINQ draft: it has no rules or Plain Solution.
        await using var world = await GenerationWorld.CreateAsync();
        var linqPattern = await world.PatternAsync("linq-filtering-projection");
        var generator = new ScriptedGenerator(ScriptedGenerator.Reply(Drafts.LongestRun("linq-filtering-projection")));

        var result = await world.Service(generator).GenerateAsync(new GenerationOrder(linqPattern.Id, Difficulty.Easy, null), null, Token);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Details, d => d.Contains("`plainSolution` is empty", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_model_is_only_offered_patterns_from_the_same_problem_set()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var generator = new ScriptedGenerator(ScriptedGenerator.Reply(Drafts.LongestRun()));

        await world.Service(generator).GenerateAsync(new GenerationOrder((await world.PatternAsync("sliding-window")).Id, Difficulty.Easy, null), null, Token);

        var offered = Assert.Single(generator.Calls).Request.OtherPatterns;
        Assert.NotEmpty(offered);
        Assert.All(offered, p => Assert.Equal(ProblemSet.AlgorithmsId, p.ProblemSetId));
    }

    [Fact]
    public async Task A_generated_problem_is_verified_accepted_planned_and_exported()
    {
        await using var world = await GenerationWorld.CreateAsync();

        // A new Pattern, first in the teaching order and with no problems, so the plan can only introduce it with a generated one.
        var fresh = (await world.Patterns.AddAsync(new Pattern { Slug = "fresh", Name = "Fresh", TeachingOrder = 0 }, Token))!;
        var generator = new ScriptedGenerator(ScriptedGenerator.Reply(Drafts.LongestRun("fresh")));
        var progress = new List<string>();

        var result = await world.Service(generator).GenerateAsync(
            new GenerationOrder(fresh.Id, Difficulty.Easy, "Something about sensors"), new ListProgress(progress), Token);

        // Generated and verified, but only a Draft: not offered for practice yet.
        Assert.True(result.Succeeded, result.Error + string.Join(" | ", result.Details));
        var draft = result.Problem!;
        Assert.Equal(ProblemStatus.Draft, draft.Status);
        Assert.Equal(ProblemSource.Generated, draft.Source);
        Assert.Equal("150000", draft.TestCases.Single(t => t.IsLarge).ExpectedJson);
        Assert.Contains(progress, p => p.Contains("brute force", StringComparison.OrdinalIgnoreCase));
        var request = Assert.Single(generator.Calls).Request;
        Assert.Equal("Something about sensors", request.Description);
        Assert.DoesNotContain(request.OtherPatterns, p => p.Id == fresh.Id);
        Assert.DoesNotContain(await world.Problems.ListAcceptedAsync(Token), p => p.Id == draft.Id);

        var planner = await PlannerAsync(world);
        Assert.DoesNotContain((await planner.GetSnapshotAsync(Token)).PlanFor(ProblemSet.AlgorithmsId)!.Items, i => i.Problem?.Id == draft.Id);

        // Accepted: it joins the Catalogue, so the plan introduces its Pattern with it.
        Assert.True((await world.Review().AcceptAsync(draft.Id, Token)).Succeeded);
        var plan = (await planner.GetSnapshotAsync(Token)).PlanFor(ProblemSet.AlgorithmsId)!;
        var item = Assert.Single(plan.Items, i => i.Pattern.Pattern.Id == fresh.Id);
        Assert.Equal(draft.Id, item.Problem!.Id);
        Assert.Equal(ProblemChoice.Unseen, item.Choice);

        // Exported to the Catalogue file.
        var path = Path.Combine(Path.GetTempPath(), "LeetCoach.Tests", $"pipeline-{Guid.NewGuid():N}.json");
        try
        {
            var exporter = new CatalogueExporter(world.Database.Contexts, new CatalogueLocations(Repo.CataloguePath, path), NullLogger<CatalogueExporter>.Instance);
            var export = await exporter.ExportAsync(Token);
            Assert.True(export.Succeeded, export.Error);
            Assert.Contains($"\"slug\": \"{draft.Slug}\"", await File.ReadAllTextAsync(path, Token), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_wrong_expected_value_is_sent_back_and_the_repaired_draft_is_stored()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var pattern = await world.PatternAsync("sliding-window");
        var good = Drafts.LongestRun();
        var wrong = good with { VisibleTestCases = [new("[[1,1,2]]", "3"), good.VisibleTestCases[1]] };
        var generator = new ScriptedGenerator(ScriptedGenerator.Reply(wrong), ScriptedGenerator.Reply(good));

        var result = await world.Service(generator).GenerateAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), null, Token);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(2, generator.Calls.Count);
        var repair = Assert.Single(generator.Calls[1].Repairs);
        Assert.Contains(repair.Errors, e => e.Contains("Visible test case 1", StringComparison.Ordinal) && e.Contains("expected output is 3", StringComparison.Ordinal));
        Assert.Contains("Steady Signal", repair.ReplyJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_draft_that_stays_broken_gives_up_after_two_repairs_and_stores_nothing()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var pattern = await world.PatternAsync("sliding-window");
        var broken = Drafts.LongestRun() with { Hints = [] };
        var generator = new ScriptedGenerator(ScriptedGenerator.Reply(broken));
        var before = (await world.Drafts.ListAsync(Token)).Count;

        var result = await world.Service(generator).GenerateAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), null, Token);

        Assert.False(result.Succeeded);
        Assert.Equal(1 + GenerationService.MaxRepairs, generator.Calls.Count);
        Assert.Equal(GenerationService.MaxRepairs, generator.Calls[^1].Repairs.Count);
        Assert.Contains("Gave up after 2 repairs", result.Error, StringComparison.Ordinal);
        Assert.Contains(result.Details, d => d.Contains("`hints`", StringComparison.Ordinal));
        Assert.Equal(before, (await world.Drafts.ListAsync(Token)).Count);
    }

    [Fact]
    public async Task An_unreadable_reply_is_repaired_but_an_api_failure_is_not_retried()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var pattern = await world.PatternAsync("sliding-window");

        var malformedThenGood = new ScriptedGenerator(GeneratorReply.Malformed("{\"title\":", "cut off"), ScriptedGenerator.Reply(Drafts.LongestRun()));
        var repaired = await world.Service(malformedThenGood).GenerateAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), null, Token);
        var failing = new ScriptedGenerator(GeneratorReply.Failed("Anthropic rejected the API key."));
        var failed = await world.Service(failing).GenerateAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), null, Token);

        Assert.True(repaired.Succeeded, repaired.Error);
        Assert.Equal("cut off", Assert.Single(malformedThenGood.Calls[1].Repairs).Errors.Single());
        Assert.False(failed.Succeeded);
        Assert.Equal("Anthropic rejected the API key.", failed.Error);
        Assert.Single(failing.Calls);
    }

    [Fact]
    public async Task Without_an_api_key_generation_explains_itself_and_never_calls_the_generator()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var pattern = await world.PatternAsync("sliding-window");
        var generator = new ScriptedGenerator(ScriptedGenerator.Reply(Drafts.LongestRun())) { UnavailableReason = "No key." };

        var result = await world.Service(generator).GenerateAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), null, Token);

        Assert.Equal("No key.", result.Error);
        Assert.Empty(generator.Calls);
    }

    [Fact]
    public async Task The_request_carries_existing_titles_and_recent_rejection_reasons_for_the_pattern()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var pattern = await world.PatternAsync("sliding-window");
        var first = new ScriptedGenerator(ScriptedGenerator.Reply(Drafts.LongestRun()));
        var stored = (await world.Service(first).GenerateAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), null, Token)).Problem!;
        Assert.True((await world.Review().RejectAsync(stored.Id, "Too close to Max Consecutive Ones.", Token)).Succeeded);

        var second = new ScriptedGenerator(ScriptedGenerator.Reply(Drafts.LongestRun() with { Title = "Another Run" }));
        var result = await world.Service(second).GenerateAsync(new GenerationOrder(pattern.Id, Difficulty.Medium, null), null, Token);

        var request = Assert.Single(second.Calls).Request;
        Assert.Equal(["Too close to Max Consecutive Ones."], request.RecentRejectionReasons);
        Assert.Contains("Quiet Stretch", request.ExistingTitles);
        Assert.DoesNotContain("Steady Signal", request.ExistingTitles);
        Assert.Equal(Difficulty.Medium, result.Problem!.Difficulty);
    }

    [Fact]
    public async Task A_draft_cannot_be_practised_until_it_is_accepted()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var pattern = await world.PatternAsync("sliding-window");
        var stored = (await world.Service(new ScriptedGenerator(ScriptedGenerator.Reply(Drafts.LongestRun())))
            .GenerateAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), null, Token)).Problem!;
        var workspace = new WorkspaceService(world.Problems, world.Attempts, world.Runner, world.Clock, new PauseBroadcast());

        var refused = await workspace.StartAttemptAsync((await world.Problems.GetBySlugAsync(stored.Slug, Token))!, null, "code", Token);
        await world.Review().AcceptAsync(stored.Id, Token);
        var started = await workspace.StartAttemptAsync((await world.Problems.GetBySlugAsync(stored.Slug, Token))!, null, "code", Token);

        Assert.False(refused.Succeeded);
        Assert.True(started.Succeeded);
    }

    // Spec §13.7, §13.11 slice 3. Expected values below were worked out by hand from SqlDrafts.RepeatCustomers: a customer is
    // a repeat customer with two or more orders. Its cases have customers with 1, 3 or 4 orders only, so:
    //   "needs three orders" (> 2) gives the Reference Solution's rows on every case, and is not caught;
    //   "counts the only order" (>= 1) returns single-order customers too, so every case with one fails it;
    //   the pair join returns a customer once per other order (3 orders -> 6 rows), so Visible test case 1 fails it.
    // The repair adds Hidden test case 7, Mo with 2 orders and Ned with 1 (expected: Mo): "> 2" returns nothing there.

    [Fact]
    public async Task A_generated_sql_problem_is_repaired_to_catch_a_mistake_then_accepted_planned_in_its_section_and_exported()
    {
        SqlJudge.SkipUnlessAvailable();
        await using var world = await GenerationWorld.CreateAsync();
        var sql = (await world.Patterns.ListProblemSetsAsync(Token)).Single(s => s.Slug == "sql");

        // A new SQL Pattern, first in SQL's teaching order and with no problems, so the plan can only introduce it with this one.
        var fresh = (await world.Patterns.AddAsync(new Pattern { Slug = "sql-fresh", Name = "Fresh queries", TeachingOrder = 0, ProblemSetId = sql.Id }, Token))!;
        var generator = new ScriptedGenerator(
            ScriptedGenerator.Reply(SqlDrafts.RepeatCustomers("sql-fresh")),
            ScriptedGenerator.Reply(SqlDrafts.RepeatCustomersRepaired("sql-fresh")));
        var progress = new List<string>();

        var result = await world.Service(generator).GenerateAsync(new GenerationOrder(fresh.Id, Difficulty.Easy, null), new ListProgress(progress), Token);

        // Round 1 failed on the uncaught mistake only; round 2's request carried that error; round 2 verified.
        Assert.True(result.Succeeded, result.Error + string.Join(" | ", result.Details));
        Assert.Equal(2, generator.Calls.Count);
        Assert.Equal(VerificationProfile.Relational, generator.Calls[0].Request.Profile);
        Assert.Empty(generator.Calls[0].Repairs);
        var repair = Assert.Single(generator.Calls[1].Repairs);
        var error = Assert.Single(repair.Errors);
        Assert.Contains("Plausible Mistake 2 (“Needs three orders instead of two.”) passes every hidden Test Case", error, StringComparison.Ordinal);
        Assert.Contains(progress, p => p.StartsWith("Verification failed: Plausible Mistake 2", StringComparison.Ordinal));
        Assert.Contains(progress, p => p.Contains("hidden cases catch every Plausible Mistake", StringComparison.Ordinal));

        var draft = result.Problem!;
        Assert.Equal(ProblemStatus.Draft, draft.Status);
        Assert.Equal(ProblemSignature.SqlQuery, draft.Signature);
        Assert.Equal(ProblemVerifier.MinTimeLimitMs, draft.TimeLimitMs);
        Assert.Equal(7, draft.TestCases.Count(t => t.IsHidden));
        Assert.Equal(3, draft.PlausibleMistakes.Count);
        Assert.Contains(draft.PlausibleMistakes, m => DraftValidator.SameQuery(m.Query, SqlDrafts.ThresholdQuery));
        var stored = (await world.Problems.GetBySlugAsync(draft.Slug, Token))!;
        Assert.Equal(SqlDrafts.Schema, stored.Schema);
        Assert.Equal(SqlDrafts.Alternative, stored.AlternativeSolution);
        Assert.Equal(3, stored.PlausibleMistakes.Count);

        // Not offered until accepted; then the SQL section of the plan introduces its Pattern with it.
        var planner = await PlannerAsync(world, "sql");
        Assert.DoesNotContain((await planner.GetSnapshotAsync(Token)).PlanFor(sql.Id)!.Items, i => i.Problem?.Id == draft.Id);
        Assert.True((await world.Review().AcceptAsync(draft.Id, Token)).Succeeded);
        var item = Assert.Single((await planner.GetSnapshotAsync(Token)).PlanFor(sql.Id)!.Items, i => i.Pattern.Pattern.Id == fresh.Id);
        Assert.Equal(draft.Id, item.Problem!.Id);
        Assert.Equal(ProblemChoice.Unseen, item.Choice);

        // Exported with a schema in place of a signature, and both kinds of evidence.
        var path = Path.Combine(Path.GetTempPath(), "LeetCoach.Tests", $"pipeline-sql-{Guid.NewGuid():N}.json");
        try
        {
            var exporter = new CatalogueExporter(world.Database.Contexts, new CatalogueLocations(Repo.CataloguePath, path), NullLogger<CatalogueExporter>.Instance);
            var export = await exporter.ExportAsync(Token);
            Assert.True(export.Succeeded, export.Error);
            using var file = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(path, Token));
            var exported = file.RootElement.GetProperty("problems").EnumerateArray().Single(p => p.GetProperty("slug").GetString() == draft.Slug);
            Assert.True(exported.TryGetProperty("schema", out _));
            Assert.True(exported.TryGetProperty("alternativeSolution", out _));
            Assert.Equal(3, exported.GetProperty("plausibleMistakes").GetArrayLength());
            Assert.False(exported.TryGetProperty("signature", out _));
            Assert.False(exported.TryGetProperty("bruteForceSolution", out _));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_repair_that_drops_or_rewrites_the_uncaught_mistake_is_refused_and_the_pipeline_gives_up()
    {
        SqlJudge.SkipUnlessAvailable();
        await using var world = await GenerationWorld.CreateAsync();
        var pattern = await world.PatternAsync("sql-aggregation");
        var first = SqlDrafts.RepeatCustomers();

        // Round 2 swaps the uncaught "> 2" mistake for another one rather than adding a case that catches it.
        var swapped = new PlausibleMistake("SELECT customer FROM Orders GROUP BY customer HAVING COUNT(*) > 3;", "Needs four orders instead of two.");
        var dodged = first with { PlausibleMistakes = [SqlDrafts.SinglesMistake, swapped, SqlDrafts.DuplicatesMistake] };
        var generator = new ScriptedGenerator(ScriptedGenerator.Reply(first), ScriptedGenerator.Reply(dodged));
        var before = (await world.Drafts.ListAsync(Token)).Count;

        var result = await world.Service(generator).GenerateAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), null, Token);

        Assert.False(result.Succeeded);
        Assert.Equal(1 + GenerationService.MaxRepairs, generator.Calls.Count);
        Assert.Contains("Gave up after 2 repairs", result.Error, StringComparison.Ordinal);
        var round3 = generator.Calls[2].Repairs;
        Assert.Equal(2, round3.Count);
        Assert.Contains("passes every hidden Test Case", Assert.Single(round3[0].Errors), StringComparison.Ordinal);
        var dropped = Assert.Single(round3[1].Errors);
        Assert.Contains("“Needs three orders instead of two.” is missing or changed", dropped, StringComparison.Ordinal);
        Assert.Contains(SqlDrafts.ThresholdQuery, dropped, StringComparison.Ordinal);
        Assert.Equal(dropped, Assert.Single(result.Details));
        Assert.Equal(before, (await world.Drafts.ListAsync(Token)).Count);
    }

    [Fact]
    public async Task A_mistake_that_only_refers_to_a_column_the_schema_lacks_is_not_counted_as_caught()
    {
        SqlJudge.SkipUnlessAvailable();
        await using var world = await GenerationWorld.CreateAsync();
        var pattern = await world.PatternAsync("sql-aggregation");

        // Msg 207 (invalid column name) fails every case, including hidden ones, but that is not the data catching it.
        var renamed = new PlausibleMistake("SELECT buyer FROM Orders GROUP BY buyer HAVING COUNT(*) > 1;", "Reads the wrong column.");
        var draft = SqlDrafts.RepeatCustomersRepaired() with { PlausibleMistakes = [SqlDrafts.SinglesMistake, renamed, SqlDrafts.DuplicatesMistake] };
        var generator = new ScriptedGenerator(ScriptedGenerator.Reply(draft));

        var result = await world.Service(generator).GenerateAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), null, Token);

        Assert.False(result.Succeeded);
        var error = Assert.Single(generator.Calls[1].Repairs[0].Errors);
        Assert.Contains("Plausible Mistake 2 (“Reads the wrong column.”) refers to a name the schema doesn't have", error, StringComparison.Ordinal);
        Assert.Contains("Msg 207", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_alternative_solution_that_disagrees_is_sent_back_naming_the_case_and_the_repaired_draft_is_stored()
    {
        SqlJudge.SkipUnlessAvailable();
        await using var world = await GenerationWorld.CreateAsync();
        var pattern = await world.PatternAsync("sql-aggregation");

        // ">= 3" agrees on every case except Hidden test case 7 (Mo has two orders), where the Reference Solution returns Mo.
        var wrong = SqlDrafts.RepeatCustomersRepaired() with { AlternativeSolution = "SELECT customer FROM Orders GROUP BY customer HAVING COUNT(*) >= 3;" };
        var generator = new ScriptedGenerator(ScriptedGenerator.Reply(wrong), ScriptedGenerator.Reply(SqlDrafts.RepeatCustomersRepaired()));

        var result = await world.Service(generator).GenerateAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), null, Token);

        Assert.True(result.Succeeded, result.Error + string.Join(" | ", result.Details));
        Assert.Equal(2, generator.Calls.Count);
        var error = Assert.Single(Assert.Single(generator.Calls[1].Repairs).Errors);
        Assert.StartsWith("The Alternative Solution disagrees on Hidden test case 7", error, StringComparison.Ordinal);
        Assert.Equal(SqlDrafts.Alternative, result.Problem!.AlternativeSolution);
    }

    [Fact]
    public async Task Without_a_sql_server_generation_for_a_sql_pattern_explains_itself_and_never_calls_the_generator()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var sqlPattern = await world.PatternAsync("sql-aggregation");
        var algorithmsPattern = await world.PatternAsync("sliding-window");
        var engine = new FakeSqlEngine { UnavailableReason = "No SQL Server is installed." };
        var generator = new ScriptedGenerator(ScriptedGenerator.Reply(SqlDrafts.RepeatCustomers()));
        var service = new GenerationService(generator, world.Patterns, world.Drafts, world.Verifier, world.Clock, engine);

        var result = await service.GenerateAsync(new GenerationOrder(sqlPattern.Id, Difficulty.Easy, null), null, Token);
        var algorithms = await new GenerationService(new ScriptedGenerator(ScriptedGenerator.Reply(Drafts.LongestRun())), world.Patterns, world.Drafts, world.Verifier, world.Clock, engine)
            .GenerateAsync(new GenerationOrder(algorithmsPattern.Id, Difficulty.Easy, null), null, Token);

        Assert.False(result.Succeeded);
        Assert.Equal("SQL problems can't be generated: their drafts are verified on SQL Server, and no SQL Server is installed.", result.Error);
        Assert.Empty(generator.Calls);

        // Only SQL is switched off.
        Assert.True(algorithms.Succeeded, algorithms.Error);
    }

    private sealed class FakeSqlEngine : Core.Judging.ISqlEngine
    {
        public string? UnavailableReason { get; set; }

        public Task WarmUpAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static async Task<PlannerService> PlannerAsync(GenerationWorld world, string problemSetSlug = ProblemSet.AlgorithmsSlug)
    {
        // Room to introduce every practicable Pattern today, in a Problem Set that is on.
        var problemSet = (await world.Patterns.ListProblemSetsAsync(Token)).Single(s => s.Slug == problemSetSlug);
        problemSet.IsActive = true;
        problemSet.ProblemsPerDay = ProblemSet.MaxProblemsPerDay;
        problemSet.NewPatternsPerDay = ProblemSet.MaxNewPatternsPerDay;
        Assert.True(await world.Patterns.UpdateProblemSetSettingsAsync(problemSet, Token));
        var workspace = new WorkspaceService(world.Problems, world.Attempts, world.Runner, world.Clock, new PauseBroadcast());
        return new PlannerService(world.Patterns, world.Problems, world.Attempts, world.Settings, workspace, world.Clock);
    }

    private sealed class ListProgress(List<string> messages) : IProgress<string>
    {
        public void Report(string value) => messages.Add(value);
    }
}
