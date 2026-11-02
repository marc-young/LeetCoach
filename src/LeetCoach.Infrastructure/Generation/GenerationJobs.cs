using LeetCoach.Core.Common;
using LeetCoach.Core.Generation;
using LeetCoach.Core.Planning;
using LeetCoach.Core.Problems;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LeetCoach.Infrastructure.Generation;

public enum GenerationJobState
{
    Running,
    Succeeded,
    Failed,
    Cancelled,
}

public sealed record GenerationLogEntry(DateTime At, string Message);

/// <summary>A snapshot of one generation, safe to read from any thread.</summary>
public sealed record GenerationJob(
    Guid Id,
    GenerationOrder Order,
    string PatternName,
    DateTime StartedAt,
    DateTime? FinishedAt,
    GenerationJobState State,
    IReadOnlyList<GenerationLogEntry> Log,
    string? ProblemSlug,
    string? ProblemTitle,
    string? Error,
    IReadOnlyList<string> Details)
{
    public string Stage => Log.Count == 0 ? "Starting" : Log[^1].Message;
}

/// <summary>
/// Runs generations in the background, so one keeps going while the user moves between pages, and keeps the
/// recent ones for the Drafts view. Each generation takes minutes (Claude, then several judge runs), so they are
/// limited in number and can be cancelled. Jobs live in memory: a restart forgets them, but never a stored draft.
/// </summary>
public sealed partial class GenerationJobs : IDisposable
{
    public const int MaxRunning = 3;
    private const int MaxKept = 20;

    private readonly GenerationService _service;
    private readonly IPatternStore _patterns;
    private readonly IClock _clock;
    private readonly ILogger<GenerationJobs> _logger;
    private readonly CancellationTokenSource _stopping;
    private readonly Lock _gate = new();
    private readonly List<Entry> _jobs = [];

    public GenerationJobs(GenerationService service, IPatternStore patterns, IClock clock, IHostApplicationLifetime lifetime, ILogger<GenerationJobs> logger)
    {
        ArgumentNullException.ThrowIfNull(lifetime);
        _service = service;
        _patterns = patterns;
        _clock = clock;
        _logger = logger;
        _stopping = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
    }

    /// <summary>Raised on a background thread whenever a job starts, reports progress or finishes.</summary>
    public event Action? Changed;

    public string? UnavailableReason => _service.UnavailableReason;

    /// <summary>Every kept job, newest first.</summary>
    public IReadOnlyList<GenerationJob> List()
    {
        lock (_gate)
        {
            return _jobs.Select(j => j.Snapshot).Reverse().ToList();
        }
    }

    public GenerationJob? Find(Guid id)
    {
        lock (_gate)
        {
            return _jobs.FirstOrDefault(j => j.Snapshot.Id == id)?.Snapshot;
        }
    }

    /// <summary>The running generation for a Pattern, if any, so a page can show it instead of offering another.</summary>
    public GenerationJob? RunningFor(int patternId)
    {
        lock (_gate)
        {
            return _jobs.LastOrDefault(j => j.Snapshot.State == GenerationJobState.Running && j.Snapshot.Order.PatternId == patternId)?.Snapshot;
        }
    }

    public async Task<OperationResult<GenerationJob>> StartAsync(GenerationOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (_service.UnavailableReason is { } unavailable)
        {
            return OperationResult<GenerationJob>.Failure(unavailable);
        }

        var all = await _patterns.ListAsync(cancellationToken);
        var resolved = Planner.PatternResolver(all)(order.PatternId);
        if (all.FirstOrDefault(p => p.Id == resolved && p.MergedIntoId is null) is not { } pattern)
        {
            return OperationResult<GenerationJob>.Failure("That pattern no longer exists.");
        }

        // Refused here rather than as a job that fails at once, so the user is told where they asked (spec §12.11).
        if (GenerationService.CanGenerateFor(pattern, await _patterns.ListProblemSetsAsync(cancellationToken)) is { } refused)
        {
            return OperationResult<GenerationJob>.Failure(refused);
        }

        order = order with { PatternId = pattern.Id };
        Entry entry;
        lock (_gate)
        {
            if (_stopping.IsCancellationRequested)
            {
                return OperationResult<GenerationJob>.Failure("LeetCoach is shutting down.");
            }

            if (_jobs.Any(j => j.Snapshot.State == GenerationJobState.Running && j.Snapshot.Order.PatternId == pattern.Id))
            {
                return OperationResult<GenerationJob>.Failure($"A problem for {pattern.Name} is already being generated. It's listed in Drafts.");
            }

            if (_jobs.Count(j => j.Snapshot.State == GenerationJobState.Running) >= MaxRunning)
            {
                return OperationResult<GenerationJob>.Failure($"{MaxRunning} problems are already being generated. Wait for one to finish.");
            }

            entry = new Entry(
                new GenerationJob(Guid.NewGuid(), order, pattern.Name, _clock.UtcNow, null, GenerationJobState.Running, [], null, null, null, []),
                CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token));
            _jobs.Add(entry);
            Trim();
        }

