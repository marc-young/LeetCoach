using LeetCoach.Core.Attempts;
using LeetCoach.Core.Planning;
using LeetCoach.Core.Problems;
using LeetCoach.Core.Workspace;
using static LeetCoach.Core.Tests.PlannerScenario;

namespace LeetCoach.Core.Tests;

/// <summary>Scheduling scenarios and the Daily Plan (spec §5, §9), across simulated days.</summary>
public sealed class PlannerTests
{
    private readonly PlannerScenario _s = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // ---- The scheduling scenarios from spec §9 ----

    [Fact]
    public async Task Three_clean_attempts_push_the_next_review_out_beyond_14_days()
    {
        for (var i = 0; i < 3; i++)
        {
            var due = (await _s.StatusAsync(TwoPointers)).Schedule.Due;
            if (due is { } day)
            {
                _s.AdvanceDays(day.DayNumber - (await _s.SnapshotAsync()).Today.DayNumber);
            }

            await _s.PractiseAsync(TwoPointersEasy + i, Outcome.Clean);
        }

        var schedule = (await _s.StatusAsync(TwoPointers)).Schedule;
        Assert.Equal(3, schedule.Steps.Count);
        Assert.True(schedule.Due!.Value.DayNumber - schedule.LastReviewed!.Value.DayNumber > 14);
    }

    [Fact]
    public async Task A_failed_attempt_makes_the_pattern_due_tomorrow_and_flags_it_weak()
    {
        await _s.PractiseAsync(TwoPointersEasy, Outcome.Failed);

        var snapshot = await _s.SnapshotAsync();
        var status = snapshot.Find(TwoPointers)!;
        Assert.Equal(snapshot.Today.AddDays(1), status.Schedule.Due);
        Assert.True(status.IsFlaggedWeak);
        Assert.Contains(snapshot.WeakPatterns, w => w.Pattern.Id == TwoPointers);

        _s.AdvanceDays();
        var plan = await _s.PlanAsync();
        var review = Assert.Single(plan.Items, i => i.Pattern.Pattern.Id == TwoPointers);
        Assert.Equal(PlanItemKind.Review, review.Kind);
        Assert.Equal(0, review.DaysOverdue);
    }

    [Fact]
    public async Task Practising_early_moves_the_due_date_out_less_than_practising_on_time()
    {
        await _s.PractiseAsync(TwoPointersEasy, Outcome.Clean);
        await _s.PractiseAsync(SlidingWindowEasy, Outcome.Clean);
        var onTimeDay = (await _s.StatusAsync(SlidingWindow)).Schedule.Due!.Value;

        _s.AdvanceDays(2);
        await _s.PractiseAsync(TwoPointersMedium, Outcome.Clean);
        _s.AdvanceDays(onTimeDay.DayNumber - (await _s.SnapshotAsync()).Today.DayNumber);
        await _s.PractiseAsync(SlidingWindowMedium, Outcome.Clean);

        var early = (await _s.StatusAsync(TwoPointers)).Schedule.Latest!;
        var onTime = (await _s.StatusAsync(SlidingWindow)).Schedule.Latest!;
        Assert.True(early.IntervalDays < onTime.IntervalDays, $"early {early.IntervalDays} days, on time {onTime.IntervalDays} days");
        Assert.True(early.State.Stability < onTime.State.Stability);
    }

    [Fact]
    public async Task Merging_patterns_replays_both_histories()
    {
        await _s.PractiseAsync(TwoPointersEasy, Outcome.Failed);
        _s.AdvanceDays();
        await _s.PractiseAsync(SlidingWindowEasy, Outcome.Clean);
        _s.AdvanceDays();
        await _s.PractiseAsync(TwoPointersMedium, Outcome.Struggled);

        var merged = await _s.Planner.MergePatternsAsync(SlidingWindow, TwoPointers, Token);

        Assert.True(merged.Succeeded, merged.Error);
        var snapshot = await _s.SnapshotAsync();
        Assert.Null(snapshot.Find(SlidingWindow));
        var history = snapshot.Find(TwoPointers)!.Schedule.Steps;
        Assert.Equal([Outcome.Failed, Outcome.Clean, Outcome.Struggled], history.Select(s => s.Evidence.Outcome));
        Assert.Equal(6, snapshot.Find(TwoPointers)!.ProblemCount); // its 3, sliding window's 2, and Snack Run
        Assert.DoesNotContain(snapshot.Patterns, p => p.Pattern.Id == SlidingWindow);
        Assert.Equal([1, 2, 3], snapshot.Patterns.Select(p => p.Pattern.TeachingOrder));
    }

