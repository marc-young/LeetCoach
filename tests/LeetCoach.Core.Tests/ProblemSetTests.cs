using LeetCoach.Core.Attempts;
using LeetCoach.Core.Generation;
using LeetCoach.Core.Planning;
using LeetCoach.Core.Problems;
using LeetCoach.Core.Workspace;
using static LeetCoach.Core.Tests.PlannerScenario;

namespace LeetCoach.Core.Tests;

/// <summary>
/// Problem Sets (spec §12.1, §12.2): each has its own section of the Daily Plan, its own settings, teaching order and
/// Weak Pattern ranking, and switching one off never changes a schedule.
/// </summary>
public sealed class ProblemSetTests
{
    private const int LinqId = 2;
    private const int Filtering = 101;
    private const int Flattening = 102;
    private const int FilteringEasy = 201;
    private const int FilteringMedium = 202;
    private const int FlatteningEasy = 203;

    private readonly PlannerScenario _s = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ProblemSetTests()
    {
        _s.Patterns.ProblemSets.Add(new ProblemSet
        {
            Id = LinqId,
            Slug = "linq",
            Name = "LINQ",
            Order = 2,
            Verification = VerificationProfile.Fluency,
            ProblemsPerDay = 1,
            NewPatternsPerDay = 1,
        });
        _s.Patterns.Patterns.AddRange(
        [
            new Pattern { Id = Filtering, Slug = "linq-filtering", Name = "Filtering", ProblemSetId = LinqId, TeachingOrder = 1 },
            new Pattern { Id = Flattening, Slug = "linq-flattening", Name = "Flattening", ProblemSetId = LinqId, TeachingOrder = 2 },
        ]);
        _s.Problems.Problems.AddRange(
        [
            new ProblemSummary(FilteringEasy, "f-easy", "F easy", Difficulty.Easy, 5, ["Filtering"], [Filtering]),
            new ProblemSummary(FilteringMedium, "f-medium", "F medium", Difficulty.Medium, 10, ["Filtering"], [Filtering]),
            new ProblemSummary(FlatteningEasy, "fl-easy", "Fl easy", Difficulty.Easy, 5, ["Flattening"], [Flattening]),
        ]);
    }

    [Fact]
    public async Task Each_active_problem_set_gets_its_own_section_with_its_own_slots()
    {
        var snapshot = await _s.SnapshotAsync();

        Assert.Equal([ProblemSet.AlgorithmsId, LinqId], snapshot.Plans.Select(p => p.ProblemSet.Id));

        // Algorithms plans exactly as it did alone: 3 slots, one new Pattern a day.
        var algorithms = snapshot.PlanFor(ProblemSet.AlgorithmsId)!;
        Assert.Equal(3, algorithms.Slots);
        Assert.Equal(TwoPointers, Assert.Single(algorithms.Items).Pattern.Pattern.Id);

        var linq = snapshot.PlanFor(LinqId)!;
        Assert.Equal(1, linq.Slots);
        var item = Assert.Single(linq.Items);
        Assert.Equal((Filtering, PlanItemKind.NewPattern, FilteringEasy), (item.Pattern.Pattern.Id, item.Kind, item.Problem!.Id));
    }

    [Fact]
    public async Task A_due_review_in_one_problem_set_never_takes_another_sets_slot()
    {
        await _s.SavePlanSettingsAsync(s => s.ProblemsPerDay = 1);
        await _s.PractiseAsync(TwoPointersEasy, Outcome.Failed);
        await _s.PractiseAsync(FilteringEasy, Outcome.Failed);
        _s.AdvanceDays();

        var snapshot = await _s.SnapshotAsync();

        Assert.Equal(TwoPointers, Assert.Single(snapshot.PlanFor(ProblemSet.AlgorithmsId)!.Items).Pattern.Pattern.Id);
        var linq = Assert.Single(snapshot.PlanFor(LinqId)!.Items);
        Assert.Equal((Filtering, PlanItemKind.Review), (linq.Pattern.Pattern.Id, linq.Kind));
    }

