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
