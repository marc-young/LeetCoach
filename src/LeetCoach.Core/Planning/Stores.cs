using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Planning;

public interface IPatternStore
{
    /// <summary>Every Pattern, including ones merged into another.</summary>
    Task<IReadOnlyList<Pattern>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Adds a Pattern. Returns null if its slug is already taken.</summary>
    Task<Pattern?> AddAsync(Pattern pattern, CancellationToken cancellationToken);

    /// <summary>Renames a Pattern and replaces its description. Returns false if it doesn't exist or was merged.</summary>
    Task<bool> UpdateAsync(int id, string name, string description, CancellationToken cancellationToken);

    /// <summary>Numbers the given Patterns' teaching order 1, 2, 3, … in the order given.</summary>
    Task SetTeachingOrderAsync(IReadOnlyList<int> orderedIds, CancellationToken cancellationToken);

    /// <summary>
    /// Merges one Pattern into another in a single transaction (spec §5.1): re-points the source's Attempts
    /// and Problem links to the target and marks the source as merged. Returns an error message, or null on success.
    /// </summary>
    Task<string?> MergeAsync(int sourceId, int targetId, CancellationToken cancellationToken);

    /// <summary>Every Problem Set, in <see cref="ProblemSet.Order"/>. Patterns are grouped by these (spec §12.1).</summary>
    Task<IReadOnlyList<ProblemSet>> ListProblemSetsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Saves a Problem Set's planning settings: whether it is active, Problems per day, new Patterns per day and Practice
    /// Difficulties. Nothing else about it changes. Returns false if it doesn't exist.
    /// </summary>
    Task<bool> UpdateProblemSetSettingsAsync(ProblemSet settings, CancellationToken cancellationToken);
}

public interface ISettingsStore
{
    /// <summary>The saved settings, or the defaults if none were saved.</summary>
    Task<Settings> GetAsync(CancellationToken cancellationToken);

    Task SaveAsync(Settings settings, CancellationToken cancellationToken);
}