    [Fact]
    public async Task Switching_a_problem_set_off_hides_its_section_but_its_schedules_carry_on()
    {
        await _s.PractiseAsync(FilteringEasy, Outcome.Failed);
        Assert.True((await SaveLinqAsync(s => s.IsActive = false)).Succeeded);
        _s.AdvanceDays(3);

        var off = await _s.SnapshotAsync();
        Assert.Null(off.PlanFor(LinqId));
        Assert.Single(off.Plans);
        Assert.DoesNotContain(off.WeakPatterns, w => w.Pattern.Id == Filtering);
        var status = off.Find(Filtering)!;
        Assert.True(status.IsDue);
        Assert.True(status.IsFlaggedWeak);

        Assert.True((await SaveLinqAsync(s => s.IsActive = true)).Succeeded);
        var item = Assert.Single((await _s.SnapshotAsync()).PlanFor(LinqId)!.Items);
        Assert.Equal((Filtering, PlanItemKind.Review, (int?)2), (item.Pattern.Pattern.Id, item.Kind, item.DaysOverdue));
    }

    [Fact]
    public async Task Weak_patterns_are_ranked_within_each_problem_set()
    {
        await _s.PractiseAsync(TwoPointersEasy, Outcome.Clean);
        await _s.PractiseAsync(SlidingWindowEasy, Outcome.Failed);
        await _s.PractiseAsync(FilteringEasy, Outcome.Clean);

        var snapshot = await _s.SnapshotAsync();

        Assert.Equal([(SlidingWindow, 1), (TwoPointers, 2)], snapshot.WeakPatternsIn(ProblemSet.AlgorithmsId).Select(w => (w.Pattern.Id, w.WeakRank!.Value)));
        Assert.Equal([(Filtering, 1)], snapshot.WeakPatternsIn(LinqId).Select(w => (w.Pattern.Id, w.WeakRank!.Value)));
        Assert.Equal([SlidingWindow, TwoPointers, Filtering], snapshot.WeakPatterns.Select(w => w.Pattern.Id));
    }

    [Fact]
    public async Task Each_problem_set_offers_problems_at_its_own_practice_difficulties()
    {
        await _s.SavePlanSettingsAsync(s => s.PracticeDifficulties = Difficulties.Hard);
        Assert.True((await SaveLinqAsync(s => s.PracticeDifficulties = Difficulties.Medium)).Succeeded);

        var snapshot = await _s.SnapshotAsync();

        Assert.Equal(TwoPointersHard, Assert.Single(snapshot.PlanFor(ProblemSet.AlgorithmsId)!.Items).Problem!.Id);
        Assert.Equal(FilteringMedium, Assert.Single(snapshot.PlanFor(LinqId)!.Items).Problem!.Id);
        Assert.Equal(Difficulty.Medium, PlannerSnapshot.PreferredDifficulty(PlanItemKind.NewPattern, snapshot.Find(Filtering)!.ProblemSet));
    }

    [Fact]
    public void A_pattern_in_a_problem_set_that_is_not_there_joins_the_first_rather_than_vanishing()
    {
        var input = new PlannerInput(
            [new Pattern { Id = 1, Slug = "a", Name = "A", ProblemSetId = 99, TeachingOrder = 1 }],
            [new ProblemSummary(1, "p", "P", Difficulty.Easy, 15, ["A"], [1])],
            [],
            new Settings(),
            Start,
            TimeZoneInfo.Utc,
            [ProblemSet.CreateAlgorithms()]);

        var snapshot = Planner.Build(input);

        Assert.Equal(ProblemSet.AlgorithmsId, snapshot.Find(1)!.ProblemSet.Id);
        Assert.Equal(1, Assert.Single(Assert.Single(snapshot.Plans).Items).Problem!.Id);
    }

    [Fact]
    public void No_problem_sets_at_all_means_algorithms_with_its_defaults()
    {
        var snapshot = Planner.Build(new PlannerInput([], [], [], new Settings(), Start, TimeZoneInfo.Utc, []));

        var plan = Assert.Single(snapshot.Plans);
        Assert.Equal((ProblemSet.AlgorithmsId, 3), (plan.ProblemSet.Id, plan.Slots));
    }

    [Fact]
    public void No_active_problem_set_means_no_sections_and_no_weak_patterns()
    {
        var off = ProblemSet.CreateAlgorithms();
        off.IsActive = false;
        var input = new PlannerInput(
            [new Pattern { Id = 1, Slug = "a", Name = "A", TeachingOrder = 1 }],
            [new ProblemSummary(1, "p", "P", Difficulty.Easy, 15, ["A"], [1])],
            [],
            new Settings(),
            Start,
            TimeZoneInfo.Utc,
            [off]);

        var snapshot = Planner.Build(input);

        Assert.Empty(snapshot.Plans);
        Assert.Empty(snapshot.WeakPatterns);
        Assert.Single(snapshot.Patterns);
    }

