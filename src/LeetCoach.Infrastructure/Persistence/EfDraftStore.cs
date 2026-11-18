using LeetCoach.Core.Common;
using LeetCoach.Core.Generation;
using LeetCoach.Core.Problems;
using Microsoft.EntityFrameworkCore;

namespace LeetCoach.Infrastructure.Persistence;

internal sealed class EfDraftStore(IDbContextFactory<LeetCoachDbContext> contexts) : IDraftStore
{
    private const int MaxSlugAttempts = 20;

    public async Task<IReadOnlyList<ProblemListing>> ListAsync(CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var problems = await db.Problems
            .AsNoTracking()
            .Include(p => p.Patterns).ThenInclude(link => link.Pattern)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        return problems
            .OrderByDescending(p => p.CreatedAt)
            .ThenByDescending(p => p.Id)
            .Select(p => new ProblemListing(
                p.Id,
                p.Slug,
                p.Title,
                p.Difficulty,
                p.Status,
                p.Source,
                p.Patterns.OrderBy(link => link.Position).Select(link => link.Pattern?.Name ?? "").ToList(),
                p.Patterns.OrderBy(link => link.Position).Select(link => link.PatternId).ToList(),
                p.CreatedAt,
                p.ReviewedAt,
                p.RejectionReason))
            .ToList();
    }

    public async Task<Problem> AddDraftAsync(Problem draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var baseSlug = draft.Slug;
        for (var attempt = 0; ; attempt++)
        {
            var row = draft.Clone();
            row.Id = 0;
            row.Status = ProblemStatus.Draft;
            row.Source = ProblemSource.Generated;
            foreach (var link in row.Patterns)
            {
                // Link by id only: the Pattern rows already exist and mustn't be inserted again.
                link.Pattern = null;
                link.ProblemId = 0;
            }

            foreach (var testCase in row.TestCases)
            {
                testCase.Id = 0;
                testCase.ProblemId = 0;
            }

            foreach (var hint in row.Hints)
            {
                hint.Id = 0;
                hint.ProblemId = 0;
            }

            await using var db = await contexts.CreateDbContextAsync(cancellationToken);
            var taken = (await db.Problems.Where(p => p.Slug == row.Slug || p.Slug.StartsWith(baseSlug + "-")).Select(p => p.Slug).ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            row.Slug = Slugs.Unique(baseSlug, taken);
            db.Problems.Add(row);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return row;
            }
            catch (DbUpdateException) when (attempt < MaxSlugAttempts)
            {
                // Another draft took the slug between the check and the insert; look again.
            }
        }
    }

    public async Task<bool> ReplaceDraftAsync(Problem draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var row = await db.Problems
            .Include(p => p.TestCases)
            .Include(p => p.Hints)
            .AsSplitQuery()
            .FirstOrDefaultAsync(p => p.Id == draft.Id, cancellationToken);
        if (row is not { Status: ProblemStatus.Draft })
        {
            return false;
        }

        row.Title = draft.Title;
        row.Difficulty = draft.Difficulty;
        row.ExpectedMinutes = draft.ExpectedMinutes;
        row.StatementMarkdown = draft.StatementMarkdown;
        row.CheckerCode = draft.CheckerCode;
        row.ReferenceSolution = draft.ReferenceSolution;
        row.BruteForceSolution = draft.BruteForceSolution;
        row.PlainSolution = draft.PlainSolution;
        row.AnswerRules = draft.AnswerRules;
        row.ProvidedTypes = draft.ProvidedTypes;
        // The Schema is not copied: a draft's tables stay as generated (spec §13.7), so an edit can't change them.
        row.AlternativeSolution = draft.AlternativeSolution;
        row.PlausibleMistakes = [.. draft.PlausibleMistakes];
        row.TimeLimitMs = draft.TimeLimitMs;
        row.SimilarLeetCodeUrl = draft.SimilarLeetCodeUrl;

        // The (ProblemId, Order) indexes are unique, so the old rows go before the new ones arrive.
        db.RemoveRange(row.TestCases);
        db.RemoveRange(row.Hints);
        await db.SaveChangesAsync(cancellationToken);

        row.TestCases = draft.TestCases.Select(t => new TestCase
        {
            ProblemId = row.Id,
            Order = t.Order,
            InputJson = t.InputJson,
            ExpectedJson = t.ExpectedJson,
            IsHidden = t.IsHidden,
            IsLarge = t.IsLarge,
            GeneratorCode = t.GeneratorCode,
        }).ToList();
        row.Hints = draft.Hints.Select(h => new Hint { ProblemId = row.Id, Order = h.Order, Text = h.Text }).ToList();
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> ReviewAsync(int problemId, ProblemStatus status, string? rejectionReason, DateTime reviewedAt, CancellationToken cancellationToken)
    {
        if (status is not (ProblemStatus.Accepted or ProblemStatus.Rejected))
        {
            throw new ArgumentOutOfRangeException(nameof(status), status, "A Draft can only be accepted or rejected.");
        }

        await using var db = await contexts.CreateDbContextAsync(cancellationToken);

        // Conditional on still being a Draft, so two tabs can't both review it.
        var changed = await db.Problems
            .Where(p => p.Id == problemId && p.Status == ProblemStatus.Draft)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(p => p.Status, status)
                    .SetProperty(p => p.RejectionReason, status == ProblemStatus.Rejected ? rejectionReason : null)
                    .SetProperty(p => p.ReviewedAt, reviewedAt),
                cancellationToken);
        return changed == 1;
    }
}
