namespace LeetCoach.Core.Problems;

public sealed class Pattern
{
    public int Id { get; set; }

    /// <summary>Stable key used by the Catalogue file.</summary>
    public required string Slug { get; set; }

    public required string Name { get; set; }

    public string Description { get; set; } = "";

    public int TeachingOrder { get; set; }

    public int? MergedIntoId { get; set; }
}
