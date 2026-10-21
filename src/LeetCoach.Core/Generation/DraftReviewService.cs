using LeetCoach.Core.Common;
using LeetCoach.Core.Problems;
using LeetCoach.Core.Workspace;

namespace LeetCoach.Core.Generation;

/// <summary>
/// The Drafts view's operations (spec §8.3): accept a Draft into the Catalogue, edit it first (an edit to its Test Cases
/// or solutions re-runs verification), or reject it with a reason that later generation requests learn from.
/// </summary>
public sealed class DraftReviewService(IProblemStore problems, IDraftStore drafts, ProblemVerifier verifier, IClock clock)
{
    public const int MinReasonLength = 3;
    public const int MaxReasonLength = 500;

    public Task<IReadOnlyList<ProblemListing>> ListAsync(CancellationToken cancellationToken) => drafts.ListAsync(cancellationToken);

    /// <summary>A Problem of any status, with everything needed to review it.</summary>
    public Task<Problem?> GetAsync(string slug, CancellationToken cancellationToken) => problems.GetBySlugAsync(slug, cancellationToken);

    public async Task<OperationResult<bool>> AcceptAsync(int problemId, CancellationToken cancellationToken) =>
        await drafts.ReviewAsync(problemId, ProblemStatus.Accepted, null, clock.UtcNow, cancellationToken)
            ? OperationResult<bool>.Success(true)
            : OperationResult<bool>.Failure("This draft was already reviewed, or no longer exists.");

    public async Task<OperationResult<bool>> RejectAsync(int problemId, string? reason, CancellationToken cancellationToken)
    {
        var trimmed = reason?.Trim() ?? "";
        if (trimmed.Length < MinReasonLength)
        {
            return OperationResult<bool>.Failure("Say why it's rejected: the reason guides the next drafts for this pattern.");
        }

        if (trimmed.Length > MaxReasonLength)
        {
            return OperationResult<bool>.Failure($"The reason can be at most {MaxReasonLength} characters.");
        }

        return await drafts.ReviewAsync(problemId, ProblemStatus.Rejected, trimmed, clock.UtcNow, cancellationToken)
            ? OperationResult<bool>.Success(true)
            : OperationResult<bool>.Failure("This draft was already reviewed, or no longer exists.");
    }

    /// <summary>
    /// Saves a reviewer's edits to a Draft, and accepts it if asked. Edits to Test Cases, the Reference Solution, the
    /// brute force or the checker are verified again first, which also recomputes the large cases' outputs and the
    /// Time Limit; a draft that no longer verifies isn't saved.
    /// </summary>
    public async Task<PipelineResult> SaveAsync(Problem edited, bool accept, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(edited);
        var current = await problems.GetBySlugAsync(edited.Slug, cancellationToken);
        if (current is null || current.Id != edited.Id)
        {
            return PipelineResult.Failure("This draft no longer exists.");
        }

        if (current.Status != ProblemStatus.Draft)
        {
            return PipelineResult.Failure("This problem was already reviewed, so it can't be edited here.");
        }

        var merged = Merge(current, edited);
        var errors = CheckEdits(merged);
        if (errors.Count > 0)
        {
            return PipelineResult.Failure("Fix these first:", errors);
        }

        if (NeedsVerification(current, merged))
        {
            var verification = await verifier.VerifyAsync(merged, progress, cancellationToken);
            if (verification.Problem is not { } verified)
            {
                return PipelineResult.Failure("The edited draft didn't pass verification, so it wasn't saved:", verification.Errors);
            }

            merged = verified;
        }

        if (!await drafts.ReplaceDraftAsync(merged, cancellationToken))
        {
            return PipelineResult.Failure("This draft was reviewed elsewhere in the meantime, so the edits weren't saved.");
        }

        if (accept && !await drafts.ReviewAsync(merged.Id, ProblemStatus.Accepted, null, clock.UtcNow, cancellationToken))
        {
            return PipelineResult.Failure("The edits were saved, but the draft was reviewed elsewhere before it could be accepted.");
        }

        return PipelineResult.Success(await problems.GetBySlugAsync(merged.Slug, cancellationToken) ?? merged);
    }