    [Fact]
    public async Task Failing_a_well_learned_pattern_still_brings_it_back_tomorrow()
    {
        await _s.PractiseAsync(TwoPointersEasy, Outcome.Clean);
        _s.AdvanceDays(8);
        await _s.PractiseAsync(TwoPointersMedium, Outcome.Clean);
        _s.AdvanceDays(60);
        var stableBefore = (await _s.StatusAsync(TwoPointers)).Schedule.State!.Stability;

        await _s.PractiseAsync(TwoPointersHard, Outcome.Failed);

        var snapshot = await _s.SnapshotAsync();
        var schedule = snapshot.Find(TwoPointers)!.Schedule;
        Assert.Equal(snapshot.Today.AddDays(1), schedule.Due);
        Assert.True(schedule.State!.Stability < stableBefore / 5);
        Assert.True(Scheduling.OutcomeGrades.For(Outcome.Failed) == Scheduling.Grade.Again);
    }

    // ---- Which Attempts update which Patterns (spec §5.4) ----

    [Fact]
    public async Task A_failed_or_hinted_attempt_counts_against_the_problems_other_patterns_but_a_solve_does_not()
    {
        await _s.PractiseAsync(SnackRun, Outcome.Clean, SlidingWindow);
        Assert.False((await _s.StatusAsync(HashMap)).IsStarted);

        _s.AdvanceDays();
        await _s.PractiseAsync(SnackRun, Outcome.Hinted, SlidingWindow);

        var hashMap = await _s.StatusAsync(HashMap);
        var review = Assert.Single(hashMap.Schedule.Steps);
        Assert.False(review.Evidence.IsTarget);
        Assert.True(hashMap.IsFlaggedWeak);
        Assert.Equal(2, (await _s.StatusAsync(SlidingWindow)).Schedule.Steps.Count);
    }

    [Fact]
    public async Task An_attempt_awaiting_its_outcome_is_not_yet_evidence()
    {
        var attempt = await _s.StartAsync(TwoPointersEasy);
        attempt.RecordSubmit("code", passed: true, _s.Clock.UtcNow);
        Assert.True(await _s.Attempts.TryUpdateAsync(attempt, Token));

        var snapshot = await _s.SnapshotAsync();
        Assert.False(snapshot.Find(TwoPointers)!.IsStarted);
        Assert.Equal(PlanItemState.AwaitingOutcome, Assert.Single(snapshot.Plans.Single().Items).State);
    }

    [Fact]
    public async Task An_abandoned_attempt_is_closed_and_counts_as_failed()
    {
        await _s.StartAsync(TwoPointersEasy);
        _s.Clock.UtcNow += TimeSpan.FromHours(25);

        var status = await _s.StatusAsync(TwoPointers);

        Assert.Equal(Outcome.Failed, status.Schedule.LatestOutcome);
        Assert.Equal(AttemptEndReason.Abandoned, (await _s.Attempts.GetAsync(1, Token))!.EndReason);
        Assert.True(status.IsDue);
    }

    // ---- The Daily Plan (spec §5.6) ----

    [Fact]
    public async Task A_new_user_is_introduced_to_the_first_pattern_with_an_easy_problem()
    {
        var plan = await _s.PlanAsync();

        var item = Assert.Single(plan.Items);
        Assert.Equal(TwoPointers, item.Pattern.Pattern.Id);
        Assert.Equal(PlanItemKind.NewPattern, item.Kind);
        Assert.Equal(PlanItemState.ToDo, item.State);
        Assert.Equal(TwoPointersEasy, item.Problem!.Id);
        Assert.Equal(ProblemChoice.Unseen, item.Choice);
        Assert.Equal(3, plan.Slots);
        Assert.False(plan.IsComplete);
    }

    [Fact]
    public async Task New_patterns_are_limited_per_day_and_by_the_slots()
    {
        Assert.True((await _s.SavePlanSettingsAsync(s => s.NewPatternsPerDay = 2)).Succeeded);
        var limited = await _s.PlanAsync();
        Assert.Equal([TwoPointers, SlidingWindow], limited.Items.Select(i => i.Pattern.Pattern.Id));
        Assert.Equal(1, limited.NewPatternsWaiting);

        Assert.True((await _s.SavePlanSettingsAsync(s => s.NewPatternsPerDay = 10)).Succeeded);
        var plan = await _s.PlanAsync();
        Assert.Equal([TwoPointers, SlidingWindow, HashMap], plan.Items.Select(i => i.Pattern.Pattern.Id));

        // Binary search has no Problems yet, so it can't be introduced.
        Assert.Equal(1, plan.UnstartedWithoutProblems);
        Assert.Equal(0, plan.NewPatternsWaiting);

        Assert.True((await _s.SavePlanSettingsAsync(s => s.ProblemsPerDay = 2)).Succeeded);
        Assert.Equal(2, (await _s.PlanAsync()).Items.Count);
    }

