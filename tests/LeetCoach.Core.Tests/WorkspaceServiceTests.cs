using LeetCoach.Core.Attempts;
using LeetCoach.Core.Common;
using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;
using LeetCoach.Core.Workspace;

namespace LeetCoach.Core.Tests;

public sealed class WorkspaceServiceTests
{
    private static readonly DateTime Now = new(2026, 10, 20, 9, 0, 0, DateTimeKind.Utc);

    private readonly FakeClock _clock = new() { UtcNow = Now };
    private readonly InMemoryAttemptStore _attempts = new();
    private readonly FakeRunner _runner = new();
    private readonly Problem _problem = ProblemTests.ValidProblem();
    private readonly PauseBroadcast _broadcast = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private WorkspaceService Service() => new(new SingleProblemStore(_problem), _attempts, _runner, _clock, _broadcast);

    [Fact]
    public async Task Starting_twice_resumes_the_open_attempt()
    {
        var service = Service();

        var first = await service.StartAttemptAsync(_problem, null, "a", Token);
        var second = await service.StartAttemptAsync(_problem, null, "b", Token);

        Assert.Equal(first.Value.Id, second.Value.Id);
        Assert.Equal(7, first.Value.TargetPatternId);
    }

    [Fact]
    public async Task An_attempt_cannot_target_a_pattern_the_problem_lacks()
    {
        var result = await Service().StartAttemptAsync(_problem, targetPatternId: 99, "a", Token);

        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Run_uses_visible_cases_plus_custom_inputs_and_counts_the_run()
    {
        var service = Service();
        var attempt = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;

        var run = await service.RunAsync(_problem, attempt.Id, "code", ["[3]"], Token);

        Assert.True(run.Succeeded);
        Assert.Equal(RunMode.Run, _runner.LastRequest!.Mode);
        Assert.Equal(["Example 1", "Custom 1"], _runner.LastRequest.Cases.Select(c => c.Label));
        Assert.Equal(1, run.Value.Attempt.RunCount);
        Assert.Equal("code", run.Value.Attempt.CurrentCode);
    }

    [Fact]
    public async Task Run_and_submit_hand_the_judge_the_problems_answer_rules_and_provided_types()
    {
        _problem.AnswerRules = AnswerRules.NoLoops;
        _problem.ProvidedTypes = "public record Employee(string Name);";
        var service = Service();
        var attempt = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;

        await service.RunAsync(_problem, attempt.Id, "code", [], Token);
        var run = _runner.LastRequest!;
        await service.SubmitAsync(_problem, attempt.Id, "code", Token);
        var submit = _runner.LastRequest!;

        Assert.Equal((AnswerRules.NoLoops, AnswerRules.NoLoops), (run.AnswerRules, submit.AnswerRules));
        Assert.Equal((_problem.ProvidedTypes, _problem.ProvidedTypes), (run.ProvidedTypes, submit.ProvidedTypes));
    }

    [Fact]
    public async Task A_passing_submit_ends_the_attempt_and_awaits_the_outcome()
    {
        var service = Service();
        var attempt = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;
        _runner.PassEverything = true;

        var submit = await service.SubmitAsync(_problem, attempt.Id, "solution", Token);

        Assert.Equal(RunMode.Submit, _runner.LastRequest!.Mode);
        Assert.Equal(["Example 1", "Hidden test 1"], _runner.LastRequest.Cases.Select(c => c.Label));
        Assert.True(submit.Value.Attempt.IsAwaitingOutcome);

        var chosen = await service.ChooseOutcomeAsync(attempt.Id, Outcome.Clean, "easy", Token);
        Assert.Equal(Outcome.Clean, chosen.Value.Outcome);
    }

    [Fact]
    public async Task A_judge_failure_does_not_count_as_a_submit()
    {
        var service = Service();
        var attempt = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;
        _runner.Internal = true;

        var submit = await service.SubmitAsync(_problem, attempt.Id, "solution", Token);

        Assert.Equal(0, submit.Value.Attempt.SubmitCount);
        Assert.True(submit.Value.Attempt.IsOpen);
    }

    [Fact]
    public async Task Code_saved_while_a_run_is_judged_is_kept()
    {
        var service = Service();
        var attempt = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;
        _runner.WhileJudging = () => service.SaveCodeAsync(attempt.Id, "newer", Token);

        var run = await service.RunAsync(_problem, attempt.Id, "code", [], Token);

        Assert.Equal("newer", run.Value.Attempt.CurrentCode);
        Assert.Equal("newer", (await _attempts.GetAsync(attempt.Id, Token))!.CurrentCode);
    }

    [Theory]
    [InlineData(false, false, 1, "code")]
    [InlineData(true, false, 1, "code")]
    [InlineData(false, true, 0, null)]
    public async Task Code_saved_while_a_submit_is_judged_is_kept(bool passes, bool judgeFails, int submits, string? submitted)
    {
        var service = Service();
        var attempt = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;
        _runner.PassEverything = passes;
        _runner.Internal = judgeFails;
        _runner.WhileJudging = () => service.SaveCodeAsync(attempt.Id, "newer", Token);

        var submit = await service.SubmitAsync(_problem, attempt.Id, "code", Token);

        var stored = (await _attempts.GetAsync(attempt.Id, Token))!;
        Assert.True(submit.Succeeded);
        Assert.Equal("newer", stored.CurrentCode);
        Assert.Equal(submits, stored.SubmitCount);
        Assert.Equal(submitted, stored.LastSubmittedCode);
        Assert.Equal(passes, !stored.IsOpen);
        Assert.Equal(passes ? "newer" : null, stored.FinalCode);
    }

    [Fact]
    public async Task A_run_cancelled_while_judging_keeps_the_code_that_was_run()
    {
        var service = Service();
        var attempt = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;
        using var leaving = CancellationTokenSource.CreateLinkedTokenSource(Token);
        _runner.WhileJudging = async () =>
        {
            await leaving.CancelAsync();
            leaving.Token.ThrowIfCancellationRequested();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.RunAsync(_problem, attempt.Id, "code", [], leaving.Token));

        Assert.Equal("code", (await _attempts.GetAsync(attempt.Id, Token))!.CurrentCode);
    }

    [Fact]
    public async Task Acting_on_an_ended_attempt_is_a_message_not_an_exception()
    {
        var service = Service();
        var attempt = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;
        await service.GiveUpAsync(attempt.Id, Token);

        var run = await service.RunAsync(_problem, attempt.Id, "code", [], Token);
        var hint = await service.RevealHintAsync(_problem, attempt.Id, Token);
        var giveUp = await service.GiveUpAsync(attempt.Id, Token);

        Assert.False(run.Succeeded);
        Assert.False(hint.Succeeded);
        Assert.False(giveUp.Succeeded);
        Assert.Null(_runner.LastRequest);
    }

    [Fact]
    public async Task A_conflicting_save_is_retried_on_fresh_state()
    {
        var service = Service();
        var attempt = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;
        _attempts.ConflictsRemaining = 2;

        var saved = await service.SaveCodeAsync(attempt.Id, "newer", Token);

        Assert.True(saved.Succeeded);
        Assert.Equal("newer", (await _attempts.GetAsync(attempt.Id, Token))!.CurrentCode);
    }

    [Fact]
    public async Task Endless_conflicts_give_up_with_a_message()
    {
        var service = Service();
        var attempt = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;
        _attempts.ConflictsRemaining = 10;

        var saved = await service.SaveCodeAsync(attempt.Id, "newer", Token);

        Assert.False(saved.Succeeded);
        Assert.Contains("another tab", saved.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Abandoned_attempts_are_closed_when_seen_and_by_the_sweep()
    {
        var service = Service();
        var attempt = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;
        _clock.UtcNow = Now.AddHours(25);

        var latest = await service.GetLatestAttemptAsync(_problem.Id, Token);

        Assert.Equal(AttemptEndReason.Abandoned, latest!.EndReason);
        Assert.Equal(0, await service.CloseAbandonedAttemptsAsync(Token));

        var next = (await service.StartAttemptAsync(_problem, null, "b", Token)).Value;
        Assert.NotEqual(attempt.Id, next.Id);
    }

    [Fact]
    public async Task Pausing_locks_until_resumed_and_tells_every_tab()
    {
        var service = Service();
        var heard = 0;
        _broadcast.Changed += () => heard++;
        var attempt = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;

        var paused = await service.PauseAsync(attempt.Id, Token);

        Assert.True(paused.Value.IsPaused);
        Assert.Equal(1, heard);
        var locking = await service.GetPausedAttemptAsync(Token);
        Assert.Equal(attempt.Id, locking!.Attempt.Id);
        Assert.Equal(_problem.Slug, locking.Slug);
        Assert.Equal(_problem.Title, locking.Title);

        _clock.UtcNow = Now.AddMinutes(30);
        var resumed = await service.ResumeAsync(attempt.Id, Token);

        Assert.False(resumed.Value.IsPaused);
        Assert.Equal(2, heard);
        Assert.Null(await service.GetPausedAttemptAsync(Token));
    }

    [Fact]
    public async Task Nothing_runs_while_paused()
    {
        var service = Service();
        var attempt = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;
        await service.PauseAsync(attempt.Id, Token);

        var run = await service.RunAsync(_problem, attempt.Id, "code", [], Token);
        var submit = await service.SubmitAsync(_problem, attempt.Id, "code", Token);
        var save = await service.SaveCodeAsync(attempt.Id, "code", Token);
        var hint = await service.RevealHintAsync(_problem, attempt.Id, Token);
        var giveUp = await service.GiveUpAsync(attempt.Id, Token);

        Assert.All([run.Error, submit.Error, save.Error, hint.Error, giveUp.Error], e => Assert.Contains("paused", e, StringComparison.Ordinal));
        Assert.Null(_runner.LastRequest);
        Assert.Equal("a", (await _attempts.GetAsync(attempt.Id, Token))!.CurrentCode);
    }

    [Fact]
    public async Task Only_one_attempt_can_be_paused_at_a_time()
    {
        var other = ProblemTests.ValidProblem();
        other.Id = _problem.Id + 1;
        var service = Service();
        var first = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;
        var second = (await service.StartAttemptAsync(other, null, "b", Token)).Value;
        await service.PauseAsync(first.Id, Token);

        var refused = await service.PauseAsync(second.Id, Token);

        Assert.False(refused.Succeeded);
        Assert.Contains("already paused", refused.Error, StringComparison.Ordinal);
        Assert.False((await _attempts.GetAsync(second.Id, Token))!.IsPaused);
    }

    [Fact]
    public async Task Pausing_twice_or_resuming_an_unpaused_attempt_is_a_message()
    {
        var service = Service();
        var attempt = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;

        Assert.False((await service.ResumeAsync(attempt.Id, Token)).Succeeded);
        Assert.True((await service.PauseAsync(attempt.Id, Token)).Succeeded);
        Assert.False((await service.PauseAsync(attempt.Id, Token)).Succeeded);
        Assert.False((await service.PauseAsync(999, Token)).Succeeded);
        Assert.False((await service.ResumeAsync(999, Token)).Succeeded);
    }

    [Fact]
    public async Task A_pause_past_the_abandonment_limit_closes_the_attempt_and_lifts_the_lock()
    {
        var service = Service();
        var heard = 0;
        _broadcast.Changed += () => heard++;
        var attempt = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;
        _clock.UtcNow = Now.AddMinutes(10);
        await service.PauseAsync(attempt.Id, Token);
        _clock.UtcNow = Now.AddHours(30);

        var resumed = await service.ResumeAsync(attempt.Id, Token);

        Assert.False(resumed.Succeeded);
        Assert.Contains("24 hours", resumed.Error, StringComparison.Ordinal);
        Assert.Equal(2, heard);
        var stored = (await _attempts.GetAsync(attempt.Id, Token))!;
        Assert.Equal(AttemptEndReason.Abandoned, stored.EndReason);
        Assert.Equal(TimeSpan.FromMinutes(10), stored.TimeSpent);
        Assert.Null(await service.GetPausedAttemptAsync(Token));
    }

    [Fact]
    public async Task The_lock_closes_an_overlong_pause_when_it_looks()
    {
        var service = Service();
        var heard = 0;
        _broadcast.Changed += () => heard++;
        var attempt = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;
        await service.PauseAsync(attempt.Id, Token);
        _clock.UtcNow = Now.AddHours(25);

        Assert.Null(await service.GetPausedAttemptAsync(Token));
        Assert.Equal(2, heard);
        Assert.Equal(AttemptEndReason.Abandoned, (await _attempts.GetAsync(attempt.Id, Token))!.EndReason);
    }

    [Fact]
    public async Task The_sweep_lifts_the_lock_of_an_overlong_pause()
    {
        var service = Service();
        var heard = 0;
        _broadcast.Changed += () => heard++;
        var attempt = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;
        await service.PauseAsync(attempt.Id, Token);
        _clock.UtcNow = Now.AddHours(25);

        Assert.Equal(1, await service.CloseAbandonedAttemptsAsync(Token));
        Assert.Equal(2, heard);
    }

    [Fact]
    public async Task A_broken_listener_does_not_stop_the_others_hearing()
    {
        var service = Service();
        var heard = 0;
        _broadcast.Changed += () => throw new InvalidOperationException("circuit gone");
        _broadcast.Changed += () => heard++;
        var attempt = (await service.StartAttemptAsync(_problem, null, "a", Token)).Value;

        Assert.True((await service.PauseAsync(attempt.Id, Token)).Succeeded);
        Assert.Equal(1, heard);
    }

    private sealed class SingleProblemStore(Problem problem) : IProblemStore
    {
        public Task<IReadOnlyList<ProblemSummary>> ListAcceptedAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProblemSummary>>([new ProblemSummary(problem.Id, problem.Slug, problem.Title, problem.Difficulty, problem.ExpectedMinutes, [], [.. problem.Patterns.Select(p => p.PatternId)])]);

        public Task<Problem?> GetBySlugAsync(string slug, CancellationToken cancellationToken) =>
            Task.FromResult(slug == problem.Slug ? problem : null);
    }

    private sealed class FakeRunner : ICodeRunner
    {
        public RunRequest? LastRequest { get; private set; }

        public bool PassEverything { get; set; }

        public bool Internal { get; set; }

        /// <summary>What else happens while the judge is working, e.g. an autosave or the page closing.</summary>
        public Func<Task>? WhileJudging { get; set; }

        public async Task<RunResult> RunAsync(RunRequest request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            if (WhileJudging is not null)
            {
                await WhileJudging();
            }

            if (Internal)
            {
                return RunResult.Internal("judge down", request.Cases.Count, TimeSpan.Zero);
            }

            var cases = request.Cases.Select((c, i) => new CaseResult(
                i, c.Label, c.IsHidden, c.IsCustom,
                PassEverything || c.IsCustom ? (c.IsCustom ? CaseVerdict.Executed : CaseVerdict.Passed) : CaseVerdict.WrongAnswer,
                null, null, null, "", false, 1, null, null)).ToList();
            return new RunResult(RunStatus.Completed, [], cases, cases.Count, null, TimeSpan.Zero);
        }
    }
}
