using LeetCoach.Core.Problems;
using LeetCoach.Core.Workspace;
using Microsoft.EntityFrameworkCore;

namespace LeetCoach.Infrastructure.Persistence;

internal sealed class EfProblemStore(IDbContextFactory<LeetCoachDbContext> contexts) : IProblemStore
{
    public async Task<IReadOnlyList<ProblemSummary>> ListAcceptedAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var problems = await db.Problems
            .AsNoTracking()
            .Where(p => p.Status == ProblemStatus.Accepted)
            .Include(p => p.Patterns).ThenInclude(link => link.Pattern)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        return problems
            .OrderBy(p => p.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(p => new ProblemSummary(
                p.Id,
                p.Slug,
                p.Title,
                p.Difficulty,
                p.ExpectedMinutes,
                p.Patterns.OrderBy(link => link.Position).Select(link => link.Pattern?.Name ?? "").ToList(),
                p.Patterns.OrderBy(link => link.Position).Select(link => link.PatternId).ToList()))
            .ToList();
    }

    public async Task<Problem?> GetBySlugAsync(string slug, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        return await db.Problems
            .AsNoTracking()
            .Include(p => p.Patterns).ThenInclude(link => link.Pattern)
            .Include(p => p.TestCases)
            .Include(p => p.Hints)
            .AsSplitQuery()
            .FirstOrDefaultAsync(p => p.Slug == slug, cancellationToken);
    }
}