    [Fact]
    public async Task Due_reviews_come_first_lowest_retrievability_first_and_fill_the_slots()
    {
        await _s.SavePlanSettingsAsync(s => s.ProblemsPerDay = 2);
        await _s.PractiseAsync(HashMapEasy, Outcome.Struggled);
        await _s.PractiseAsync(SlidingWindowEasy, Outcome.Hinted);
        await _s.PractiseAsync(TwoPointersEasy, Outcome.Failed);
        _s.AdvanceDays(3);

        var plan = await _s.PlanAsync();

        Assert.Equal([TwoPointers, SlidingWindow], plan.Items.Select(i => i.Pattern.Pattern.Id));
        Assert.All(plan.Items, i => Assert.Equal(PlanItemKind.Review, i.Kind));
        Assert.True(plan.Items[0].RetrievabilityAtStartOfDay < plan.Items[1].RetrievabilityAtStartOfDay);
        Assert.Equal(3, plan.DueReviewCount);
        Assert.Equal(1, plan.DueReviewsNotPlanned);
    }

    [Fact]
    public async Task A_review_prefers_an_unseen_medium_problem_then_any_unseen_then_the_one_seen_longest_ago()
    {
        await _s.PractiseAsync(TwoPointersEasy, Outcome.Failed);

        _s.AdvanceDays();
        var first = Assert.Single((await _s.PlanAsync()).Items, i => i.Pattern.Pattern.Id == TwoPointers);
        Assert.Equal(TwoPointersMedium, first.Problem!.Id);
        await _s.PractiseAsync(TwoPointersMedium, Outcome.Failed);

        _s.AdvanceDays();
        var second = Assert.Single((await _s.PlanAsync()).Items, i => i.Pattern.Pattern.Id == TwoPointers);
        Assert.Equal(TwoPointersHard, second.Problem!.Id);
        Assert.False(second.NeedsNewProblem);
        await _s.PractiseAsync(TwoPointersHard, Outcome.Failed);

        _s.AdvanceDays();
        var third = Assert.Single((await _s.PlanAsync()).Items, i => i.Pattern.Pattern.Id == TwoPointers);
        Assert.Equal(TwoPointersEasy, third.Problem!.Id);
        Assert.Equal(ProblemChoice.Repeat, third.Choice);
        Assert.True(third.NeedsNewProblem);
    }

    [Fact]
    public async Task One_problem_is_not_offered_for_two_items_on_the_same_day()
    {
        await _s.PractiseAsync(SlidingWindowEasy, Outcome.Failed);
        await _s.PractiseAsync(SlidingWindowMedium, Outcome.Failed);
        await _s.PractiseAsync(HashMapEasy, Outcome.Hinted);
        _s.AdvanceDays(2);

        var plan = await _s.PlanAsync();

        var problems = plan.Items.Where(i => i.Problem is not null).Select(i => i.Problem!.Id).ToList();
        Assert.Equal(problems.Distinct().Count(), problems.Count);
        Assert.Contains(SnackRun, problems);
        var hashMap = Assert.Single(plan.Items, i => i.Pattern.Pattern.Id == HashMap);
        Assert.Equal(ProblemChoice.Repeat, hashMap.Choice);
    }

    [Fact]
    public async Task Completed_items_stay_in_the_plan_and_practising_does_not_reshuffle_the_day()
    {
        var before = await _s.PlanAsync();
        var item = Assert.Single(before.Items);

        await _s.PractiseAsync(item.Problem!.Id, Outcome.Struggled, item.Pattern.Pattern.Id);
        var after = await _s.PlanAsync();

        var done = Assert.Single(after.Items);
        Assert.Equal(TwoPointers, done.Pattern.Pattern.Id);
        Assert.Equal(PlanItemState.Done, done.State);
        Assert.Equal(Outcome.Struggled, done.Attempt!.Outcome);
        Assert.True(after.IsComplete);
    }

    [Fact]
    public async Task An_item_being_worked_on_shows_its_attempt()
    {
        await _s.StartAsync(TwoPointersMedium);

        var item = Assert.Single((await _s.PlanAsync()).Items);

        Assert.Equal(PlanItemState.InProgress, item.State);
        Assert.Equal(TwoPointersMedium, item.Problem!.Id);
        Assert.Equal(ProblemChoice.Attempted, item.Choice);
    }

