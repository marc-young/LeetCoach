using LeetCoach.Core.Attempts;
using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Workspace;

/// <summary>A Problem without its content. <see cref="PatternIds"/> and <see cref="PatternNames"/> are in link order: the first is the default Target Pattern.</summary>
public sealed record ProblemSummary(
    int Id,
    string Slug,
    string Title,
    Difficulty Difficulty,
    int ExpectedMinutes,
    IReadOnlyList<string> PatternNames,
    IReadOnlyList<int> PatternIds);

public interface IProblemStore
{
    Task<IReadOnlyList<ProblemSummary>> ListAcceptedAsync(CancellationToken cancellationToken);

    /// <summary>Loads a Problem with its Patterns, Test Cases and Hints.</summary>
    Task<Problem?> GetBySlugAsync(string slug, CancellationToken cancellationToken);
}

public interface IAttemptStore
{
    Task<Attempt?> GetAsync(int id, CancellationToken cancellationToken);

    /// <summary>The most recently started Attempt at a Problem.</summary>
    Task<Attempt?> GetLatestForProblemAsync(int problemId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Attempt>> ListOpenAsync(CancellationToken cancellationToken);

    /// <summary>All Attempts, most recent first.</summary>
    Task<IReadOnlyList<Attempt>> ListAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Adds an open Attempt, unless the Problem already has one (e.g. started in another tab),
    /// in which case that one is returned instead.
    /// </summary>
    Task<Attempt> AddOrGetOpenAsync(Attempt attempt, CancellationToken cancellationToken);

    /// <summary>Saves changes. Returns false if the Attempt was changed elsewhere since it was loaded.</summary>
    Task<bool> TryUpdateAsync(Attempt attempt, CancellationToken cancellationToken);
}
