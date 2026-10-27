using LeetCoach.Core.Common;
using LeetCoach.Core.Problems;
using LeetCoach.Core.Workspace;

namespace LeetCoach.Core.Planning;

/// <summary>A Pattern with its replayed history and linked Problems, for its own page.</summary>
public sealed record PatternDetail(
    PatternStatus Status,
    IReadOnlyList<ProblemSummary> Problems,
    IReadOnlyDictionary<int, string> ProblemTitles,
    IReadOnlySet<int> AttemptedProblemIds,
    PlannerSnapshot Snapshot);

/// <summary>An active Pattern and the difficulties it has Accepted Problems at.</summary>
public sealed record PatternDifficulties(Pattern Pattern, Difficulties Available);

/// <summary>What the Catalogue holds at each difficulty, so Settings can show what a choice of Practice Difficulties leaves out.</summary>
public sealed record DifficultyCoverage(IReadOnlyDictionary<Difficulty, int> ProblemCounts, IReadOnlyList<PatternDifficulties> Patterns)
{
    public int ProblemCount(Difficulty difficulty) => ProblemCounts.GetValueOrDefault(difficulty);

    /// <summary>Patterns that have Problems, but none at the chosen difficulties, so the plan can't offer them an unseen one.</summary>
    public IReadOnlyList<Pattern> PatternsLeftOut(Difficulties chosen) =>
        Patterns.Where(p => p.Available != Difficulties.None && (p.Available & chosen) == Difficulties.None).Select(p => p.Pattern).ToList();
}