    [Fact]
    public async Task The_plan_is_rebuilt_when_the_day_changes()
    {
        await _s.PractiseAsync(TwoPointersEasy, Outcome.Struggled); // due in 2 days

        _s.AdvanceDays();
        var tomorrow = await _s.PlanAsync();
        Assert.Equal([SlidingWindow], tomorrow.Items.Select(i => i.Pattern.Pattern.Id));
        Assert.Equal(PlanItemKind.NewPattern, tomorrow.Items[0].Kind);

        _s.AdvanceDays();
        var dayAfter = await _s.PlanAsync();
        Assert.Equal(
            [(TwoPointers, PlanItemKind.Review), (SlidingWindow, PlanItemKind.NewPattern)],
            dayAfter.Items.Select(i => (i.Pattern.Pattern.Id, i.Kind)));
    }

    [Fact]
    public async Task The_day_ends_at_local_midnight()
    {
        _s.Clock.TimeZone = TimeZoneInfo.CreateCustomTimeZone("Test-8", TimeSpan.FromHours(-8), "Test-8", "Test-8");
        _s.Clock.UtcNow = new DateTime(2026, 3, 3, 6, 30, 0, DateTimeKind.Utc); // 22:30 on 2 March, locally
        await _s.PractiseAsync(TwoPointersEasy, Outcome.Struggled);
        _s.Clock.UtcNow = new DateTime(2026, 3, 3, 9, 0, 0, DateTimeKind.Utc); // 01:00 on 3 March
        await _s.PractiseAsync(TwoPointersMedium, Outcome.Struggled);

        var snapshot = await _s.SnapshotAsync();

        Assert.Equal(new DateOnly(2026, 3, 3), snapshot.Today);
        var steps = snapshot.Find(TwoPointers)!.Schedule.Steps;
        Assert.Equal(new DateOnly(2026, 3, 2), steps[0].Day);
        Assert.Equal(1, steps[1].ElapsedDays);
    }

    [Fact]
    public async Task Weak_patterns_are_ranked_by_stability_and_unstarted_ones_never_appear()
    {
        await _s.PractiseAsync(TwoPointersEasy, Outcome.Clean);
        await _s.PractiseAsync(SlidingWindowEasy, Outcome.Hinted);
        await _s.PractiseAsync(HashMapEasy, Outcome.Struggled);

        var weak = (await _s.SnapshotAsync()).WeakPatterns;

        Assert.Equal([SlidingWindow, HashMap, TwoPointers], weak.Select(w => w.Pattern.Id));
        Assert.Equal([1, 2, 3], weak.Select(w => w.WeakRank!.Value));
        Assert.Equal([true, false, false], weak.Select(w => w.IsFlaggedWeak));
    }

    [Theory]
    [InlineData(Difficulties.All)]
    [InlineData(Difficulties.Medium | Difficulties.Hard)]
    [InlineData(Difficulties.Easy)]
    public async Task Over_two_months_the_plan_keeps_its_promises_every_day(Difficulties difficulties)
    {
        Assert.True((await _s.SavePlanSettingsAsync(s =>
        {
            s.ProblemsPerDay = 2;
            s.NewPatternsPerDay = 1;
            s.PracticeDifficulties = difficulties;
        })).Succeeded);
        Outcome[] outcomes = [Outcome.Struggled, Outcome.Failed, Outcome.Clean, Outcome.Hinted, Outcome.Struggled, Outcome.Clean];
        var practised = 0;
        var failedYesterday = new HashSet<int>();

        for (var day = 0; day < 60; day++)
        {
            var snapshot = await _s.SnapshotAsync();
            var plan = snapshot.Plans.Single();

            Assert.True(plan.Items.Count <= plan.Slots);
            Assert.Equal(plan.Items.Count, plan.Items.Select(i => i.Pattern.Pattern.Id).Distinct().Count());
            var offered = plan.Items.Where(i => i.Problem is not null).Select(i => i.Problem!).ToList();
            Assert.Equal(offered.Count, offered.DistinctBy(p => p.Id).Count());
            Assert.All(offered, p => Assert.True(difficulties.Includes(p.Difficulty), $"{p.Slug} is {p.Difficulty}"));
            Assert.True(plan.Items.Count(i => i.Kind == PlanItemKind.NewPattern) <= 1);
            Assert.All(plan.Items.Where(i => i.Kind == PlanItemKind.Review), i => Assert.NotNull(i.DaysOverdue));
            Assert.True(plan.DueReviewsNotPlanned == 0 || plan.Items.All(i => i.Kind == PlanItemKind.Review));

            // A Pattern failed yesterday is due today.
            Assert.All(failedYesterday, id => Assert.True(snapshot.Find(id)!.IsDue));
            failedYesterday.Clear();

            foreach (var item in plan.Items.Where(i => i.State == PlanItemState.ToDo && i.Problem is not null))
            {
                var outcome = outcomes[practised++ % outcomes.Length];
                await _s.PractiseAsync(item.Problem!.Id, outcome, item.Pattern.Pattern.Id);
                if (outcome == Outcome.Failed)
                {
                    failedYesterday.Add(item.Pattern.Pattern.Id);
                }
            }

            var after = (await _s.SnapshotAsync()).Plans.Single();
            Assert.Equal(plan.Items.Select(i => i.Pattern.Pattern.Id), after.Items.Select(i => i.Pattern.Pattern.Id));
            Assert.True(after.IsComplete);

            _s.AdvanceDays();
        }

        Assert.True(practised >= 12, $"only {practised} items were practised");
        var final = await _s.SnapshotAsync();
        Assert.All(final.Patterns.Where(p => p.OfferedProblemCount > 0), p => Assert.True(p.IsStarted));
        Assert.All(final.Patterns.Where(p => p.ProblemCount > 0 && p.OfferedProblemCount == 0), p => Assert.False(p.IsStarted));
    }

