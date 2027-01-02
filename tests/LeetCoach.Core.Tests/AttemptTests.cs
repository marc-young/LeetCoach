using LeetCoach.Core.Attempts;

namespace LeetCoach.Core.Tests;

public sealed class AttemptTests
{
    private static readonly DateTime Start = new(2026, 10, 20, 9, 0, 0, DateTimeKind.Utc);

    private static Attempt Open() => Attempt.Start(problemId: 1, targetPatternId: 2, code: "starter", Start);

    [Fact]
    public void A_new_attempt_is_open()
    {
        var attempt = Open();

        Assert.True(attempt.IsOpen);
        Assert.Null(attempt.Outcome);
        Assert.Equal("starter", attempt.CurrentCode);
    }

    [Fact]
    public void A_passing_submit_without_hints_waits_for_the_users_choice()
    {
        var attempt = Open();
        attempt.SaveCode("solution", Start.AddMinutes(19));

        attempt.RecordSubmit("solution", passed: true, Start.AddMinutes(20));

        Assert.False(attempt.IsOpen);
        Assert.True(attempt.IsAwaitingOutcome);
        Assert.Equal(AttemptEndReason.Passed, attempt.EndReason);
        Assert.Equal("solution", attempt.FinalCode);
        Assert.Equal(TimeSpan.FromMinutes(20), attempt.TimeSpent);
    }

    [Fact]
    public void A_passing_submit_after_a_hint_is_Hinted_automatically()
    {
        var attempt = Open();
        attempt.RevealNextHint(hintCount: 3, Start.AddMinutes(5));

        attempt.RecordSubmit("solution", passed: true, Start.AddMinutes(10));

        Assert.Equal(Outcome.Hinted, attempt.Outcome);
        Assert.False(attempt.IsAwaitingOutcome);
    }

    [Fact]
    public void A_failing_submit_keeps_the_attempt_open()
    {
        var attempt = Open();

        attempt.RecordSubmit("wrong", passed: false, Start.AddMinutes(5));

        Assert.True(attempt.IsOpen);
        Assert.Equal(1, attempt.SubmitCount);
        Assert.Equal("wrong", attempt.LastSubmittedCode);
    }

    [Theory]
    [InlineData(Outcome.Hinted)]
    [InlineData(Outcome.Struggled)]
    [InlineData(Outcome.Clean)]
    public void The_user_picks_the_outcome_of_a_passed_attempt(Outcome outcome)
    {
        var attempt = Open();
        attempt.RecordSubmit("solution", passed: true, Start.AddMinutes(5));

        attempt.ChooseOutcome(outcome, "  used a deque  ");

        Assert.Equal(outcome, attempt.Outcome);
        Assert.Equal("used a deque", attempt.Notes);
    }

    [Fact]
    public void A_passed_attempt_cannot_be_marked_Failed()
    {
        var attempt = Open();
        attempt.RecordSubmit("solution", passed: true, Start.AddMinutes(5));

        Assert.Throws<AttemptStateException>(() => attempt.ChooseOutcome(Outcome.Failed, null));
    }

    [Fact]
    public void An_outcome_can_only_be_chosen_once()
    {
        var attempt = Open();
        attempt.RecordSubmit("solution", passed: true, Start.AddMinutes(5));
        attempt.ChooseOutcome(Outcome.Clean, null);

        Assert.Throws<AttemptStateException>(() => attempt.ChooseOutcome(Outcome.Struggled, null));
    }

    [Fact]
    public void An_open_attempt_has_no_outcome_to_choose()
    {
        Assert.Throws<AttemptStateException>(() => Open().ChooseOutcome(Outcome.Clean, null));
    }

    [Fact]
    public void Giving_up_ends_the_attempt_as_Failed()
    {
        var attempt = Open();
        attempt.SaveCode("partial", Start.AddMinutes(3));

        attempt.GiveUp(Start.AddMinutes(4));

        Assert.Equal(Outcome.Failed, attempt.Outcome);
        Assert.Equal(AttemptEndReason.GaveUp, attempt.EndReason);
        Assert.Equal("partial", attempt.FinalCode);
    }

