using LeetCoach.Core.Attempts;
using LeetCoach.Core.Common;
using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Workspace;

public sealed record RunOutcome(RunResult Result, Attempt Attempt);

/// <summary>A paused Attempt and enough of its Problem to name it on the lock screen. <see cref="Slug"/> is null if the Problem has gone.</summary>
public sealed record PausedAttempt(Attempt Attempt, string? Slug, string Title, int? ExpectedMinutes);

/// <summary>
/// The workspace's operations: starting and ending Attempts, revealing Hints, Run and Submit (spec §6).
/// Every user-triggered operation returns an <see cref="OperationResult{T}"/> instead of throwing,
/// so a stale tab or a double click shows a message rather than an error page.
/// </summary>
public sealed class WorkspaceService(
    IProblemStore problems, IAttemptStore attempts, ICodeRunner runner, IClock clock, PauseBroadcast pauseBroadcast)
{
    private const int MaxConcurrencyRetries = 3;

    public Task<IReadOnlyList<ProblemSummary>> ListProblemsAsync(CancellationToken cancellationToken) =>
        problems.ListAcceptedAsync(cancellationToken);

    public Task<Problem?> GetProblemAsync(string slug, CancellationToken cancellationToken) =>
        problems.GetBySlugAsync(slug, cancellationToken);

    public Task<IReadOnlyList<Attempt>> ListAttemptsAsync(CancellationToken cancellationToken) =>
        attempts.ListAsync(cancellationToken);

    /// <summary>The Problem's most recent Attempt, after closing it if it has been abandoned.</summary>
    public async Task<Attempt?> GetLatestAttemptAsync(int problemId, CancellationToken cancellationToken)
    {
        var latest = await attempts.GetLatestForProblemAsync(problemId, cancellationToken);
        if (latest is not null && latest.IsAbandonedAt(clock.UtcNow))
        {
            var wasPaused = latest.IsPaused;
            latest.Abandon(clock.UtcNow);
            if (!await attempts.TryUpdateAsync(latest, cancellationToken))
            {
                latest = await attempts.GetAsync(latest.Id, cancellationToken);
            }
            else if (wasPaused)
            {
                pauseBroadcast.Notify();
            }
        }

        return latest;
    }

    /// <summary>
    /// The paused Attempt that locks the app, if there is one, after closing any pause that ran past the
    /// abandonment limit. Should two be paused at once (two tabs racing), the one paused first wins.
    /// </summary>
    public async Task<PausedAttempt?> GetPausedAttemptAsync(CancellationToken cancellationToken)
    {
        var paused = (await attempts.ListOpenAsync(cancellationToken)).Where(a => a.IsPaused).ToList();
        if (paused.Count == 0)
        {
            return null;
        }

        var stillPaused = new List<Attempt>();
        var closed = false;
        foreach (var attempt in paused)
        {
            if (!attempt.IsAbandonedAt(clock.UtcNow))
            {
                stillPaused.Add(attempt);
                continue;
            }

            attempt.Abandon(clock.UtcNow);
            if (await attempts.TryUpdateAsync(attempt, cancellationToken))
            {
                closed = true;
            }
            else if (await attempts.GetAsync(attempt.Id, cancellationToken) is { IsOpen: true, IsPaused: true } fresh)
            {
                // Changed elsewhere in the meantime; it is still paused, so it still locks.
                stillPaused.Add(fresh);
            }
        }

        if (closed)
        {
            pauseBroadcast.Notify();
        }

        var locking = stillPaused.OrderBy(a => a.PausedAt).ThenBy(a => a.Id).FirstOrDefault();
        if (locking is null)
        {
            return null;
        }

        var problem = (await problems.ListAcceptedAsync(cancellationToken)).FirstOrDefault(p => p.Id == locking.ProblemId);
        return new PausedAttempt(locking, problem?.Slug, problem?.Title ?? "A problem", problem?.ExpectedMinutes);
    }

    /// <summary>Pauses an open Attempt: its clock stops, and the app is locked until it is resumed (spec §12).</summary>
    public async Task<OperationResult<Attempt>> PauseAsync(int attemptId, CancellationToken cancellationToken)
    {
        if (await GetPausedAttemptAsync(cancellationToken) is { } other && other.Attempt.Id != attemptId)
        {
            return OperationResult<Attempt>.Failure($"“{other.Title}” is already paused. Resume it first.");
        }

        var paused = await MutateAsync(attemptId, a => a.Pause(clock.UtcNow), cancellationToken);
        if (paused.Succeeded)
        {
            pauseBroadcast.Notify();
        }

        return paused;
    }

    /// <summary>
    /// Resumes a paused Attempt. A pause that ran past the abandonment limit can't be resumed: the Attempt
    /// is closed as Failed instead, exactly as the sweep would have closed it.
    /// </summary>
    public async Task<OperationResult<Attempt>> ResumeAsync(int attemptId, CancellationToken cancellationToken)
    {
        var abandoned = false;
        var resumed = await MutateAsync(
            attemptId,
            a =>
            {
                abandoned = a.IsAbandonedAt(clock.UtcNow);
                if (abandoned)
                {
                    a.Abandon(clock.UtcNow);
                }
                else
                {
                    a.Resume(clock.UtcNow);
                }
            },
            cancellationToken);

        if (resumed.Succeeded)
        {
            pauseBroadcast.Notify();
        }

        return resumed.Succeeded && abandoned
            ? OperationResult<Attempt>.Failure("This attempt was paused for more than 24 hours, so it was closed as Failed.")
            : resumed;
    }

    /// <summary>
    /// Starts an Attempt, or returns the Problem's open Attempt if there already is one.
    /// Attempts start on the first action (an edit, a Run or a Hint), so browsing a Problem never counts.
    /// </summary>
    public async Task<OperationResult<Attempt>> StartAttemptAsync(
        Problem problem, int? targetPatternId, string code, CancellationToken cancellationToken)
    {
        // Only the Catalogue is practised: a Draft hasn't been reviewed, and its Attempts would count for its Patterns.
        if (problem.Status != ProblemStatus.Accepted)
        {
            return OperationResult<Attempt>.Failure("This problem is a draft. Accept it in Drafts before practising it.");
        }

        var target = targetPatternId ?? problem.DefaultTargetPatternId;
        if (target is null)
        {
            return OperationResult<Attempt>.Failure("This problem isn't linked to any pattern, so it can't be practised yet.");
        }

        if (problem.Patterns.All(p => p.PatternId != target))
        {
            return OperationResult<Attempt>.Failure("That pattern isn't one of this problem's patterns.");
        }

        // Close an abandoned Attempt first, so it can't be resumed.
        await GetLatestAttemptAsync(problem.Id, cancellationToken);

        var attempt = await attempts.AddOrGetOpenAsync(Attempt.Start(problem.Id, target.Value, code, clock.UtcNow), cancellationToken);
        return OperationResult<Attempt>.Success(attempt);
    }

    /// <summary>Changes which of the Problem's Patterns an Attempt practises, before its first Run.</summary>
    public Task<OperationResult<Attempt>> ChangeTargetPatternAsync(
        Problem problem, int attemptId, int patternId, CancellationToken cancellationToken) =>
        problem.Patterns.Any(p => p.PatternId == patternId)
            ? MutateAsync(attemptId, a => a.ChangeTarget(patternId, clock.UtcNow), cancellationToken)
            : Task.FromResult(OperationResult<Attempt>.Failure("That pattern isn't one of this problem's patterns."));

    public Task<OperationResult<Attempt>> SaveCodeAsync(int attemptId, string code, CancellationToken cancellationToken) =>
        MutateAsync(attemptId, a => a.SaveCode(code, clock.UtcNow), cancellationToken);

    public Task<OperationResult<Attempt>> RevealHintAsync(Problem problem, int attemptId, CancellationToken cancellationToken) =>
        MutateAsync(attemptId, a => a.RevealNextHint(problem.Hints.Count, clock.UtcNow), cancellationToken);

    public Task<OperationResult<Attempt>> GiveUpAsync(int attemptId, CancellationToken cancellationToken) =>
        MutateAsync(attemptId, a => a.GiveUp(clock.UtcNow), cancellationToken);

    public Task<OperationResult<Attempt>> RevealSolutionAsync(int attemptId, CancellationToken cancellationToken) =>
        MutateAsync(attemptId, a => a.RevealSolution(clock.UtcNow), cancellationToken);

    public Task<OperationResult<Attempt>> ChooseOutcomeAsync(
        int attemptId, Outcome outcome, string? notes, CancellationToken cancellationToken) =>
        MutateAsync(attemptId, a => a.ChooseOutcome(outcome, notes), cancellationToken);

    public Task<OperationResult<Attempt>> SaveNotesAsync(int attemptId, string? notes, CancellationToken cancellationToken) =>
        MutateAsync(attemptId, a => a.SetNotes(notes), cancellationToken);

    /// <summary>Runs the code against the visible Test Cases and the custom inputs (each a JSON array of arguments).</summary>
    public async Task<OperationResult<RunOutcome>> RunAsync(
        Problem problem, int attemptId, string code, IReadOnlyList<string> customInputs, CancellationToken cancellationToken)
    {
        var current = await attempts.GetAsync(attemptId, cancellationToken);
        if (current is not { IsOpen: true })
        {
            return OperationResult<RunOutcome>.Failure("This attempt has already ended.");
        }

        if (current.IsPaused)
        {
            return OperationResult<RunOutcome>.Failure("This attempt is paused. Resume it to carry on.");
        }

        var cases = VisibleCases(problem)
            .Concat(customInputs.Select((input, i) => RunCase.Custom($"Custom {i + 1}", input)))
            .ToList();
        var result = await runner.RunAsync(Request(problem, code, cases, RunMode.Run), cancellationToken);

        var saved = await MutateAsync(attemptId, a => a.RecordRun(code, clock.UtcNow), cancellationToken);
        return saved.Succeeded
            ? OperationResult<RunOutcome>.Success(new RunOutcome(result, saved.Value))
            : OperationResult<RunOutcome>.Failure(saved.Error!);
    }

    /// <summary>Runs the code against every Test Case; a pass ends the Attempt.</summary>
    public async Task<OperationResult<RunOutcome>> SubmitAsync(
        Problem problem, int attemptId, string code, CancellationToken cancellationToken)
    {
        var current = await attempts.GetAsync(attemptId, cancellationToken);
        if (current is not { IsOpen: true })
        {
            return OperationResult<RunOutcome>.Failure("This attempt has already ended.");
        }

        if (current.IsPaused)
        {
            return OperationResult<RunOutcome>.Failure("This attempt is paused. Resume it to carry on.");
        }

        var result = await runner.RunAsync(Request(problem, code, AllCases(problem), RunMode.Submit), cancellationToken);
        if (result.Status == RunStatus.InternalError)
        {
            // Not the solution's fault, so it doesn't count as a Submit.
            var unchanged = await MutateAsync(attemptId, a => a.SaveCode(code, clock.UtcNow), cancellationToken);
            return unchanged.Succeeded
                ? OperationResult<RunOutcome>.Success(new RunOutcome(result, unchanged.Value))
                : OperationResult<RunOutcome>.Failure(unchanged.Error!);
        }

        var saved = await MutateAsync(attemptId, a => a.RecordSubmit(code, result.AllPassed, clock.UtcNow), cancellationToken);
        return saved.Succeeded
            ? OperationResult<RunOutcome>.Success(new RunOutcome(result, saved.Value))
            : OperationResult<RunOutcome>.Failure(saved.Error!);
    }

    /// <summary>Closes every Attempt with no activity for 24 hours as Failed. Returns how many were closed.</summary>
    public async Task<int> CloseAbandonedAttemptsAsync(CancellationToken cancellationToken)
    {
        var closed = 0;
        var unlocked = false;
        foreach (var attempt in await attempts.ListOpenAsync(cancellationToken))
        {
            if (attempt.IsAbandonedAt(clock.UtcNow))
            {
                var wasPaused = attempt.IsPaused;
                attempt.Abandon(clock.UtcNow);
                if (await attempts.TryUpdateAsync(attempt, cancellationToken))
                {
                    closed++;
                    unlocked |= wasPaused;
                }
            }
        }

        if (unlocked)
        {
            pauseBroadcast.Notify();
        }

        return closed;
    }

    public static IReadOnlyList<RunCase> VisibleCases(Problem problem) =>
        problem.TestCases
            .Where(t => !t.IsHidden)
            .OrderBy(t => t.Order)
            .Select((t, i) => RunCase.FromTestCase(t, $"Example {i + 1}"))
            .ToList();

    public static IReadOnlyList<RunCase> AllCases(Problem problem)
    {
        var visible = VisibleCases(problem);
        var hidden = problem.TestCases
            .Where(t => t.IsHidden)
            .OrderBy(t => t.Order)
            .Select((t, i) => RunCase.FromTestCase(t, t.IsLarge ? $"Hidden test {i + 1} (large input)" : $"Hidden test {i + 1}"));
        return [.. visible, .. hidden];
    }

    private static RunRequest Request(Problem problem, string code, IReadOnlyList<RunCase> cases, RunMode mode) =>
        new(problem.Signature, problem.Comparison, problem.CheckerCode, problem.TimeLimitMs, code, cases, mode, problem.AnswerRules, problem.ProvidedTypes);

    private async Task<OperationResult<Attempt>> MutateAsync(
        int attemptId, Action<Attempt> change, CancellationToken cancellationToken)
    {
        for (var attemptNumber = 0; attemptNumber < MaxConcurrencyRetries; attemptNumber++)
        {
            var attempt = await attempts.GetAsync(attemptId, cancellationToken);
            if (attempt is null)
            {
                return OperationResult<Attempt>.Failure("That attempt no longer exists.");
            }

            try
            {
                change(attempt);
            }
            catch (AttemptStateException ex)
            {
                return OperationResult<Attempt>.Failure(ex.Message);
            }

            if (await attempts.TryUpdateAsync(attempt, cancellationToken))
            {
                return OperationResult<Attempt>.Success(attempt);
            }
        }

        return OperationResult<Attempt>.Failure("This attempt keeps changing in another tab. Reload the page to continue.");
    }
}