    // ---- Practice Difficulties (spec §5.6) ----

    [Fact]
    public async Task A_new_pattern_is_introduced_at_the_easiest_practice_difficulty()
    {
        Assert.True((await _s.SavePlanSettingsAsync(s => s.PracticeDifficulties = Difficulties.Medium | Difficulties.Hard)).Succeeded);

        var item = Assert.Single((await _s.PlanAsync()).Items);

        Assert.Equal(TwoPointers, item.Pattern.Pattern.Id);
        Assert.Equal(TwoPointersMedium, item.Problem!.Id);
        Assert.Equal(ProblemChoice.Unseen, item.Choice);
    }

    [Fact]
    public async Task A_pattern_without_problems_at_the_practice_difficulties_is_not_introduced()
    {
        Assert.True((await _s.SavePlanSettingsAsync(s =>
        {
            s.PracticeDifficulties = Difficulties.Hard;
            s.NewPatternsPerDay = 10;
        })).Succeeded);

        var snapshot = await _s.SnapshotAsync();

        var item = Assert.Single(snapshot.Plans.Single().Items);
        Assert.Equal(TwoPointersHard, item.Problem!.Id);
        Assert.Equal(2, snapshot.Plans.Single().UnstartedOnlyAtOtherDifficulties);
        Assert.Equal(1, snapshot.Plans.Single().UnstartedWithoutProblems);
        Assert.Equal(0, snapshot.Plans.Single().NewPatternsWaiting);
        Assert.True(snapshot.Find(HashMap)!.HasProblemsOnlyAtOtherDifficulties);
        Assert.Equal((2, 2, 0, 0), Counts(snapshot.Find(HashMap)!));
        Assert.Equal((3, 3, 1, 1), Counts(snapshot.Find(TwoPointers)!));
        Assert.False(snapshot.Find(BinarySearch)!.HasProblemsOnlyAtOtherDifficulties);

        static (int, int, int, int) Counts(PatternStatus s) => (s.ProblemCount, s.UnseenProblemCount, s.OfferedProblemCount, s.UnseenOfferedProblemCount);
    }

    [Fact]
    public async Task A_problem_two_items_want_goes_to_the_one_with_no_other_choice()
    {
        // Snack run is sliding window's first Medium choice by title, but hash map's only Medium problem.
        Assert.True((await _s.SavePlanSettingsAsync(s =>
        {
            s.PracticeDifficulties = Difficulties.Medium;
            s.NewPatternsPerDay = 10;
        })).Succeeded);

        var plan = await _s.PlanAsync();

        Assert.Equal(
            [(TwoPointers, TwoPointersMedium), (SlidingWindow, SlidingWindowMedium), (HashMap, SnackRun)],
            plan.Items.Select(i => (i.Pattern.Pattern.Id, i.Problem!.Id)));
        Assert.All(plan.Items, i => Assert.Equal(ProblemChoice.Unseen, i.Choice));
    }

    [Fact]
    public async Task A_review_repeats_a_problem_at_the_practice_difficulties_rather_than_offer_an_unseen_one_at_another()
    {
        Assert.True((await _s.SavePlanSettingsAsync(s => s.PracticeDifficulties = Difficulties.Medium)).Succeeded);
        await _s.PractiseAsync(TwoPointersMedium, Outcome.Failed);
        _s.AdvanceDays();

        var item = Assert.Single((await _s.PlanAsync()).Items, i => i.Pattern.Pattern.Id == TwoPointers);

        Assert.Equal(PlanItemKind.Review, item.Kind);
        Assert.Equal(TwoPointersMedium, item.Problem!.Id);
        Assert.Equal(ProblemChoice.Repeat, item.Choice);
        Assert.True(item.NeedsNewProblem);
    }