    [Fact]
    public void Revealing_the_solution_ends_the_attempt_as_Failed()
    {
        var attempt = Open();

        attempt.RevealSolution(Start.AddMinutes(4));

        Assert.Equal(Outcome.Failed, attempt.Outcome);
        Assert.Equal(AttemptEndReason.RevealedSolution, attempt.EndReason);
    }

    [Fact]
    public void An_attempt_is_abandoned_after_24_hours_without_activity_and_ends_when_activity_stopped()
    {
        var attempt = Open();
        var lastEdit = Start.AddHours(1);
        attempt.SaveCode("x", lastEdit);

        Assert.False(attempt.IsAbandonedAt(lastEdit.AddHours(23)));
        Assert.True(attempt.IsAbandonedAt(lastEdit.AddHours(24)));

        attempt.Abandon(lastEdit.AddHours(30));

        Assert.Equal(Outcome.Failed, attempt.Outcome);
        Assert.Equal(AttemptEndReason.Abandoned, attempt.EndReason);
        Assert.Equal(lastEdit, attempt.EndedAt);
    }

    [Fact]
    public void A_recently_active_attempt_cannot_be_abandoned()
    {
        Assert.Throws<AttemptStateException>(() => Open().Abandon(Start.AddHours(1)));
    }

    [Fact]
    public void Hints_are_revealed_in_order_and_cannot_run_out_of_bounds()
    {
        var attempt = Open();

        Assert.Equal(1, attempt.RevealNextHint(2, Start));
        Assert.Equal(2, attempt.RevealNextHint(2, Start));
        Assert.Throws<AttemptStateException>(() => attempt.RevealNextHint(2, Start));
    }

    [Fact]
    public void Nothing_but_notes_can_change_after_the_attempt_ends()
    {
        var attempt = Open();
        attempt.GiveUp(Start);

        Assert.Throws<AttemptStateException>(() => attempt.SaveCode("x", Start));
        Assert.Throws<AttemptStateException>(() => attempt.RecordRun(Start));
        Assert.Throws<AttemptStateException>(() => attempt.RecordSubmit("x", true, Start));
        Assert.Throws<AttemptStateException>(() => attempt.RevealNextHint(3, Start));
        Assert.Throws<AttemptStateException>(() => attempt.GiveUp(Start));

        attempt.SetNotes("try a monotonic deque next time");
        Assert.Equal("try a monotonic deque next time", attempt.Notes);
    }

    [Fact]
    public void Paused_time_does_not_count_towards_time_spent()
    {
        var attempt = Open();
        attempt.Pause(Start.AddMinutes(10));
        attempt.Resume(Start.AddMinutes(40));

        attempt.RecordSubmit("solution", passed: true, Start.AddMinutes(50));

        Assert.Equal(TimeSpan.FromMinutes(20), attempt.TimeSpent);
        Assert.Equal(TimeSpan.FromMinutes(30), attempt.PausedTime(Start.AddHours(5)));
    }

    [Fact]
    public void The_clock_stands_still_while_paused()
    {
        var attempt = Open();
        attempt.Pause(Start.AddMinutes(10));

        Assert.True(attempt.IsPaused);
        Assert.Equal(Start.AddMinutes(10), attempt.PausedAt);
        Assert.Equal(TimeSpan.FromMinutes(10), attempt.ActiveTime(Start.AddMinutes(10)));
        Assert.Equal(TimeSpan.FromMinutes(10), attempt.ActiveTime(Start.AddHours(3)));
    }

    [Fact]
    public void Several_pauses_all_come_off()
    {
        var attempt = Open();
        attempt.Pause(Start.AddMinutes(5));
        attempt.Resume(Start.AddMinutes(10));
        attempt.Pause(Start.AddMinutes(20));
        attempt.Resume(Start.AddMinutes(35));

        attempt.GiveUp(Start.AddMinutes(40));

        Assert.Equal(2, attempt.Pauses.Count);
        Assert.Equal(TimeSpan.FromMinutes(20), attempt.TimeSpent);
    }