    /// <summary>Whether the edits touch anything verification depends on.</summary>
    public static bool NeedsVerification(Problem before, Problem after) =>
        before.ReferenceSolution != after.ReferenceSolution
        || before.BruteForceSolution != after.BruteForceSolution
        || before.CheckerCode != after.CheckerCode
        || !Cases(before).SequenceEqual(Cases(after));

    /// <summary>The reviewer's changes applied to the stored Draft. Identity, signature, comparison and Patterns stay as stored.</summary>
    private static Problem Merge(Problem current, Problem edited)
    {
        var merged = current.Clone();
        merged.Title = DraftValidator.Clean(edited.Title);
        merged.Difficulty = Enum.IsDefined(edited.Difficulty) ? edited.Difficulty : current.Difficulty;
        merged.ExpectedMinutes = edited.ExpectedMinutes;
        merged.StatementMarkdown = DraftValidator.Clean(edited.StatementMarkdown);
        merged.ReferenceSolution = DraftValidator.Clean(edited.ReferenceSolution);
        merged.BruteForceSolution = string.IsNullOrWhiteSpace(edited.BruteForceSolution) ? null : DraftValidator.Clean(edited.BruteForceSolution);
        merged.CheckerCode = current.Comparison == ComparisonMode.Checker ? DraftValidator.Clean(edited.CheckerCode) : null;
        merged.SimilarLeetCodeUrl = DraftValidator.SafeLeetCodeUrl(edited.SimilarLeetCodeUrl);
        merged.Hints = edited.Hints
            .Where(h => !string.IsNullOrWhiteSpace(h.Text))
            .OrderBy(h => h.Order)
            .Select((h, i) => new Hint { ProblemId = current.Id, Order = i + 1, Text = DraftValidator.Clean(h.Text) })
            .ToList();

        // Visible cases first, then hidden, so the order matches what the workspace shows and Submit runs.
        merged.TestCases = edited.TestCases
            .OrderBy(t => t.IsHidden)
            .ThenBy(t => t.Order)
            .Select((t, i) => new TestCase
            {
                ProblemId = current.Id,
                Order = i + 1,
                InputJson = t.IsLarge ? null : t.InputJson?.Trim(),
                GeneratorCode = t.IsLarge ? DraftValidator.Clean(t.GeneratorCode) : null,
                // A large case's output is computed by verification; a new one has none until then.
                ExpectedJson = t.IsLarge ? t.ExpectedJson ?? DraftValidator.PendingExpectedJson : t.ExpectedJson?.Trim() ?? "",
                IsHidden = t.IsHidden || t.IsLarge,
                IsLarge = t.IsLarge,
            })
            .ToList();
        return merged;
    }

    private static List<string> CheckEdits(Problem problem)
    {
        var errors = new List<string>();
        if (problem.Title.Length is 0 or > DraftValidator.MaxTitleLength)
        {
            errors.Add($"The title must be between 1 and {DraftValidator.MaxTitleLength} characters.");
        }

        if (problem.StatementMarkdown.Length > DraftValidator.MaxStatementLength)
        {
            errors.Add($"The statement can be at most {DraftValidator.MaxStatementLength:N0} characters.");
        }

        if (problem.TestCases.Any(t => t.IsLarge && string.IsNullOrWhiteSpace(t.GeneratorCode)))
        {
            errors.Add("Every large Test Case needs its generator code.");
        }

        if (!problem.TestCases.Any(t => !t.IsLarge && t.IsHidden))
        {
            errors.Add("Keep at least one small hidden Test Case, so the Reference Solution is checked against more than the examples.");
        }

        errors.AddRange(ProblemValidator.Validate(problem));
        return errors;
    }

    private static IEnumerable<(string?, string?, string?, bool, bool)> Cases(Problem problem) =>
        problem.TestCases
            .OrderBy(t => t.IsHidden)
            .ThenBy(t => t.Order)
            .Select(t => (t.InputJson, t.GeneratorCode, t.IsLarge ? null : t.ExpectedJson, t.IsHidden, t.IsLarge));
}