    [Fact]
    public async Task A_due_review_with_nothing_at_the_practice_difficulties_asks_for_a_problem_it_can_offer()
    {
        await _s.PractiseAsync(HashMapEasy, Outcome.Failed);
        Assert.True((await _s.SavePlanSettingsAsync(s => s.PracticeDifficulties = Difficulties.Hard)).Succeeded);
        _s.AdvanceDays();

        var snapshot = await _s.SnapshotAsync();

        // Its review stays in the plan: the schedule doesn't depend on which difficulties are offered.
        var item = Assert.Single(snapshot.Plans.Single().Items, i => i.Pattern.Pattern.Id == HashMap);
        Assert.Equal(PlanItemKind.Review, item.Kind);
        Assert.Null(item.Problem);
        Assert.Equal(ProblemChoice.None, item.Choice);
        Assert.True(item.NeedsNewProblem);
        Assert.Equal(Difficulty.Hard, PlannerSnapshot.PreferredDifficulty(item.Kind, item.Pattern.ProblemSet));
    }

    [Fact]
    public async Task Changing_the_practice_difficulties_never_changes_a_schedule()
    {
        await _s.PractiseAsync(TwoPointersEasy, Outcome.Hinted);
        await _s.PractiseAsync(SlidingWindowEasy, Outcome.Clean);
        var before = (await _s.SnapshotAsync()).Patterns.Select(p => (p.Pattern.Id, p.Schedule.Due, p.Schedule.State)).ToList();

        Assert.True((await _s.SavePlanSettingsAsync(s => s.PracticeDifficulties = Difficulties.Hard)).Succeeded);

        Assert.Equal(before, (await _s.SnapshotAsync()).Patterns.Select(p => (p.Pattern.Id, p.Schedule.Due, p.Schedule.State)));
    }

    [Fact]
    public async Task An_item_already_worked_on_today_stays_after_its_difficulty_is_no_longer_practised()
    {
        var started = await _s.StartAsync(TwoPointersEasy);

        Assert.True((await _s.SavePlanSettingsAsync(s => s.PracticeDifficulties = Difficulties.Hard)).Succeeded);

        var item = Assert.Single((await _s.PlanAsync()).Items);
        Assert.Equal(PlanItemState.InProgress, item.State);
        Assert.Equal(started.Id, item.Attempt!.Id);
        Assert.Equal(TwoPointersEasy, item.Problem!.Id);
    }

    [Theory]
    [InlineData(PlanItemKind.NewPattern, Difficulties.All, Difficulty.Easy)]
    [InlineData(PlanItemKind.Review, Difficulties.All, Difficulty.Medium)]
    [InlineData(PlanItemKind.NewPattern, Difficulties.Medium | Difficulties.Hard, Difficulty.Medium)]
    [InlineData(PlanItemKind.Review, Difficulties.Easy | Difficulties.Hard, Difficulty.Easy)]
    [InlineData(PlanItemKind.Review, Difficulties.Hard, Difficulty.Hard)]
    [InlineData(PlanItemKind.NewPattern, Difficulties.None, Difficulty.Easy)]
    [InlineData(PlanItemKind.Review, (Difficulties)64, Difficulty.Medium)]
    public void The_preferred_difficulty_is_the_kinds_first_choice_among_the_practice_difficulties(
        PlanItemKind kind, Difficulties difficulties, Difficulty expected)
    {
        Assert.Equal(expected, Planner.PreferredDifficulty(kind, difficulties));
    }

    [Theory]
    [InlineData(Difficulties.None)]
    [InlineData((Difficulties)8)]
    [InlineData(Difficulties.Easy | (Difficulties)16)]
    public async Task Practice_difficulties_need_at_least_one_known_level(Difficulties difficulties)
    {
        var saved = await _s.SavePlanSettingsAsync(s => s.PracticeDifficulties = difficulties);

        Assert.False(saved.Succeeded);
        Assert.Contains("difficulty", saved.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Difficulties.All, (await _s.AlgorithmsAsync()).PracticeDifficulties);
    }