    [Fact]
    public void While_paused_the_only_action_is_resume()
    {
        var attempt = Open();
        attempt.Pause(Start.AddMinutes(1));

        Assert.Throws<AttemptStateException>(() => attempt.SaveCode("x", Start.AddMinutes(2)));
        Assert.Throws<AttemptStateException>(() => attempt.RecordRun(Start.AddMinutes(2)));
        Assert.Throws<AttemptStateException>(() => attempt.RecordSubmit("x", true, Start.AddMinutes(2)));
        Assert.Throws<AttemptStateException>(() => attempt.RevealNextHint(3, Start.AddMinutes(2)));
        Assert.Throws<AttemptStateException>(() => attempt.ChangeTarget(5, Start.AddMinutes(2)));
        Assert.Throws<AttemptStateException>(() => attempt.GiveUp(Start.AddMinutes(2)));
        Assert.Throws<AttemptStateException>(() => attempt.RevealSolution(Start.AddMinutes(2)));
        Assert.Throws<AttemptStateException>(() => attempt.Pause(Start.AddMinutes(2)));
        Assert.Equal("starter", attempt.CurrentCode);

        attempt.Resume(Start.AddMinutes(3));
        attempt.SaveCode("x", Start.AddMinutes(4));
        Assert.Equal("x", attempt.CurrentCode);
    }

    [Fact]
    public void Only_a_paused_open_attempt_can_be_resumed()
    {
        Assert.Throws<AttemptStateException>(() => Open().Resume(Start));

        var ended = Open();
        ended.GiveUp(Start);
        Assert.Throws<AttemptStateException>(() => ended.Pause(Start));
        Assert.Throws<AttemptStateException>(() => ended.Resume(Start));
    }

    [Fact]
    public void A_pause_counts_as_activity_but_does_not_stop_the_abandonment_clock()
    {
        var attempt = Open();
        var paused = Start.AddHours(2);
        attempt.Pause(paused);

        Assert.False(attempt.IsAbandonedAt(paused.AddHours(23)));
        Assert.True(attempt.IsAbandonedAt(paused.AddHours(24)));

        attempt.Abandon(paused.AddHours(30));

        // It ended when the pause began, and the pause is closed there, so time spent is the two hours before it.
        Assert.Equal(paused, attempt.EndedAt);
        Assert.False(attempt.IsPaused);
        Assert.Equal(Outcome.Failed, attempt.Outcome);
        Assert.Equal(TimeSpan.FromHours(2), attempt.TimeSpent);
    }

    [Fact]
    public void Resuming_is_activity()
    {
        var attempt = Open();
        attempt.Pause(Start.AddHours(1));
        attempt.Resume(Start.AddHours(20));

        Assert.False(attempt.IsAbandonedAt(Start.AddHours(43)));
    }

    [Fact]
    public void A_clock_that_went_backwards_never_makes_time_negative()
    {
        var attempt = Open();
        attempt.Pause(Start.AddMinutes(30));
        attempt.Resume(Start.AddMinutes(10));

        Assert.Equal(attempt.Pauses[0].StartedAt, attempt.Pauses[0].EndedAt);
        Assert.Equal(Start.AddMinutes(30), attempt.LastActivityAt);
        Assert.Equal(TimeSpan.Zero, Open().ActiveTime(Start.AddMinutes(-5)));
    }

    [Fact]
    public void A_pause_outside_the_attempt_counts_only_where_it_overlaps()
    {
        var attempt = Open();
        attempt.Pauses = [new AttemptPause(Start.AddMinutes(-30), Start.AddMinutes(5)), new AttemptPause(Start.AddMinutes(15), null)];
        attempt.EndedAt = Start.AddMinutes(20);

        Assert.Equal(TimeSpan.FromMinutes(10), attempt.PausedTime(Start.AddHours(1)));
        Assert.Equal(TimeSpan.FromMinutes(10), attempt.TimeSpent);
    }
}