/// <summary>
/// The planner's operations: the Daily Plan and Pattern states (spec §5), Pattern editing and merging, and Settings.
/// Like <see cref="WorkspaceService"/>, user-triggered changes return an <see cref="OperationResult{T}"/> instead of throwing.
/// </summary>
public sealed class PlannerService(
    IPatternStore patterns,
    IProblemStore problems,
    IAttemptStore attempts,
    ISettingsStore settings,
    WorkspaceService workspace,
    IClock clock)
{
    public const int MaxNameLength = 60;

    public const int MaxDescriptionLength = 2000;

    /// <summary>Derives every schedule from the Attempts and builds today's plan, after closing abandoned Attempts.</summary>
    public async Task<PlannerSnapshot> GetSnapshotAsync(CancellationToken cancellationToken)
    {
        // Abandoned Attempts end as Failed lazily, when the app looks (spec §6.6), so the plan sees them.
        await workspace.CloseAbandonedAttemptsAsync(cancellationToken);

        var input = new PlannerInput(
            await patterns.ListAsync(cancellationToken),
            await problems.ListAcceptedAsync(cancellationToken),
            await attempts.ListAsync(cancellationToken),
            await settings.GetAsync(cancellationToken),
            clock.UtcNow,
            clock.TimeZone);
        return Planner.Build(input);
    }

    /// <summary>A Pattern by slug. A merged Pattern's slug leads to the Pattern it was merged into.</summary>
    public async Task<PatternDetail?> GetPatternAsync(string slug, CancellationToken cancellationToken)
    {
        var all = await patterns.ListAsync(cancellationToken);
        if (all.FirstOrDefault(p => string.Equals(p.Slug, slug, StringComparison.OrdinalIgnoreCase)) is not { } pattern)
        {
            return null;
        }

        var snapshot = await GetSnapshotAsync(cancellationToken);
        var resolved = Planner.PatternResolver(all)(pattern.Id);
        if (snapshot.Find(resolved) is not { } status)
        {
            return null;
        }

        var accepted = await problems.ListAcceptedAsync(cancellationToken);
        var resolve = Planner.PatternResolver(all);
        return new PatternDetail(
            status,
            accepted.Where(p => p.PatternIds.Any(id => resolve(id) == resolved)).ToList(),
            accepted.DistinctBy(p => p.Id).ToDictionary(p => p.Id, p => p.Title),
            (await attempts.ListAsync(cancellationToken)).Select(a => a.ProblemId).ToHashSet(),
            snapshot);
    }

    public Task<Settings> GetSettingsAsync(CancellationToken cancellationToken) => settings.GetAsync(cancellationToken);

    /// <summary>How many Accepted Problems there are at each difficulty, and which difficulties each active Pattern has.</summary>
    public async Task<DifficultyCoverage> GetDifficultyCoverageAsync(CancellationToken cancellationToken)
    {
        var all = await patterns.ListAsync(cancellationToken);
        var resolve = Planner.PatternResolver(all);
        var accepted = (await problems.ListAcceptedAsync(cancellationToken)).DistinctBy(p => p.Id).ToList();

        var available = new Dictionary<int, Difficulties>();
        foreach (var problem in accepted)
        {
            foreach (var id in problem.PatternIds.Select(resolve).Distinct())
            {
                available[id] = available.GetValueOrDefault(id) | problem.Difficulty.ToSet();
            }
        }

        return new DifficultyCoverage(
            accepted.GroupBy(p => p.Difficulty).ToDictionary(g => g.Key, g => g.Count()),
            all.Where(p => p.MergedIntoId is null)
                .OrderBy(p => p.TeachingOrder)
                .ThenBy(p => p.Id)
                .Select(p => new PatternDifficulties(p, available.GetValueOrDefault(p.Id)))
                .ToList());
    }

    public async Task<OperationResult<Settings>> SaveSettingsAsync(Settings changed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changed);
        var copy = changed.Copy();
        copy.Id = 1;
        copy.AnthropicModel = copy.AnthropicModel?.Trim() ?? "";
        var errors = copy.Validate();
        if (errors.Count > 0)
        {
            return OperationResult<Settings>.Failure(string.Join(" ", errors));
        }

        await settings.SaveAsync(copy, cancellationToken);
        return OperationResult<Settings>.Success(copy);
    }

    public async Task<OperationResult<Pattern>> AddPatternAsync(string? name, string? description, CancellationToken cancellationToken)
    {
        var all = await patterns.ListAsync(cancellationToken);
        if (CheckDetails(all, null, name, description) is { } error)
        {
            return OperationResult<Pattern>.Failure(error);
        }

        var pattern = new Pattern
        {
            Slug = UniqueSlug(name!, all),
            Name = name!.Trim(),
            Description = description?.Trim() ?? "",
            TeachingOrder = all.Where(p => p.MergedIntoId is null).Select(p => p.TeachingOrder).DefaultIfEmpty(0).Max() + 1,
        };
        var added = await patterns.AddAsync(pattern, cancellationToken);
        return added is null
            ? OperationResult<Pattern>.Failure("A pattern with that name was just added elsewhere. Try another name.")
            : OperationResult<Pattern>.Success(added);
    }

    public async Task<OperationResult<Pattern>> UpdatePatternAsync(int id, string? name, string? description, CancellationToken cancellationToken)
    {
        var all = await patterns.ListAsync(cancellationToken);
        if (all.FirstOrDefault(p => p.Id == id && p.MergedIntoId is null) is not { } pattern)
        {
            return OperationResult<Pattern>.Failure("That pattern no longer exists.");
        }

        if (CheckDetails(all, id, name, description) is { } error)
        {
            return OperationResult<Pattern>.Failure(error);
        }

        if (!await patterns.UpdateAsync(id, name!.Trim(), description?.Trim() ?? "", cancellationToken))
        {
            return OperationResult<Pattern>.Failure("That pattern no longer exists.");
        }

        pattern.Name = name.Trim();
        pattern.Description = description?.Trim() ?? "";
        return OperationResult<Pattern>.Success(pattern);
    }

    /// <summary>Moves a Pattern earlier (negative offset) or later in the teaching order.</summary>
    public async Task<OperationResult<bool>> MovePatternAsync(int id, int offset, CancellationToken cancellationToken)
    {
        var order = (await patterns.ListAsync(cancellationToken))
            .Where(p => p.MergedIntoId is null)
            .OrderBy(p => p.TeachingOrder)
            .ThenBy(p => p.Id)
            .Select(p => p.Id)
            .ToList();
        var index = order.IndexOf(id);
        if (index < 0)
        {
            return OperationResult<bool>.Failure("That pattern no longer exists.");
        }

        var destination = Math.Clamp(index + offset, 0, order.Count - 1);
        if (destination == index)
        {
            return OperationResult<bool>.Success(false);
        }

        order.RemoveAt(index);
        order.Insert(destination, id);
        await patterns.SetTeachingOrderAsync(order, cancellationToken);
        return OperationResult<bool>.Success(true);
    }

    /// <summary>Merges one Pattern into another; not undoable (spec §5.1). Schedules follow by replay.</summary>
    public async Task<OperationResult<Pattern>> MergePatternsAsync(int sourceId, int targetId, CancellationToken cancellationToken)
    {
        if (sourceId == targetId)
        {
            return OperationResult<Pattern>.Failure("A pattern can't be merged into itself.");
        }

        var all = await patterns.ListAsync(cancellationToken);
        var source = all.FirstOrDefault(p => p.Id == sourceId && p.MergedIntoId is null);
        var target = all.FirstOrDefault(p => p.Id == targetId && p.MergedIntoId is null);
        if (source is null || target is null)
        {
            return OperationResult<Pattern>.Failure("One of those patterns no longer exists, or was already merged.");
        }

        if (await patterns.MergeAsync(sourceId, targetId, cancellationToken) is { } error)
        {
            return OperationResult<Pattern>.Failure(error);
        }

        // Close the gap the merged Pattern left in the teaching order.
        var remaining = (await patterns.ListAsync(cancellationToken))
            .Where(p => p.MergedIntoId is null)
            .OrderBy(p => p.TeachingOrder)
            .ThenBy(p => p.Id)
            .Select(p => p.Id)
            .ToList();
        await patterns.SetTeachingOrderAsync(remaining, cancellationToken);
        return OperationResult<Pattern>.Success(target);
    }

    /// <summary>A URL-friendly slug from a name, unique among every Pattern (merged ones keep theirs).</summary>
    public static string UniqueSlug(string name, IReadOnlyList<Pattern> existing) =>
        Slugs.Unique(Slugs.From(name, "pattern"), existing.Select(p => p.Slug).ToHashSet(StringComparer.OrdinalIgnoreCase));

    private static string? CheckDetails(IReadOnlyList<Pattern> all, int? id, string? name, string? description)
    {
        var trimmed = name?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            return "The pattern needs a name.";
        }

        if (trimmed.Length > MaxNameLength)
        {
            return $"The name can be at most {MaxNameLength} characters.";
        }

        if ((description?.Trim().Length ?? 0) > MaxDescriptionLength)
        {
            return $"The description can be at most {MaxDescriptionLength} characters.";
        }

        return all.Any(p => p.MergedIntoId is null && p.Id != id && string.Equals(p.Name.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
            ? $"There's already a pattern called “{trimmed}”."
            : null;
    }
}