    [Theory]
    [InlineData(Difficulties.None, Difficulties.All)]
    [InlineData((Difficulties)8, Difficulties.All)]
    [InlineData(Difficulties.Hard | (Difficulties)8, Difficulties.Hard)]
    public void Stored_practice_difficulties_that_are_not_valid_fall_back_rather_than_crashing_the_plan(Difficulties stored, Difficulties used)
    {
        var problems = new List<ProblemSummary>
        {
            new(1, "p", "P", Difficulty.Hard, 40, ["A"], [1]),
            new(2, "q", "Q", (Difficulty)9, 40, ["A"], [1]),
        };
        var input = new PlannerInput(
            [new Pattern { Id = 1, Slug = "a", Name = "A", TeachingOrder = 1 }], problems, [], new Settings(), Start, TimeZoneInfo.Utc,
            [new ProblemSet { Id = ProblemSet.AlgorithmsId, Slug = "algorithms", Name = "Algorithms", PracticeDifficulties = stored }]);

        var snapshot = Planner.Build(input);

        Assert.Equal(used, snapshot.Plans.Single().ProblemSet.PracticeDifficulties.OrAll());
        Assert.Equal(1, Assert.Single(snapshot.Plans.Single().Items).Problem!.Id);
        Assert.Equal(1, snapshot.Patterns.Single().OfferedProblemCount);
    }

    [Fact]
    public async Task Coverage_counts_problems_by_difficulty_and_names_the_patterns_a_choice_leaves_out()
    {
        await _s.Planner.MergePatternsAsync(BinarySearch, TwoPointers, Token);

        var coverage = await _s.Planner.GetDifficultyCoverageAsync(ProblemSet.AlgorithmsId, Token);

        Assert.Equal(3, coverage.ProblemCount(Difficulty.Easy));
        Assert.Equal(3, coverage.ProblemCount(Difficulty.Medium));
        Assert.Equal(1, coverage.ProblemCount(Difficulty.Hard));
        Assert.Equal([TwoPointers, SlidingWindow, HashMap], coverage.Patterns.Select(p => p.Pattern.Id));
        Assert.Equal(Difficulties.Easy | Difficulties.Medium, coverage.Patterns.Single(p => p.Pattern.Id == HashMap).Available);
        Assert.Equal([SlidingWindow, HashMap], coverage.PatternsLeftOut(Difficulties.Hard).Select(p => p.Id));
        Assert.Empty(coverage.PatternsLeftOut(Difficulties.Medium));
        Assert.Empty(coverage.PatternsLeftOut(Difficulties.All));
    }

    [Fact]
    public void Difficulty_sets_add_remove_and_list_levels_easiest_first()
    {
        var set = Difficulties.None.With(Difficulty.Hard, true).With(Difficulty.Easy, true);

        Assert.Equal([Difficulty.Easy, Difficulty.Hard], set.Levels());
        Assert.Equal(Difficulties.Hard, set.With(Difficulty.Easy, false));
        Assert.Equal(set, new[] { Difficulty.Hard, Difficulty.Easy, Difficulty.Hard }.ToSet());
        Assert.False(set.Includes((Difficulty)7));
        Assert.True(set.IsValid());
        Assert.False(Difficulties.None.IsValid());
    }

    // ---- Editing Patterns (spec §5.1) and Settings ----

    [Fact]
    public async Task Added_patterns_get_a_unique_slug_and_go_last_in_teaching_order()
    {
        var added = await _s.Planner.AddPatternAsync(ProblemSet.AlgorithmsId, "  Two Pointers II ", "  more  ", Token);
        var again = await _s.Planner.AddPatternAsync(ProblemSet.AlgorithmsId, "two pointers ii", "", Token);
        var blank = await _s.Planner.AddPatternAsync(ProblemSet.AlgorithmsId, "   ", "", Token);

        Assert.True(added.Succeeded);
        Assert.Equal("two-pointers-ii", added.Value.Slug);
        Assert.Equal("Two Pointers II", added.Value.Name);
        Assert.Equal("more", added.Value.Description);
        Assert.Equal(5, added.Value.TeachingOrder);
        Assert.False(again.Succeeded);
        Assert.False(blank.Succeeded);
        Assert.Equal("two-pointers-2", PlannerService.UniqueSlug("Two pointers", _s.Patterns.Patterns));
    }

    [Fact]
    public async Task Patterns_can_be_renamed_and_reordered()
    {
        var renamed = await _s.Planner.UpdatePatternAsync(HashMap, "Hashing", "Count things.", Token);
        var clash = await _s.Planner.UpdatePatternAsync(HashMap, "two POINTERS", "", Token);
        var moved = await _s.Planner.MovePatternAsync(HashMap, -2, Token);
        var stuck = await _s.Planner.MovePatternAsync(HashMap, -1, Token);

        Assert.True(renamed.Succeeded);
        Assert.False(clash.Succeeded);
        Assert.True(moved.Value);
        Assert.False(stuck.Value);
        var snapshot = await _s.SnapshotAsync();
        Assert.Equal([HashMap, TwoPointers, SlidingWindow, BinarySearch], snapshot.Patterns.Select(p => p.Pattern.Id));
        Assert.Equal("Hashing", snapshot.Find(HashMap)!.Pattern.Name);

        // The new teaching order decides which Pattern is introduced next.
        Assert.Equal(HashMap, Assert.Single(snapshot.Plans.Single().Items).Pattern.Pattern.Id);
    }

