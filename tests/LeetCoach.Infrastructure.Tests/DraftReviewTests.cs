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

    [Fact]
    public async Task A_linq_draft_is_found_in_its_problem_set_and_reverified_by_the_fluency_profile()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var draft = await GenerateLinqAsync(world);
        var review = world.Review();
        Assert.Equal("linq", (await review.ProblemSetOfAsync(draft, Token)).Slug);

        // A Plain Solution that keeps the rules proves nothing, so the edit is refused and nothing is saved.
        var unconstrained = (await world.Problems.GetBySlugAsync(draft.Slug, Token))!.Clone();
        unconstrained.PlainSolution = Drafts.OverdueReference.Replace("loan =>", "l =>", StringComparison.Ordinal).Replace("loan.", "l.", StringComparison.Ordinal);
        var refused = await review.SaveAsync(unconstrained, accept: false, null, Token);

        Assert.False(refused.Succeeded);
        Assert.Contains(refused.Details, d => d.Contains("Plain Solution satisfies every Answer Rule", StringComparison.Ordinal));
        Assert.Equal(Drafts.OverduePlain, (await world.Problems.GetBySlugAsync(draft.Slug, Token))!.PlainSolution);
    }

    [Fact]
    public async Task Editing_a_linq_drafts_rules_and_plain_solution_reverifies_and_saves_them()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var draft = await GenerateLinqAsync(world);
        var edited = (await world.Problems.GetBySlugAsync(draft.Slug, Token))!.Clone();
        edited.AnswerRules = AnswerRules.NoLoops | AnswerRules.MethodSyntax | AnswerRules.SingleExpression;
        edited.PlainSolution = Drafts.OverduePlain.Replace("var titles", "var kept", StringComparison.Ordinal).Replace("titles.", "kept.", StringComparison.Ordinal).Replace("return titles", "return kept", StringComparison.Ordinal);
        edited.BruteForceSolution = "public class Solution { }";
        edited.SimilarLeetCodeUrl = "https://leetcode.com/problems/two-sum/";
        var progress = new List<string>();

        var result = await world.Review().SaveAsync(edited, accept: true, new ListProgress(progress), Token);

        Assert.True(result.Succeeded, result.Error + string.Join(" | ", result.Details));
        Assert.Contains(progress, p => p.Contains("Plain Solution", StringComparison.Ordinal));
        var stored = (await world.Problems.GetBySlugAsync(draft.Slug, Token))!;
        Assert.Equal(ProblemStatus.Accepted, stored.Status);
        Assert.Equal(edited.AnswerRules, stored.AnswerRules);
        Assert.Contains("var kept", stored.PlainSolution, StringComparison.Ordinal);
        Assert.Equal(draft.ProvidedTypes, stored.ProvidedTypes);

        // A Fluency Problem never gains a Brute Force or a LeetCode link through an edit.
        Assert.Null(stored.BruteForceSolution);
        Assert.Null(stored.SimilarLeetCodeUrl);
    }

    [Fact]
    public async Task A_linq_draft_refuses_large_cases_and_contradictory_rules_before_running_anything()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var draft = await GenerateLinqAsync(world);
        var withLarge = (await world.Problems.GetBySlugAsync(draft.Slug, Token))!.Clone();
        withLarge.TestCases.Add(new TestCase { Order = 99, GeneratorCode = "return [new Loan[0], 1];", ExpectedJson = "[]", IsHidden = true, IsLarge = true });
        var contradictory = (await world.Problems.GetBySlugAsync(draft.Slug, Token))!.Clone();
        contradictory.AnswerRules = AnswerRules.QuerySyntax | AnswerRules.MethodSyntax;
        var noRules = (await world.Problems.GetBySlugAsync(draft.Slug, Token))!.Clone();
        noRules.AnswerRules = AnswerRules.None;
        var progress = new List<string>();

        var large = await world.Review().SaveAsync(withLarge, accept: false, new ListProgress(progress), Token);
        var both = await world.Review().SaveAsync(contradictory, accept: false, new ListProgress(progress), Token);
        var none = await world.Review().SaveAsync(noRules, accept: false, new ListProgress(progress), Token);

        Assert.Contains(large.Details, d => d.Contains("no large or generated Test Cases", StringComparison.Ordinal));
        Assert.Contains(both.Details, d => d.Contains("can't both be required", StringComparison.Ordinal));
        Assert.Contains(none.Details, d => d.Contains("at least one Answer Rule", StringComparison.Ordinal));
        Assert.Empty(progress);
    }

    [Fact]
    public async Task Editing_a_sql_drafts_mistake_to_one_no_hidden_case_catches_is_refused_and_not_saved()
    {
        SqlJudge.SkipUnlessAvailable();
        await using var world = await GenerationWorld.CreateAsync();
        var draft = await GenerateSqlAsync(world);
        Assert.Equal("sql", (await world.Review().ProblemSetOfAsync(draft, Token)).Slug);
        var edited = (await world.Problems.GetBySlugAsync(draft.Slug, Token))!.Clone();

        // Equivalent to the Reference Solution on every small table, so nothing in the hidden cases can tell it apart.
        edited.PlausibleMistakes =
        [
            edited.PlausibleMistakes[0],
            new PlausibleMistake("SELECT customer FROM Orders GROUP BY customer HAVING COUNT(*) > 1 AND COUNT(*) < 1000;", "Gives up on huge customers."),
            edited.PlausibleMistakes[2],
        ];
        var refused = await world.Review().SaveAsync(edited, accept: false, null, Token);

        Assert.False(refused.Succeeded);
        Assert.Contains(refused.Details, d => d.Contains("Plausible Mistake 2 (“Gives up on huge customers.”) passes every hidden Test Case", StringComparison.Ordinal));
        var stored = (await world.Problems.GetBySlugAsync(draft.Slug, Token))!;
        Assert.Equal(ProblemStatus.Draft, stored.Status);
        Assert.Equal(draft.PlausibleMistakes, stored.PlausibleMistakes);
    }

    [Fact]
    public async Task Editing_a_sql_drafts_alternative_solution_to_a_correct_variant_reverifies_and_saves_it()
    {
        SqlJudge.SkipUnlessAvailable();
        await using var world = await GenerationWorld.CreateAsync();
        var draft = await GenerateSqlAsync(world);
        var edited = (await world.Problems.GetBySlugAsync(draft.Slug, Token))!.Clone();
        const string variant = "SELECT DISTINCT customer FROM Orders o WHERE (SELECT COUNT(*) FROM Orders p WHERE p.customer = o.customer) > 1;";
        edited.AlternativeSolution = variant;
        var progress = new List<string>();

        var saved = await world.Review().SaveAsync(edited, accept: true, new ListProgress(progress), Token);

        Assert.True(saved.Succeeded, saved.Error + string.Join(" | ", saved.Details));
        Assert.Contains(progress, p => p.Contains("Alternative Solution", StringComparison.Ordinal));
        var stored = (await world.Problems.GetBySlugAsync(draft.Slug, Token))!;
        Assert.Equal(ProblemStatus.Accepted, stored.Status);
        Assert.Equal(variant, stored.AlternativeSolution);

        // A wrong variant is refused instead (counts orders, but needs three): it disagrees on the case with a two-order customer.
        var other = await GenerateSqlAsync(world);
        var wrong = (await world.Problems.GetBySlugAsync(other.Slug, Token))!.Clone();
        wrong.AlternativeSolution = "SELECT customer FROM Orders GROUP BY customer HAVING COUNT(*) >= 3;";
        var refused = await world.Review().SaveAsync(wrong, accept: false, null, Token);
        Assert.False(refused.Succeeded);
        Assert.Contains(refused.Details, d => d.StartsWith("The Alternative Solution disagrees on Hidden test case 7", StringComparison.Ordinal));
        Assert.Equal(SqlDrafts.Alternative, (await world.Problems.GetBySlugAsync(other.Slug, Token))!.AlternativeSolution);
    }

    [Fact]
    public async Task An_edit_cannot_change_a_sql_drafts_schema()
    {
        SqlJudge.SkipUnlessAvailable();
        await using var world = await GenerationWorld.CreateAsync();
        var draft = await GenerateSqlAsync(world);
        var edited = (await world.Problems.GetBySlugAsync(draft.Slug, Token))!.Clone();
        edited.Title = "Frequent Buyers";
        edited.Schema = "CREATE TABLE Orders (id int PRIMARY KEY, customer nvarchar(40) NOT NULL, amount int NOT NULL, note nvarchar(10) NULL);";
        var progress = new List<string>();

        var saved = await world.Review().SaveAsync(edited, accept: false, new ListProgress(progress), Token);

        // The wording is saved; the schema stays as stored, and since nothing else changed the judge isn't run.
        Assert.True(saved.Succeeded, saved.Error + string.Join(" | ", saved.Details));
        Assert.Empty(progress);
        var stored = (await world.Problems.GetBySlugAsync(draft.Slug, Token))!;
        Assert.Equal("Frequent Buyers", stored.Title);
        Assert.Equal(SqlDrafts.Schema, stored.Schema);
    }

    private static async Task<Problem> GenerateSqlAsync(GenerationWorld world)
    {
        var pattern = await world.PatternAsync("sql-aggregation");
        var result = await world.Service(new ScriptedGenerator(ScriptedGenerator.Reply(SqlDrafts.RepeatCustomersRepaired())))
            .GenerateAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), null, Token);
        return result.Problem ?? throw new InvalidOperationException(result.Error + string.Join(" | ", result.Details));
    }

    private static async Task<Problem> GenerateLinqAsync(GenerationWorld world)
    {
        var pattern = await world.PatternAsync("linq-filtering-projection");
        var result = await world.Service(new ScriptedGenerator(ScriptedGenerator.Reply(Drafts.OverdueLoans())))
            .GenerateAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), null, Token);
        return result.Problem ?? throw new InvalidOperationException(result.Error + string.Join(" | ", result.Details));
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
