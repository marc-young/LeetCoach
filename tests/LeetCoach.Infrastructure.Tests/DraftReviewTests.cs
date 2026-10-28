using LeetCoach.Core.Generation;
using LeetCoach.Core.Problems;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>The Drafts view's actions (spec §8.3) against the database and the real judge.</summary>
public sealed class DraftReviewTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Rejecting_needs_a_reason_and_a_draft_is_reviewed_only_once()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var draft = await GenerateAsync(world);
        var review = world.Review();

        var noReason = await review.RejectAsync(draft.Id, "  ", Token);
        var rejected = await review.RejectAsync(draft.Id, "The story is confusing.", Token);
        var acceptedAfter = await review.AcceptAsync(draft.Id, Token);

        Assert.False(noReason.Succeeded);
        Assert.True(rejected.Succeeded);
        Assert.False(acceptedAfter.Succeeded);
        var listing = (await review.ListAsync(Token)).Single(l => l.Id == draft.Id);
        Assert.Equal(ProblemStatus.Rejected, listing.Status);
        Assert.Equal("The story is confusing.", listing.RejectionReason);
        Assert.Equal(world.Clock.UtcNow, listing.ReviewedAt);
    }

    [Fact]
    public async Task Accepting_a_draft_moves_it_out_of_the_drafts()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var draft = await GenerateAsync(world);
        var review = world.Review();

        var accepted = await review.AcceptAsync(draft.Id, Token);

        Assert.True(accepted.Succeeded, accepted.Error);
        var listing = (await review.ListAsync(Token)).Single(l => l.Id == draft.Id);
        Assert.Equal(ProblemStatus.Accepted, listing.Status);
        Assert.Equal(world.Clock.UtcNow, listing.ReviewedAt);
        Assert.Equal(ProblemStatus.Accepted, (await review.GetAsync(draft.Slug, Token))!.Status);
    }

    [Fact]
    public async Task Editing_only_the_wording_saves_without_running_the_judge_and_can_accept()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var draft = await GenerateAsync(world);
        var edited = (await world.Problems.GetBySlugAsync(draft.Slug, Token))!.Clone();
        edited.Title = "Steadiest Signal";
        edited.ExpectedMinutes = 12;
        edited.Hints[0].Text = "Think about neighbours.";
        var progress = new List<string>();

        var result = await world.Review().SaveAsync(edited, accept: true, new ListProgress(progress), Token);

        Assert.True(result.Succeeded, result.Error + string.Join(" | ", result.Details));
        Assert.Empty(progress);
        Assert.Equal(ProblemStatus.Accepted, result.Problem!.Status);
        Assert.Equal("Steadiest Signal", result.Problem.Title);
        Assert.Equal(12, result.Problem.ExpectedMinutes);
        Assert.Equal("Think about neighbours.", result.Problem.Hints.OrderBy(h => h.Order).First().Text);
    }

    [Fact]
    public async Task Editing_a_test_case_reverifies_and_a_wrong_edit_is_not_saved()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var draft = await GenerateAsync(world);
        var stored = (await world.Problems.GetBySlugAsync(draft.Slug, Token))!;

        var wrong = stored.Clone();
        wrong.TestCases.First(t => !t.IsHidden).ExpectedJson = "99";
        var rejected = await world.Review().SaveAsync(wrong, accept: true, null, Token);

        var added = stored.Clone();
        added.TestCases.Add(new TestCase { Order = 100, InputJson = "[[4,4,4,4,4]]", ExpectedJson = "5", IsHidden = true });
        var saved = await world.Review().SaveAsync(added, accept: false, null, Token);

        Assert.False(rejected.Succeeded);
        Assert.Contains(rejected.Details, d => d.Contains("expected output is 99", StringComparison.Ordinal));
        Assert.Equal(ProblemStatus.Draft, (await world.Problems.GetBySlugAsync(draft.Slug, Token))!.Status);

        Assert.True(saved.Succeeded, saved.Error + string.Join(" | ", saved.Details));
        var reloaded = saved.Problem!;
        Assert.Equal(stored.TestCases.Count + 1, reloaded.TestCases.Count);
        Assert.Equal(Enumerable.Range(1, reloaded.TestCases.Count), reloaded.TestCases.OrderBy(t => t.Order).Select(t => t.Order));
        Assert.Equal("150000", reloaded.TestCases.Single(t => t.IsLarge).ExpectedJson);
        Assert.Equal(ProblemStatus.Draft, reloaded.Status);
    }

    [Fact]
    public async Task An_accepted_problem_can_no_longer_be_edited_as_a_draft()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var draft = await GenerateAsync(world);
        await world.Review().AcceptAsync(draft.Id, Token);
        var edited = (await world.Problems.GetBySlugAsync(draft.Slug, Token))!.Clone();
        edited.Title = "Changed";

        var result = await world.Review().SaveAsync(edited, accept: false, null, Token);

        Assert.False(result.Succeeded);
        Assert.Equal("Steady Signal", (await world.Problems.GetBySlugAsync(draft.Slug, Token))!.Title);
    }

    [Fact]
    public async Task Drafts_with_the_same_slug_are_numbered()
    {
        await using var world = await GenerationWorld.CreateAsync();

        var first = await GenerateAsync(world);
        var second = await GenerateAsync(world);
        var collision = first.Clone();
        collision.Slug = "quiet-stretch";
        var third = await world.Drafts.AddDraftAsync(collision, Token);

        Assert.Equal("steady-signal", first.Slug);
        Assert.Equal("steady-signal-2", second.Slug);
        Assert.Equal("quiet-stretch-2", third.Slug);
    }

    [Fact]
    public async Task Recent_rejection_reasons_are_newest_first_and_follow_merged_patterns()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var review = world.Review();
        foreach (var reason in new[] { "First reason.", "Second reason.", "Third reason." })
        {
            var draft = await GenerateAsync(world);
            world.Clock.UtcNow = world.Clock.UtcNow.AddMinutes(1);
            Assert.True((await review.RejectAsync(draft.Id, reason, Token)).Succeeded);
        }

        var source = await world.PatternAsync("sliding-window");
        var target = await world.PatternAsync("two-pointers");
        Assert.Null(await world.Patterns.MergeAsync(source.Id, target.Id, Token));
        var patterns = await world.Patterns.ListAsync(Token);

        var reasons = GenerationService.RecentRejectionReasons(
            await world.Drafts.ListAsync(Token), target.Id, Core.Planning.Planner.PatternResolver(patterns));

        Assert.Equal(["Third reason.", "Second reason.", "First reason."], reasons);
    }

    private static async Task<Problem> GenerateAsync(GenerationWorld world)
    {
        var pattern = await world.PatternAsync("sliding-window");
        var result = await world.Service(new ScriptedGenerator(ScriptedGenerator.Reply(Drafts.LongestRun())))
            .GenerateAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), null, Token);
        return result.Problem ?? throw new InvalidOperationException(result.Error);
    }

    private sealed class ListProgress(List<string> messages) : IProgress<string>
    {
        public void Report(string value) => messages.Add(value);
    }
}
