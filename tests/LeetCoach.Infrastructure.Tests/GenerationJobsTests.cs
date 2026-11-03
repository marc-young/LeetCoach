using LeetCoach.Core.Generation;
using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Generation;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>Background generations: progress, limits, cancellation, and failures that stay inside the job.</summary>
public sealed class GenerationJobsTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_job_reports_progress_and_ends_with_its_stored_draft()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var pattern = await world.PatternAsync("sliding-window");
        using var jobs = Jobs(world, new ScriptedGenerator(ScriptedGenerator.Reply(Drafts.LongestRun())));
        var changes = 0;
        jobs.Changed += () => Interlocked.Increment(ref changes);

        var started = await jobs.StartAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), Token);
        var finished = await WaitAsync(jobs, started.Value.Id);

        Assert.Equal(GenerationJobState.Succeeded, finished.State);
        Assert.Equal("steady-signal", finished.ProblemSlug);
        Assert.Equal("Sliding window", finished.PatternName);
        Assert.NotNull(finished.FinishedAt);
        Assert.True(finished.Log.Count >= 4, string.Join(" | ", finished.Log.Select(l => l.Message)));
        Assert.True(changes >= finished.Log.Count);
    }

    [Fact]
    public async Task One_job_per_pattern_runs_at_a_time_and_it_can_be_cancelled()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var pattern = await world.PatternAsync("sliding-window");
        var generator = new ScriptedGenerator(ScriptedGenerator.Reply(Drafts.LongestRun())) { Gate = new TaskCompletionSource() };
        using var jobs = Jobs(world, generator);

        var first = await jobs.StartAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), Token);
        await ReachedAsync(generator, 1);
        var duplicate = await jobs.StartAsync(new GenerationOrder(pattern.Id, Difficulty.Hard, null), Token);
        Assert.Equal(first.Value.Id, jobs.RunningFor(pattern.Id)?.Id);
        Assert.True(jobs.Cancel(first.Value.Id));
        var cancelled = await WaitAsync(jobs, first.Value.Id);

        Assert.False(duplicate.Succeeded);
        Assert.Contains("already being generated", duplicate.Error, StringComparison.Ordinal);
        Assert.Equal(GenerationJobState.Cancelled, cancelled.State);
        Assert.Null(jobs.RunningFor(pattern.Id));
        Assert.False(jobs.Cancel(first.Value.Id));
    }

    [Fact]
    public async Task At_most_three_run_at_once()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var generator = new ScriptedGenerator(ScriptedGenerator.Reply(Drafts.LongestRun())) { Gate = new TaskCompletionSource() };
        using var jobs = Jobs(world, generator);
        var patterns = (await world.Patterns.ListAsync(Token)).Where(p => p.ProblemSetId == ProblemSet.AlgorithmsId).Take(GenerationJobs.MaxRunning + 1).ToList();

        var results = new List<bool>();
        foreach (var pattern in patterns)
        {
            results.Add((await jobs.StartAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), Token)).Succeeded);
            await ReachedAsync(generator, Math.Min(results.Count, GenerationJobs.MaxRunning));
        }

        Assert.Equal([true, true, true, false], results);
        foreach (var job in jobs.List())
        {
            jobs.Cancel(job.Id);
            await WaitAsync(jobs, job.Id);
        }
    }

    [Fact]
    public async Task A_linq_pattern_runs_as_a_job_and_ends_with_its_fluency_draft()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var generator = new ScriptedGenerator(ScriptedGenerator.Reply(Drafts.OverdueLoans()));
        using var jobs = Jobs(world, generator);

        var started = await jobs.StartAsync(new GenerationOrder((await world.PatternAsync("linq-filtering-projection")).Id, Difficulty.Easy, null), Token);
        Assert.True(started.Succeeded, started.Error);
        var finished = await WaitAsync(jobs, started.Value.Id);

        Assert.True(finished.State == GenerationJobState.Succeeded, finished.Error + string.Join(" | ", finished.Details));
        Assert.Equal("overdue-shelf", finished.ProblemSlug);
        Assert.Equal(VerificationProfile.Fluency, Assert.Single(generator.Calls).Request.Profile);
        Assert.Contains(finished.Log, l => l.Message.Contains("Plain Solution", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_crashing_generator_or_listener_fails_only_its_job()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var pattern = await world.PatternAsync("sliding-window");
        using var jobs = Jobs(world, new CrashingGenerator());
        jobs.Changed += () => throw new InvalidOperationException("A page went away.");

        var started = await jobs.StartAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), Token);
        var finished = await WaitAsync(jobs, started.Value.Id);

        Assert.Equal(GenerationJobState.Failed, finished.State);
        Assert.Contains("unexpectedly", finished.Error, StringComparison.Ordinal);
        jobs.Dismiss(finished.Id);
        Assert.Null(jobs.Find(finished.Id));
    }

    [Fact]
    public async Task Without_a_key_nothing_starts()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var pattern = await world.PatternAsync("sliding-window");
        using var jobs = Jobs(world, new ScriptedGenerator(ScriptedGenerator.Reply(Drafts.LongestRun())) { UnavailableReason = "No key." });

        var started = await jobs.StartAsync(new GenerationOrder(pattern.Id, Difficulty.Easy, null), Token);

        Assert.Equal("No key.", started.Error);
        Assert.Empty(jobs.List());
    }

    private static GenerationJobs Jobs(GenerationWorld world, IProblemGenerator generator) =>
        new(world.Service(generator), world.Patterns, world.Clock, new Lifetime(), NullLogger<GenerationJobs>.Instance);

    private static async Task<GenerationJob> WaitAsync(GenerationJobs jobs, Guid id)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (DateTime.UtcNow < deadline)
        {
            if (jobs.Find(id) is { State: not GenerationJobState.Running } done)
            {
                return done;
            }

            await Task.Delay(50, Token);
        }

        throw new TimeoutException("The job didn't finish.");
    }

    /// <summary>
    /// Waits until the generator has been called <paramref name="calls"/> times, so every job is parked there. The test
    /// database shares one SQLite connection, which can't be used by a job and the test at the same moment.
    /// </summary>
    private static async Task ReachedAsync(ScriptedGenerator generator, int calls)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (generator.CallCount < calls)
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The job never reached the generator.");
            }

            await Task.Delay(20, Token);
        }
    }

    private sealed class CrashingGenerator : IProblemGenerator
    {
        public string? UnavailableReason => null;

        public Task<GeneratorReply> GenerateAsync(GenerationRequest request, IReadOnlyList<RepairRound> repairs, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Bug.");
    }

    private sealed class Lifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication()
        {
        }
    }
}