    [Fact]
    public async Task A_problem_wrongly_linked_to_two_problem_sets_is_offered_only_once_a_day()
    {
        _s.Problems.Problems.Clear();
        _s.Problems.Problems.Add(new ProblemSummary(1, "both", "Both", Difficulty.Easy, 15, ["Two pointers", "Filtering"], [TwoPointers, Filtering]));

        var snapshot = await _s.SnapshotAsync();

        var offered = snapshot.Plans.SelectMany(p => p.Items).Where(i => i.Problem is not null).Select(i => i.Problem!.Id).ToList();
        Assert.Equal([1], offered);
    }

    // ---- Editing (spec §12.1) ----

    [Fact]
    public async Task An_added_pattern_goes_last_in_its_own_problem_sets_teaching_order()
    {
        var added = await _s.Planner.AddPatternAsync(LinqId, "Element operators", "", Token);
        var nowhere = await _s.Planner.AddPatternAsync(99, "Lost", "", Token);

        Assert.True(added.Succeeded, added.Error);
        Assert.Equal((LinqId, 3), (added.Value.ProblemSetId, added.Value.TeachingOrder));
        Assert.False(nowhere.Succeeded);
    }

    [Fact]
    public async Task Moving_a_pattern_reorders_only_its_own_problem_set()
    {
        Assert.True((await _s.Planner.MovePatternAsync(Flattening, -1, Token)).Value);
        Assert.False((await _s.Planner.MovePatternAsync(Flattening, -1, Token)).Value);
        Assert.False((await _s.Planner.MovePatternAsync(Flattening, int.MinValue, Token)).Value);
        Assert.True((await _s.Planner.MovePatternAsync(Flattening, int.MaxValue, Token)).Value);

        var patterns = await _s.Patterns.ListAsync(Token);
        Assert.Equal([Filtering, Flattening], patterns.Where(p => p.ProblemSetId == LinqId).OrderBy(p => p.TeachingOrder).Select(p => p.Id));
        Assert.Equal([1, 2, 3, 4], patterns.Where(p => p.ProblemSetId == ProblemSet.AlgorithmsId).OrderBy(p => p.Id).Select(p => p.TeachingOrder));
    }

    [Fact]
    public async Task Patterns_in_different_problem_sets_cannot_be_merged()
    {
        await _s.PractiseAsync(FilteringEasy, Outcome.Clean);

        var merged = await _s.Planner.MergePatternsAsync(Filtering, TwoPointers, Token);

        Assert.False(merged.Succeeded);
        Assert.Contains("same problem set", merged.Error, StringComparison.Ordinal);
        Assert.Null((await _s.Patterns.ListAsync(Token)).Single(p => p.Id == Filtering).MergedIntoId);
        Assert.Equal(Filtering, Assert.Single(await _s.Attempts.ListAsync(Token)).TargetPatternId);
    }

    [Fact]
    public async Task A_merge_within_a_problem_set_closes_the_gap_in_that_sets_teaching_order_only()
    {
        Assert.True((await _s.Planner.MergePatternsAsync(Filtering, Flattening, Token)).Succeeded);

        var patterns = await _s.Patterns.ListAsync(Token);
        Assert.Equal(1, patterns.Single(p => p.Id == Flattening).TeachingOrder);
        Assert.Equal([1, 2, 3, 4], patterns.Where(p => p.ProblemSetId == ProblemSet.AlgorithmsId).OrderBy(p => p.Id).Select(p => p.TeachingOrder));
    }

    [Fact]
    public async Task Saving_a_problem_sets_settings_changes_only_its_plan_settings()
    {
        var changed = (await _s.Planner.GetProblemSetsAsync(Token)).Single(s => s.Id == LinqId).Copy();
        changed.ProblemsPerDay = 4;
        changed.Name = "Renamed";
        changed.Verification = VerificationProfile.Algorithmic;

        var saved = await _s.Planner.SaveProblemSetSettingsAsync(changed, Token);

        Assert.True(saved.Succeeded, saved.Error);
        var stored = (await _s.Planner.GetProblemSetsAsync(Token)).Single(s => s.Id == LinqId);
        Assert.Equal((4, "LINQ", VerificationProfile.Fluency), (stored.ProblemsPerDay, stored.Name, stored.Verification));
    }

