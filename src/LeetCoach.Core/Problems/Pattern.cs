namespace LeetCoach.Core.Problems;

public sealed class Pattern
{
    public int Id { get; set; }

    /// <summary>Stable key used by the Catalogue file.</summary>
    public required string Slug { get; set; }

    public required string Name { get; set; }

    public string Description { get; set; } = "";

    /// <summary>The Problem Set the Pattern belongs to (spec §12.1). Every Pattern of a Problem is in the same one.</summary>
    public int ProblemSetId { get; set; } = ProblemSet.AlgorithmsId;

    /// <summary>Position in the teaching order of the Pattern's Problem Set.</summary>
    public int TeachingOrder { get; set; }

    public int? MergedIntoId { get; set; }
}
