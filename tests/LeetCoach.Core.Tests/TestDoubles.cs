using LeetCoach.Core.Attempts;
using LeetCoach.Core.Common;
using LeetCoach.Core.Planning;
using LeetCoach.Core.Problems;
using LeetCoach.Core.Workspace;

namespace LeetCoach.Core.Tests;

/// <summary>A clock the test moves by hand. Its time zone is UTC unless a test sets another.</summary>
internal sealed class FakeClock : IClock
{
    public DateTime UtcNow { get; set; }

    public TimeZoneInfo TimeZone { get; set; } = TimeZoneInfo.Utc;
}

/// <summary>Behaves like the database store: copies on read and write, and checks the concurrency token.</summary>
internal sealed class InMemoryAttemptStore : IAttemptStore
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
        Pauses = [.. a.Pauses],
        Version = a.Version,
    };
}

internal sealed class InMemoryProblemStore : IProblemStore
{
    public List<ProblemSummary> Problems { get; } = [];

    public Task<IReadOnlyList<ProblemSummary>> ListAcceptedAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProblemSummary>>([.. Problems]);

    public Task<Problem?> GetBySlugAsync(string slug, CancellationToken cancellationToken) => Task.FromResult<Problem?>(null);
}

internal sealed class InMemorySettingsStore : ISettingsStore
{
    public Settings Current { get; set; } = new();

    public Task<Settings> GetAsync(CancellationToken cancellationToken) => Task.FromResult(Current.Copy());

    public Task SaveAsync(Settings settings, CancellationToken cancellationToken)
    {
        Current = settings.Copy();
        return Task.CompletedTask;
    }
}

/// <summary>Like the database store; a merge re-points Attempts and Problem links through the other fakes.</summary>
internal sealed class InMemoryPatternStore(InMemoryAttemptStore attempts, InMemoryProblemStore problems) : IPatternStore
{
    public List<Pattern> Patterns { get; } = [];

    /// <summary>Algorithms, as the migration creates it; tests add others.</summary>
    public List<ProblemSet> ProblemSets { get; } = [ProblemSet.CreateAlgorithms()];

    public Task<IReadOnlyList<ProblemSet>> ListProblemSetsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProblemSet>>(ProblemSets.Select(s => s.Copy()).OrderBy(s => s.Order).ThenBy(s => s.Id).ToList());

    public Task<bool> UpdateProblemSetSettingsAsync(ProblemSet settings, CancellationToken cancellationToken)
    {
        var stored = ProblemSets.FirstOrDefault(s => s.Id == settings.Id);
        if (stored is null)
        {
            return Task.FromResult(false);
        }

        stored.IsActive = settings.IsActive;
        stored.ProblemsPerDay = settings.ProblemsPerDay;
        stored.NewPatternsPerDay = settings.NewPatternsPerDay;
        stored.PracticeDifficulties = settings.PracticeDifficulties;
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<Pattern>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Pattern>>(Patterns.Select(Copy).OrderBy(p => p.TeachingOrder).ThenBy(p => p.Id).ToList());

    public Task<Pattern?> AddAsync(Pattern pattern, CancellationToken cancellationToken)
    {
        if (Patterns.Any(p => p.Slug == pattern.Slug))
        {
            return Task.FromResult<Pattern?>(null);
        }

        pattern.Id = Patterns.Select(p => p.Id).DefaultIfEmpty(0).Max() + 1;
        Patterns.Add(Copy(pattern));
        return Task.FromResult<Pattern?>(pattern);
    }

    public Task<bool> UpdateAsync(int id, string name, string description, CancellationToken cancellationToken)
    {
        var pattern = Patterns.FirstOrDefault(p => p.Id == id && p.MergedIntoId is null);
        if (pattern is null)
        {
            return Task.FromResult(false);
        }

        pattern.Name = name;
        pattern.Description = description;
        return Task.FromResult(true);
    }

    public Task SetTeachingOrderAsync(IReadOnlyList<int> orderedIds, CancellationToken cancellationToken)
    {
        for (var i = 0; i < orderedIds.Count; i++)
        {
            Patterns.Single(p => p.Id == orderedIds[i]).TeachingOrder = i + 1;
        }

        return Task.CompletedTask;
    }

    public async Task<string?> MergeAsync(int sourceId, int targetId, CancellationToken cancellationToken)
    {
        var source = Patterns.FirstOrDefault(p => p.Id == sourceId && p.MergedIntoId is null);
        if (source is null || Patterns.All(p => p.Id != targetId || p.MergedIntoId is not null))
        {
            return "gone";
        }

        foreach (var attempt in (await attempts.ListAsync(cancellationToken)).Where(a => a.TargetPatternId == sourceId))
        {
            attempt.TargetPatternId = targetId;
            await attempts.TryUpdateAsync(attempt, cancellationToken);
        }

        for (var i = 0; i < problems.Problems.Count; i++)
        {
            var problem = problems.Problems[i];
            problems.Problems[i] = problem with { PatternIds = problem.PatternIds.Select(id => id == sourceId ? targetId : id).Distinct().ToList() };
        }

        source.MergedIntoId = targetId;
        return null;
    }

    private static Pattern Copy(Pattern p) => new()
    {
        Id = p.Id,
        Slug = p.Slug,
        Name = p.Name,
        Description = p.Description,
        ProblemSetId = p.ProblemSetId,
        TeachingOrder = p.TeachingOrder,
        MergedIntoId = p.MergedIntoId,
    };
}
