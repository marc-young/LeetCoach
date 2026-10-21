using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Generation;

/// <summary>Any Problem, whatever its status, without its content. Pattern lists are in link order.</summary>
public sealed record ProblemListing(
    int Id,
    string Slug,
    string Title,
    Difficulty Difficulty,
    ProblemStatus Status,
    ProblemSource Source,
    IReadOnlyList<string> PatternNames,
    IReadOnlyList<int> PatternIds,
    DateTime CreatedAt,
    DateTime? ReviewedAt,
    string? RejectionReason);

/// <summary>Draft Problems and their review (spec §8.3).</summary>
public interface IDraftStore
{
    /// <summary>Every Problem of every status.</summary>
    Task<IReadOnlyList<ProblemListing>> ListAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Stores a new Draft. If its slug was taken in the meantime, a numbered one is used instead.
    /// Returns the stored Problem with its id and final slug.
    /// </summary>
    Task<Problem> AddDraftAsync(Problem draft, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces a Draft's content (everything but its identity, Patterns and status), including its Test Cases and
    /// Hints. Returns false if it no longer exists or is no longer a Draft.
    /// </summary>
    Task<bool> ReplaceDraftAsync(Problem draft, CancellationToken cancellationToken);

    /// <summary>Accepts or rejects a Draft. Returns false if it no longer exists or was already reviewed.</summary>
    Task<bool> ReviewAsync(int problemId, ProblemStatus status, string? rejectionReason, DateTime reviewedAt, CancellationToken cancellationToken);
}

/// <summary>The result of a step that either produces a Problem or explains, in a list, what stopped it.</summary>
public sealed record PipelineResult(Problem? Problem, string? Error, IReadOnlyList<string> Details)
{
    public bool Succeeded => Problem is not null;

    public static PipelineResult Success(Problem problem) => new(problem, null, []);

    public static PipelineResult Failure(string error, IReadOnlyList<string>? details = null) => new(null, error, details ?? []);
}
