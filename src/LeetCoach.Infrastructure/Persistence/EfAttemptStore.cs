using LeetCoach.Core.Attempts;
using LeetCoach.Core.Workspace;
using Microsoft.EntityFrameworkCore;

namespace LeetCoach.Infrastructure.Persistence;

internal sealed class EfAttemptStore(IDbContextFactory<LeetCoachDbContext> contexts) : IAttemptStore
{
    public async Task<Attempt?> GetAsync(int id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        return await db.Attempts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, cancellationToken);
    }

    public async Task<Attempt?> GetLatestForProblemAsync(int problemId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        return await db.Attempts
            .AsNoTracking()
            .Where(a => a.ProblemId == problemId)
            .OrderByDescending(a => a.StartedAt)
            .ThenByDescending(a => a.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Attempt>> ListOpenAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        return await db.Attempts.AsNoTracking().Where(a => a.EndedAt == null).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Attempt>> ListAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        return await db.Attempts
            .AsNoTracking()
            .OrderByDescending(a => a.StartedAt)
            .ThenByDescending(a => a.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<Attempt> AddOrGetOpenAsync(Attempt attempt, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var open = await db.Attempts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.ProblemId == attempt.ProblemId && a.EndedAt == null, cancellationToken);
        if (open is not null)
        {
            return open;
        }

        db.Attempts.Add(attempt);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return attempt;
        }
        catch (DbUpdateException)
        {
            // Another tab started one between the check and the insert; the unique index stopped the duplicate.
            await using var fresh = await contexts.CreateDbContextAsync(cancellationToken);
            return await fresh.Attempts.AsNoTracking()
                .FirstOrDefaultAsync(a => a.ProblemId == attempt.ProblemId && a.EndedAt == null, cancellationToken)
                ?? throw new InvalidOperationException("Couldn't start or find an open attempt.");
        }
    }

    public async Task<bool> TryUpdateAsync(Attempt attempt, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var original = attempt.Version;
        attempt.Version = original + 1;
        var entry = db.Attempts.Attach(attempt);
        entry.State = EntityState.Modified;
        entry.Property(a => a.Version).OriginalValue = original;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            attempt.Version = original;
            return false;
        }
    }
}
