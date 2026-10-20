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

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private WorkspaceService Service() => new(new SingleProblemStore(_problem), _attempts, _runner, _clock);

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

    private sealed class FakeClock : IClock
    {
        public DateTime UtcNow { get; set; }
    }

    private sealed class SingleProblemStore(Problem problem) : IProblemStore
    {
        public Task<IReadOnlyList<ProblemSummary>> ListAcceptedAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProblemSummary>>([new ProblemSummary(problem.Id, problem.Slug, problem.Title, problem.Difficulty, problem.ExpectedMinutes, [])]);

        public Task<Problem?> GetBySlugAsync(string slug, CancellationToken cancellationToken) =>
            Task.FromResult(slug == problem.Slug ? problem : null);
    }

    private sealed class FakeRunner : ICodeRunner
    {
        public RunRequest? LastRequest { get; private set; }

        public bool PassEverything { get; set; }

        public bool Internal { get; set; }

        public Task<RunResult> RunAsync(RunRequest request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            if (Internal)
            {
                return Task.FromResult(RunResult.Internal("judge down", request.Cases.Count, TimeSpan.Zero));
            }

            var cases = request.Cases.Select((c, i) => new CaseResult(
                i, c.Label, c.IsHidden, c.IsCustom,
                PassEverything || c.IsCustom ? (c.IsCustom ? CaseVerdict.Executed : CaseVerdict.Passed) : CaseVerdict.WrongAnswer,
                null, null, null, "", false, 1, null, null)).ToList();
            return Task.FromResult(new RunResult(RunStatus.Completed, [], cases, cases.Count, null, TimeSpan.Zero));
        }
    }

    /// <summary>Behaves like the database store: copies on read and write, and checks the concurrency token.</summary>
    private sealed class InMemoryAttemptStore : IAttemptStore
    {
        private readonly Dictionary<int, Attempt> _rows = [];
        private int _nextId = 1;

        public int ConflictsRemaining { get; set; }

        public Task<Attempt?> GetAsync(int id, CancellationToken cancellationToken) =>
            Task.FromResult(_rows.TryGetValue(id, out var row) ? Copy(row) : null);

        public Task<Attempt?> GetLatestForProblemAsync(int problemId, CancellationToken cancellationToken) =>
            Task.FromResult(_rows.Values.Where(a => a.ProblemId == problemId).OrderByDescending(a => a.StartedAt).ThenByDescending(a => a.Id).Select(Copy).FirstOrDefault());

        public Task<IReadOnlyList<Attempt>> ListOpenAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Attempt>>(_rows.Values.Where(a => a.IsOpen).Select(Copy).ToList());

        public Task<IReadOnlyList<Attempt>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Attempt>>(_rows.Values.Select(Copy).ToList());

        public Task<Attempt> AddOrGetOpenAsync(Attempt attempt, CancellationToken cancellationToken)
        {
            var open = _rows.Values.FirstOrDefault(a => a.ProblemId == attempt.ProblemId && a.IsOpen);
            if (open is not null)
            {
                return Task.FromResult(Copy(open));
            }

            attempt.Id = _nextId++;
            _rows[attempt.Id] = Copy(attempt);
            return Task.FromResult(attempt);
        }

        public Task<bool> TryUpdateAsync(Attempt attempt, CancellationToken cancellationToken)
        {
            if (ConflictsRemaining > 0)
            {
                ConflictsRemaining--;
                return Task.FromResult(false);
            }

            if (_rows[attempt.Id].Version != attempt.Version)
            {
                return Task.FromResult(false);
            }

            attempt.Version++;
            _rows[attempt.Id] = Copy(attempt);
            return Task.FromResult(true);
        }

        private static Attempt Copy(Attempt a) => new()
        {
            Id = a.Id,
            ProblemId = a.ProblemId,
            TargetPatternId = a.TargetPatternId,
            StartedAt = a.StartedAt,
            LastActivityAt = a.LastActivityAt,
            EndedAt = a.EndedAt,
            EndReason = a.EndReason,
            Outcome = a.Outcome,
            HintsRevealed = a.HintsRevealed,
            RunCount = a.RunCount,
            SubmitCount = a.SubmitCount,
            CurrentCode = a.CurrentCode,
            LastSubmittedCode = a.LastSubmittedCode,
            FinalCode = a.FinalCode,
            Notes = a.Notes,
            Version = a.Version,
        };
    }
}
