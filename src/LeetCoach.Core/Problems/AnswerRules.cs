namespace LeetCoach.Core.Problems;

/// <summary>
/// Constraints on how a Fluency Problem's answer is written (spec §12.6), checked from the code before any Test Case runs
/// and reported like compile errors. Stored as flags in one integer column.
/// </summary>
[Flags]
public enum AnswerRules
{
    None = 0,

    /// <summary>No <c>for</c>, <c>foreach</c>, <c>while</c>, <c>do</c> or <c>goto</c>.</summary>
    NoLoops = 1,
}

/// <summary>A rule's diagnostic id and how it is described to the user.</summary>
public sealed record AnswerRuleInfo(AnswerRules Rule, string DiagnosticId, string Title, string Description);

public static class AnswerRuleCatalog
{
    /// <summary>Every rule this version knows. A stored flag outside these is ignored, so a newer database can't break an older app.</summary>
    public static IReadOnlyList<AnswerRuleInfo> All { get; } =
    [
        new(AnswerRules.NoLoops, "LC0101", "No loops", "Don't use `for`, `foreach`, `while`, `do` or `goto`: express the answer with LINQ operators."),
    ];

    public static AnswerRules Known { get; } = All.Aggregate(AnswerRules.None, (set, info) => set | info.Rule);

    /// <summary>The known rules in the set, in catalogue order.</summary>
    public static IReadOnlyList<AnswerRuleInfo> In(AnswerRules rules) => All.Where(info => (rules & info.Rule) != AnswerRules.None).ToList();

    /// <summary>The set without unknown flags.</summary>
    public static AnswerRules KnownOnly(this AnswerRules rules) => rules & Known;

    /// <summary>Whether a compile diagnostic reports a broken Answer Rule rather than an ordinary compile error.</summary>
    public static bool IsAnswerRuleDiagnostic(string diagnosticId) => All.Any(info => info.DiagnosticId == diagnosticId);
}
