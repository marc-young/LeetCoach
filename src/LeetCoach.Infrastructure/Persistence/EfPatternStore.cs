using LeetCoach.Core.Planning;
using LeetCoach.Core.Problems;
using Microsoft.EntityFrameworkCore;

namespace LeetCoach.Infrastructure.Persistence;

internal sealed class EfPatternStore(IDbContextFactory<LeetCoachDbContext> contexts) : IPatternStore
{
    public async Task<IReadOnlyList<Pattern>> ListAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        return await db.Patterns.AsNoTracking().OrderBy(p => p.TeachingOrder).ThenBy(p => p.Id).ToListAsync(cancellationToken);
    }

    public async Task<Pattern?> AddAsync(Pattern pattern, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        db.Patterns.Add(pattern);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return pattern;
        }
        catch (DbUpdateException)
        {
            // The unique slug index caught a Pattern added elsewhere at the same moment.
            return null;
        }
    }

    public async Task<bool> UpdateAsync(int id, string name, string description, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var changed = await db.Patterns
            .Where(p => p.Id == id && p.MergedIntoId == null)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.Name, name).SetProperty(p => p.Description, description), cancellationToken);
        return changed == 1;
    }

    public async Task SetTeachingOrderAsync(IReadOnlyList<int> orderedIds, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var patterns = await db.Patterns.Where(p => orderedIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, cancellationToken);
        var order = 1;
        foreach (var id in orderedIds.Distinct())
        {
            if (patterns.TryGetValue(id, out var pattern))
            {
                pattern.TeachingOrder = order++;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<string?> MergeAsync(int sourceId, int targetId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var source = await db.Patterns.FirstOrDefaultAsync(p => p.Id == sourceId, cancellationToken);
        var target = await db.Patterns.FirstOrDefaultAsync(p => p.Id == targetId, cancellationToken);
        if (source is not { MergedIntoId: null } || target is not { MergedIntoId: null } || sourceId == targetId || source.ProblemSetId != target.ProblemSetId)
        {
            return "One of those patterns no longer exists, or was already merged.";
        }

        // Bumping the version makes a workspace tab holding a stale copy reload instead of writing the old target back.
        await db.Attempts
            .Where(a => a.TargetPatternId == sourceId)
            .ExecuteUpdateAsync(
                set => set.SetProperty(a => a.TargetPatternId, targetId).SetProperty(a => a.Version, a => a.Version + 1),
                cancellationToken);

        // A link's Pattern is part of its key, so re-pointing means replacing it. A Problem already linked
        // to the target just loses the source link; positions are then renumbered to stay 0, 1, 2, ….
        var affected = await db.Problems
            .Where(p => p.Patterns.Any(link => link.PatternId == sourceId))
            .Include(p => p.Patterns)
            .ToListAsync(cancellationToken);
        foreach (var problem in affected)
        {
            var ordered = problem.Patterns.OrderBy(l => l.Position).ToList();
            var replaced = ordered.Select(l => l.PatternId == sourceId ? targetId : l.PatternId).Distinct().ToList();
            problem.Patterns.Clear();
            await db.SaveChangesAsync(cancellationToken);
            problem.Patterns.AddRange(replaced.Select((patternId, position) => new ProblemPattern { ProblemId = problem.Id, PatternId = patternId, Position = position }));
        }

        // Patterns merged into the source earlier now point straight at the target.
        await db.Patterns
            .Where(p => p.MergedIntoId == sourceId)
            .ExecuteUpdateAsync(set => set.SetProperty(p => p.MergedIntoId, targetId), cancellationToken);

        source.MergedIntoId = targetId;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    public async Task<IReadOnlyList<ProblemSet>> ListProblemSetsAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var stored = await db.ProblemSets.AsNoTracking().OrderBy(s => s.Order).ThenBy(s => s.Id).ToListAsync(cancellationToken);

        // The migration always creates Algorithms; if it was deleted by hand, the planner still needs somewhere to put Patterns.
        return stored.Count > 0 ? stored : [ProblemSet.CreateAlgorithms()];
    }

    public async Task<bool> UpdateProblemSetSettingsAsync(ProblemSet settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var changed = await db.ProblemSets
            .Where(s => s.Id == settings.Id)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(s => s.IsActive, settings.IsActive)
                    .SetProperty(s => s.ProblemsPerDay, settings.ProblemsPerDay)
                    .SetProperty(s => s.NewPatternsPerDay, settings.NewPatternsPerDay)
                    .SetProperty(s => s.PracticeDifficulties, settings.PracticeDifficulties),
                cancellationToken);
        return changed == 1;
    }
}

internal sealed class EfSettingsStore(IDbContextFactory<LeetCoachDbContext> contexts) : ISettingsStore
{
    public async Task<Settings> GetAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        return await db.Settings.AsNoTracking().OrderBy(s => s.Id).FirstOrDefaultAsync(cancellationToken) ?? new Settings();
    }

    public async Task SaveAsync(Settings settings, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var existing = await db.Settings.FirstOrDefaultAsync(s => s.Id == settings.Id, cancellationToken);
        if (existing is null)
        {
            db.Settings.Add(settings.Copy());
        }
        else
        {
            db.Entry(existing).CurrentValues.SetValues(settings);
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
