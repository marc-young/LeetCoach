namespace LeetCoach.Core.Problems;

public enum Difficulty
{
    Easy,
    Medium,
    Hard,
}

public enum ProblemStatus
{
    Draft,
    Accepted,
    Rejected,
}

public enum ProblemSource
{
    Seed,
    Generated,
}

/// <summary>How a solution's output is compared with a Test Case's expected output.</summary>
public enum ComparisonMode
{
    /// <summary>Structural JSON equality.</summary>
    Exact,

    /// <summary>A top-level list whose elements may appear in any order.</summary>
    Unordered,

    /// <summary>Inner lists in any order, and the outer list in any order.</summary>
    UnorderedDeep,

    /// <summary>Structural equality, with numbers equal within 1e-5.</summary>
    Tolerance,

    /// <summary>The Problem's own checker decides, for Problems with several valid answers.</summary>
    Checker,
}
