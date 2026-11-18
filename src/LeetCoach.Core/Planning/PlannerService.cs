using LeetCoach.Core.Common;
using LeetCoach.Core.Judging;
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
/// <param name="sqlEngine">Whether SQL Problems can be run; without it (as in tests) nothing is refused.</param>
public sealed class PlannerService(
    IPatternStore patterns,
    IProblemStore problems,
    IAttemptStore attempts,
    ISettingsStore settings,
    WorkspaceService workspace,
    IClock clock,
    ISqlEngine? sqlEngine = null)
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
            clock.TimeZone,
            await patterns.ListProblemSetsAsync(cancellationToken));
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

    public Task<IReadOnlyList<ProblemSet>> GetProblemSetsAsync(CancellationToken cancellationToken) => patterns.ListProblemSetsAsync(cancellationToken);

    /// <summary>
    /// How many of a Problem Set's Accepted Problems there are at each difficulty, and which difficulties each of its
    /// active Patterns has, so its settings can show what a choice of Practice Difficulties leaves out.
    /// </summary>
    public async Task<DifficultyCoverage> GetDifficultyCoverageAsync(int problemSetId, CancellationToken cancellationToken)
    {
        var all = await patterns.ListAsync(cancellationToken);
        var resolve = Planner.PatternResolver(all);
        var inSet = all.Where(p => p.MergedIntoId is null && p.ProblemSetId == problemSetId).Select(p => p.Id).ToHashSet();
        var accepted = (await problems.ListAcceptedAsync(cancellationToken))
            .DistinctBy(p => p.Id)
            .Where(p => p.PatternIds.Any(id => inSet.Contains(resolve(id))))
            .ToList();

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
            all.Where(p => inSet.Contains(p.Id))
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

    /// <summary>
    /// Saves a Problem Set's planning settings (spec §12.2): whether it is active, Problems per day, new Patterns per day
    /// and Practice Difficulties. Turning a Problem Set off or on never changes a schedule (ADR 0004).
    /// </summary>
    public async Task<OperationResult<ProblemSet>> SaveProblemSetSettingsAsync(ProblemSet changed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changed);
        var stored = (await patterns.ListProblemSetsAsync(cancellationToken)).FirstOrDefault(s => s.Id == changed.Id);
        if (stored is null)
        {
            return OperationResult<ProblemSet>.Failure("That problem set no longer exists.");
        }

        // SQL needs a server (spec §13.1). One already on stays on: its schedules carry on regardless, and the Runs say why they fail.
        if (changed.IsActive && !stored.IsActive && stored.Verification == VerificationProfile.Relational && sqlEngine?.UnavailableReason is { } unavailable)
        {
            return OperationResult<ProblemSet>.Failure($"{stored.Name} can't be turned on: {unavailable}");
        }

        var copy = stored.Copy();
        copy.IsActive = changed.IsActive;
        copy.ProblemsPerDay = changed.ProblemsPerDay;
        copy.NewPatternsPerDay = changed.NewPatternsPerDay;
        copy.PracticeDifficulties = changed.PracticeDifficulties;
        var errors = copy.ValidateSettings();
        if (errors.Count > 0)
        {
            return OperationResult<ProblemSet>.Failure($"{copy.Name}: {string.Join(" ", errors)}");
        }

        return await patterns.UpdateProblemSetSettingsAsync(copy, cancellationToken)
            ? OperationResult<ProblemSet>.Success(copy)
            : OperationResult<ProblemSet>.Failure("That problem set no longer exists.");
    }

    /// <summary>Adds a Pattern at the end of a Problem Set's teaching order.</summary>
    public async Task<OperationResult<Pattern>> AddPatternAsync(int problemSetId, string? name, string? description, CancellationToken cancellationToken)
    {
        var all = await patterns.ListAsync(cancellationToken);
        if (CheckDetails(all, null, name, description) is { } error)
        {
            return OperationResult<Pattern>.Failure(error);
        }

        if ((await patterns.ListProblemSetsAsync(cancellationToken)).All(s => s.Id != problemSetId))
        {
            return OperationResult<Pattern>.Failure("That problem set no longer exists.");
        }

        var pattern = new Pattern
        {
            Slug = UniqueSlug(name!, all),
            Name = name!.Trim(),
            Description = description?.Trim() ?? "",
            ProblemSetId = problemSetId,
            TeachingOrder = all.Where(p => p.MergedIntoId is null && p.ProblemSetId == problemSetId).Select(p => p.TeachingOrder).DefaultIfEmpty(0).Max() + 1,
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

    /// <summary>Moves a Pattern earlier (negative offset) or later in its Problem Set's teaching order.</summary>
    public async Task<OperationResult<bool>> MovePatternAsync(int id, int offset, CancellationToken cancellationToken)
    {
        var all = await patterns.ListAsync(cancellationToken);
        if (all.FirstOrDefault(p => p.Id == id && p.MergedIntoId is null) is not { } moving)
        {
            return OperationResult<bool>.Failure("That pattern no longer exists.");
        }

        var order = TeachingOrder(all, moving.ProblemSetId);
        var index = order.IndexOf(id);

        var destination = (int)Math.Clamp((long)index + offset, 0, order.Count - 1);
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

        // A Problem's Patterns are all in one Problem Set (spec §12.1), which a merge across them would break.
        if (source.ProblemSetId != target.ProblemSetId)
        {
            return OperationResult<Pattern>.Failure("Patterns can only be merged within the same problem set.");
        }

        if (await patterns.MergeAsync(sourceId, targetId, cancellationToken) is { } error)
        {
            return OperationResult<Pattern>.Failure(error);
        }

        // Close the gap the merged Pattern left in the teaching order.
        await patterns.SetTeachingOrderAsync(TeachingOrder(await patterns.ListAsync(cancellationToken), target.ProblemSetId), cancellationToken);
        return OperationResult<Pattern>.Success(target);
    }

    /// <summary>A Problem Set's live Patterns in teaching order.</summary>
    private static List<int> TeachingOrder(IReadOnlyList<Pattern> all, int problemSetId) =>
        all.Where(p => p.MergedIntoId is null && p.ProblemSetId == problemSetId)
            .OrderBy(p => p.TeachingOrder)
            .ThenBy(p => p.Id)
            .Select(p => p.Id)
            .ToList();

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
