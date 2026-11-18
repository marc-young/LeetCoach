using LeetCoach.Core.Common;
using LeetCoach.Core.Judging;
using LeetCoach.Core.Planning;
using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Generation;

/// <summary>What the user asked to generate (spec §8.1).</summary>
public sealed record GenerationOrder(int PatternId, Difficulty Difficulty, string? Description);

/// <summary>
/// The generation pipeline (spec §8.2): draft, validate, verify, repair up to <see cref="MaxRepairs"/> times, then store
/// the result as a Draft Problem for review. Every step reports progress, so a long run shows what it's doing.
/// </summary>
public sealed class GenerationService(
    IProblemGenerator generator,
    IPatternStore patterns,
    IDraftStore drafts,
    ProblemVerifier verifier,
    IClock clock,
    ISqlEngine? sqlEngine = null)
{
    public const int MaxRepairs = 2;
    public const int MaxDescriptionLength = 1_000;
    public const int RecentRejectionCount = 5;

    /// <summary>Why generation is switched off (e.g. no API key), or null when it can run.</summary>
    public string? UnavailableReason => generator.UnavailableReason;

    public async Task<PipelineResult> GenerateAsync(GenerationOrder order, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (generator.UnavailableReason is { } unavailable)
        {
            return PipelineResult.Failure(unavailable);
        }

        if (order.Description?.Trim().Length > MaxDescriptionLength)
        {
            return PipelineResult.Failure($"The description can be at most {MaxDescriptionLength} characters.");
        }

        if (!Enum.IsDefined(order.Difficulty))
        {
            return PipelineResult.Failure("Choose Easy, Medium or Hard.");
        }

        var allPatterns = await patterns.ListAsync(cancellationToken);
        var resolve = Planner.PatternResolver(allPatterns);
        var pattern = allPatterns.FirstOrDefault(p => p.Id == resolve(order.PatternId) && p.MergedIntoId is null);
        if (pattern is null)
        {
            return PipelineResult.Failure("That pattern no longer exists.");
        }

        var problemSet = Planner.ProblemSetOf(pattern, await patterns.ListProblemSetsAsync(cancellationToken));
        if (UnavailableFor(problemSet, sqlEngine) is { } refused)
        {
            return PipelineResult.Failure(refused);
        }

        // A Problem's Patterns are all in one Problem Set (spec §12.1), so the draft may only link this one's.
        allPatterns = allPatterns.Where(p => p.ProblemSetId == pattern.ProblemSetId || p.MergedIntoId is not null).ToList();

        var listings = await drafts.ListAsync(cancellationToken);
        var request = new GenerationRequest(
            pattern,
            order.Difficulty,
            string.IsNullOrWhiteSpace(order.Description) ? null : order.Description.Trim(),
            RecentRejectionReasons(listings, pattern.Id, resolve),
            allPatterns.Where(p => p.MergedIntoId is null && p.Id != pattern.Id).OrderBy(p => p.TeachingOrder).ToList(),
            listings
                .Where(l => l.Status != ProblemStatus.Rejected && l.PatternIds.Any(id => resolve(id) == pattern.Id))
                .Select(l => l.Title)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            problemSet);
        var takenSlugs = listings.Select(l => l.Slug).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var repairs = new List<RepairRound>();
        IReadOnlyList<string> lastErrors = [];

        // Plausible Mistakes no hidden case caught: every later draft must keep them (spec §13.7).
        var pinned = new List<PlausibleMistake>();
        for (var round = 0; round <= MaxRepairs; round++)
        {
            progress?.Report(round == 0
                ? $"Asking Claude for {(order.Difficulty == Difficulty.Easy ? "an" : "a")} {order.Difficulty} {pattern.Name} problem"
                : $"Asking Claude to fix {lastErrors.Count} problem(s) (repair {round} of {MaxRepairs})");

            var reply = await generator.GenerateAsync(request, repairs, cancellationToken);
            if (reply.Draft is not { } draft)
            {
                if (!reply.CanRepair)
                {
                    return PipelineResult.Failure(reply.Error ?? "The generator failed.");
                }

                lastErrors = [reply.Error ?? "The reply wasn't a valid draft."];
                repairs.Add(new RepairRound(reply.ReplyJson, lastErrors));
                progress?.Report($"The reply couldn't be read: {lastErrors[0]}");
                continue;
            }

            progress?.Report($"Checking “{draft.Title}”");
            var conversion = DraftValidator.ToProblem(draft, request, allPatterns, takenSlugs, clock.UtcNow);
            if (conversion.Problem is not { } problem)
            {
                lastErrors = conversion.Errors;
                repairs.Add(new RepairRound(reply.ReplyJson, lastErrors));
                progress?.Report($"The draft has {lastErrors.Count} problem(s)");
                continue;
            }

            if (DraftValidator.DroppedMistakes(problem, pinned) is { Count: > 0 } dropped)
            {
                lastErrors = dropped;
                repairs.Add(new RepairRound(reply.ReplyJson, lastErrors));
                progress?.Report($"The draft dropped or changed {dropped.Count} uncaught Plausible Mistake(s)");
                continue;
            }

            var verification = await verifier.VerifyAsync(problem, problemSet.Verification, progress, cancellationToken);
            if (verification.Problem is not { } verified)
            {
                pinned.AddRange(verification.UncaughtMistakes.Where(m => !pinned.Any(p => DraftValidator.SameQuery(p.Query, m.Query))));
                lastErrors = verification.Errors;
                repairs.Add(new RepairRound(reply.ReplyJson, lastErrors));
                progress?.Report($"Verification failed: {lastErrors[0]}");
                continue;
            }

            progress?.Report(problemSet.Verification switch
            {
                VerificationProfile.Fluency => "Verified: the Reference Solution keeps its Answer Rules and the Plain Solution agrees. Saving the draft",
                VerificationProfile.Relational => "Verified: the Alternative Solution agrees and the hidden cases catch every Plausible Mistake. Saving the draft",
                _ => $"Verified: the Time Limit is {verified.TimeLimitMs} ms. Saving the draft",
            });
            var stored = await drafts.AddDraftAsync(verified, cancellationToken);
            return PipelineResult.Success(stored);
        }

        return PipelineResult.Failure(
            $"Gave up after {MaxRepairs} repairs. The last draft still had these problems:",
            lastErrors);
    }

    /// <summary>Why Problems can't be generated for this Pattern, or null when they can.</summary>
    public static string? CanGenerateFor(Pattern pattern, IReadOnlyList<ProblemSet> problemSets, ISqlEngine? sqlEngine = null)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        return UnavailableFor(Planner.ProblemSetOf(pattern, problemSets), sqlEngine);
    }

    /// <summary>
    /// Why this Problem Set's Problems can't be generated, or null when they can. A profile from a newer database is refused,
    /// and so is SQL without a SQL Server to verify the draft on (spec §13.1).
    /// </summary>
    public static string? UnavailableFor(ProblemSet problemSet, ISqlEngine? sqlEngine = null) =>
        problemSet switch
        {
            null => null,
            _ when !Enum.IsDefined(problemSet.Verification) => $"This version of LeetCoach can't generate {problemSet.Name} problems.",
            { Verification: VerificationProfile.Relational } when sqlEngine?.UnavailableReason is { } unavailable
                => $"{problemSet.Name} problems can't be generated: their drafts are verified on SQL Server, and {Lowercase(unavailable)}",
            _ => null,
        };

    private static string Lowercase(string reason) =>
        reason.Length > 1 && char.IsUpper(reason[0]) && !char.IsUpper(reason[1]) ? char.ToLowerInvariant(reason[0]) + reason[1..] : reason;

    /// <summary>
    /// Why recent drafts for this Pattern were rejected, newest first (spec §8.3), so the next draft avoids the same mistakes.
    /// </summary>
    public static IReadOnlyList<string> RecentRejectionReasons(IReadOnlyList<ProblemListing> listings, int patternId, Func<int, int> resolve) =>
        listings
            .Where(l => l.Status == ProblemStatus.Rejected && !string.IsNullOrWhiteSpace(l.RejectionReason) && l.PatternIds.Any(id => resolve(id) == patternId))
            .OrderByDescending(l => l.ReviewedAt ?? l.CreatedAt)
            .ThenByDescending(l => l.Id)
            .Select(l => l.RejectionReason!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(RecentRejectionCount)
            .ToList();
}