    [Theory]
    [InlineData(0, 1, Difficulties.All)]
    [InlineData(21, 1, Difficulties.All)]
    [InlineData(1, -1, Difficulties.All)]
    [InlineData(1, 11, Difficulties.All)]
    [InlineData(1, 1, Difficulties.None)]
    public async Task Problem_set_settings_out_of_range_are_refused_and_name_the_set(int problemsPerDay, int newPerDay, Difficulties difficulties)
    {
        var saved = await SaveLinqAsync(s =>
        {
            s.ProblemsPerDay = problemsPerDay;
            s.NewPatternsPerDay = newPerDay;
            s.PracticeDifficulties = difficulties;
        });

        Assert.False(saved.Succeeded);
        Assert.StartsWith("LINQ:", saved.Error, StringComparison.Ordinal);
        Assert.Equal(1, (await _s.Planner.GetProblemSetsAsync(Token)).Single(s => s.Id == LinqId).ProblemsPerDay);
    }

    [Fact]
    public async Task Saving_a_problem_set_that_does_not_exist_is_refused()
    {
        var saved = await _s.Planner.SaveProblemSetSettingsAsync(new ProblemSet { Id = 99, Slug = "x", Name = "X" }, Token);

        Assert.False(saved.Succeeded);
    }

    [Fact]
    public async Task Coverage_counts_only_the_problem_sets_own_problems()
    {
        var coverage = await _s.Planner.GetDifficultyCoverageAsync(LinqId, Token);

        Assert.Equal((2, 1, 0), (coverage.ProblemCount(Difficulty.Easy), coverage.ProblemCount(Difficulty.Medium), coverage.ProblemCount(Difficulty.Hard)));
        Assert.Equal([Filtering, Flattening], coverage.Patterns.Select(p => p.Pattern.Id));
        Assert.Equal([Flattening], coverage.PatternsLeftOut(Difficulties.Medium).Select(p => p.Id));
    }

    // ---- Generation (spec §12.7) ----

    [Fact]
    public async Task Generation_is_allowed_for_every_known_profile_and_refused_for_one_from_a_newer_version()
    {
        var sets = await _s.Planner.GetProblemSetsAsync(Token);
        var patterns = await _s.Patterns.ListAsync(Token);
        var future = new ProblemSet { Slug = "sql", Name = "SQL", Verification = (VerificationProfile)42 };

        Assert.Null(GenerationService.CanGenerateFor(patterns.Single(p => p.Id == Filtering), sets));
        Assert.Null(GenerationService.CanGenerateFor(patterns.Single(p => p.Id == TwoPointers), sets));
        Assert.Contains("SQL", GenerationService.UnavailableFor(future), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pattern_whose_problem_set_is_missing_is_generated_for_as_the_first_problem_set()
    {
        var sets = await _s.Planner.GetProblemSetsAsync(Token);
        var orphan = new Pattern { Id = 99, Slug = "orphan", Name = "Orphan", ProblemSetId = 1234 };

        Assert.Equal(sets.OrderBy(s => s.Order).First().Id, Planner.ProblemSetOf(orphan, sets).Id);
        Assert.Equal(ProblemSet.AlgorithmsId, Planner.ProblemSetOf(orphan, []).Id);
    }

    [Fact]
    public void A_problem_sets_bad_stored_expected_time_falls_back_to_the_v1_default()
    {
        var linq = new ProblemSet { Slug = "linq", Name = "LINQ", EasyMinutes = 5, MediumMinutes = 0, HardMinutes = 999 };

        Assert.Equal((5, 25, 40), (linq.DefaultExpectedMinutes(Difficulty.Easy), linq.DefaultExpectedMinutes(Difficulty.Medium), linq.DefaultExpectedMinutes(Difficulty.Hard)));
    }

    private async Task<OperationResultAssert> SaveLinqAsync(Action<ProblemSet> change)
    {
        var linq = (await _s.Planner.GetProblemSetsAsync(Token)).Single(s => s.Id == LinqId);
        change(linq);
        var saved = await _s.Planner.SaveProblemSetSettingsAsync(linq, Token);
        return new OperationResultAssert(saved.Succeeded, saved.Error);
    }
}