        LogStarted(pattern.Name, order.Difficulty);
        Notify();
        _ = Task.Run(() => RunAsync(entry), CancellationToken.None);
        return OperationResult<GenerationJob>.Success(entry.Snapshot);
    }

    public bool Cancel(Guid id)
    {
        Entry? entry;
        lock (_gate)
        {
            entry = _jobs.FirstOrDefault(j => j.Snapshot.Id == id && j.Snapshot.State == GenerationJobState.Running);
        }

        if (entry is null)
        {
            return false;
        }

        try
        {
            entry.Cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It finished in the meantime.
        }

        return true;
    }

    /// <summary>Removes a finished job from the list.</summary>
    public void Dismiss(Guid id)
    {
        lock (_gate)
        {
            _jobs.RemoveAll(j => j.Snapshot.Id == id && j.Snapshot.State != GenerationJobState.Running);
        }

        Notify();
    }

    public void Dispose()
    {
        _stopping.Cancel();
        _stopping.Dispose();
    }

    private async Task RunAsync(Entry entry)
    {
        var token = entry.Cancellation.Token;
        var progress = new SynchronousProgress(message => Update(entry, job => job with
        {
            Log = [.. job.Log, new GenerationLogEntry(_clock.UtcNow, message)],
        }));

        try
        {
            var result = await _service.GenerateAsync(entry.Snapshot.Order, progress, token);
            Update(entry, job => result.Problem is { } problem
                ? job with { State = GenerationJobState.Succeeded, FinishedAt = _clock.UtcNow, ProblemSlug = problem.Slug, ProblemTitle = problem.Title }
                : job with { State = GenerationJobState.Failed, FinishedAt = _clock.UtcNow, Error = result.Error, Details = result.Details });
            if (result.Problem is { } stored)
            {
                LogSucceeded(stored.Slug);
            }
            else
            {
                LogFailed(result.Error ?? "", string.Join(" | ", result.Details));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Update(entry, job => job with { State = GenerationJobState.Cancelled, FinishedAt = _clock.UtcNow, Error = "Cancelled." });
        }
        catch (Exception ex)
        {
            // A bug or an unexpected failure (e.g. the database) ends this generation only, never the app.
            LogCrashed(ex);
            Update(entry, job => job with
            {
                State = GenerationJobState.Failed,
                FinishedAt = _clock.UtcNow,
                Error = $"Generation failed unexpectedly ({ex.GetType().Name}). The details are in the app's log.",
            });
        }
        finally
        {
            entry.Cancellation.Dispose();
        }
    }

    private void Update(Entry entry, Func<GenerationJob, GenerationJob> change)
    {
        lock (_gate)
        {
            entry.Snapshot = change(entry.Snapshot);
        }

        Notify();
    }

    /// <summary>Forgets the oldest finished jobs beyond <see cref="MaxKept"/>.</summary>
    private void Trim()
    {
        while (_jobs.Count > MaxKept && _jobs.FindIndex(j => j.Snapshot.State != GenerationJobState.Running) is var index and >= 0)
        {
            _jobs.RemoveAt(index);
        }
    }

    private void Notify()
    {
        foreach (var handler in Changed?.GetInvocationList() ?? [])
        {
            try
            {
                ((Action)handler)();
            }
            catch (Exception ex)
            {
                // A page that went away mid-update must not stop the job or the other listeners.
                LogListenerFailed(ex);
            }
        }
    }

    private sealed class Entry(GenerationJob snapshot, CancellationTokenSource cancellation)
    {
        public GenerationJob Snapshot { get; set; } = snapshot;

        public CancellationTokenSource Cancellation { get; } = cancellation;
    }

    /// <summary>Reports on the caller's thread, unlike <see cref="Progress{T}"/>, so messages stay in order.</summary>
    private sealed class SynchronousProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Generating a {Difficulty} problem for {Pattern}")]
    private partial void LogStarted(string pattern, Difficulty difficulty);

    [LoggerMessage(Level = LogLevel.Information, Message = "Generated draft {Slug}")]
    private partial void LogSucceeded(string slug);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Generation failed: {Error} {Details}")]
    private partial void LogFailed(string error, string details);

    [LoggerMessage(Level = LogLevel.Error, Message = "Generation crashed")]
    private partial void LogCrashed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A generation listener failed")]
    private partial void LogListenerFailed(Exception exception);
}