    [Fact]
    public async Task Invalid_merges_are_refused()
    {
        Assert.False((await _s.Planner.MergePatternsAsync(HashMap, HashMap, Token)).Succeeded);
        Assert.False((await _s.Planner.MergePatternsAsync(HashMap, 99, Token)).Succeeded);
        Assert.True((await _s.Planner.MergePatternsAsync(HashMap, SlidingWindow, Token)).Succeeded);
        Assert.False((await _s.Planner.MergePatternsAsync(HashMap, TwoPointers, Token)).Succeeded);
        Assert.False((await _s.Planner.UpdatePatternAsync(HashMap, "Zombie", "", Token)).Succeeded);
        Assert.False((await _s.Planner.MovePatternAsync(HashMap, 1, Token)).Succeeded);
    }

    [Fact]
    public async Task A_merged_patterns_old_slug_leads_to_the_pattern_it_joined()
    {
        await _s.PractiseAsync(HashMapEasy, Outcome.Clean);
        await _s.Planner.MergePatternsAsync(HashMap, SlidingWindow, Token);

        var detail = await _s.Planner.GetPatternAsync("hash-map", Token);

        Assert.Equal(SlidingWindow, detail!.Status.Pattern.Id);
        Assert.Single(detail.Status.Schedule.Steps);
        Assert.Contains(detail.Problems, p => p.Id == HashMapEasy);
        Assert.Null(await _s.Planner.GetPatternAsync("no-such-pattern", Token));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(21, 1)]
    [InlineData(3, -1)]
    [InlineData(3, 11)]
    public async Task Plan_settings_outside_their_ranges_are_refused(int problemsPerDay, int newPerDay)
    {
        var saved = await _s.SavePlanSettingsAsync(s =>
        {
            s.ProblemsPerDay = problemsPerDay;
            s.NewPatternsPerDay = newPerDay;
        });

        Assert.False(saved.Succeeded);
        Assert.Equal(3, (await _s.AlgorithmsAsync()).ProblemsPerDay);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.99)]
    [InlineData(double.NaN)]
    public async Task A_desired_retention_outside_its_range_is_refused(double retention)
    {
        var saved = await _s.SaveSettingsAsync(s => s.DesiredRetention = retention);

        Assert.False(saved.Succeeded);
        Assert.Equal(0.9, (await _s.Planner.GetSettingsAsync(Token)).DesiredRetention);
    }

    [Fact]
    public async Task A_higher_desired_retention_schedules_reviews_sooner()
    {
        await _s.PractiseAsync(TwoPointersEasy, Outcome.Clean);
        var relaxed = (await _s.StatusAsync(TwoPointers)).Schedule.Due;

        await _s.SaveSettingsAsync(s => s.DesiredRetention = 0.95);
        var strict = (await _s.StatusAsync(TwoPointers)).Schedule.Due;

        Assert.True(strict < relaxed);
    }

    [Fact]
    public void A_stored_retention_out_of_range_is_clamped_rather_than_crashing_the_plan()
    {
        var input = new PlannerInput([], [], [], new Settings { DesiredRetention = 5 }, Start, TimeZoneInfo.Utc,
            [new ProblemSet { Id = ProblemSet.AlgorithmsId, Slug = "algorithms", Name = "Algorithms", ProblemsPerDay = 0 }]);

        var snapshot = Planner.Build(input);

        Assert.Equal(0.97, snapshot.Fsrs.DesiredRetention);
        Assert.Equal(1, snapshot.Plans.Single().Slots);
        Assert.Empty(snapshot.Plans.Single().Items);
        Assert.True(snapshot.Plans.Single().IsComplete);
    }

    [Fact]
    public void A_cycle_of_merged_patterns_does_not_hang()
    {
        var a = new Pattern { Id = 1, Slug = "a", Name = "A", MergedIntoId = 2 };
        var b = new Pattern { Id = 2, Slug = "b", Name = "B", MergedIntoId = 1 };

        var resolve = Planner.PatternResolver([a, b]);

        Assert.InRange(resolve(1), 1, 2);
    }
}
