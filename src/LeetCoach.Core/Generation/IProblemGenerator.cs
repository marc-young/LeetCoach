using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Generation;

/// <summary>
/// What to generate (spec §8.1), with the context that keeps a new Problem from repeating old ones. The Pattern's
/// Problem Set decides the Verification Profile, and with it the prompt, the draft schema and the checks (spec §12.7).
/// Without one the request is for Algorithms, as before Problem Sets existed.
/// </summary>
public sealed record GenerationRequest(
    Pattern Pattern,
    Difficulty Difficulty,
    string? Description,
    IReadOnlyList<string> RecentRejectionReasons,
    IReadOnlyList<Pattern> OtherPatterns,
    IReadOnlyList<string> ExistingTitles,
    ProblemSet? ProblemSet = null)
{
    public VerificationProfile Profile => ProblemSet?.Verification ?? VerificationProfile.Algorithmic;
}

/// <summary>An earlier reply in the same generation, and what was wrong with it (spec §8.2, step 4).</summary>
public sealed record RepairRound(string ReplyJson, IReadOnlyList<string> Errors);

/// <summary>
/// The generator's answer: a parsed draft; a reply that couldn't be parsed (which a repair round may fix); or a
/// failure that retrying won't fix, such as a rejected API key.
/// </summary>
public sealed record GeneratorReply(ProblemDraft? Draft, string ReplyJson, string? Error, bool CanRepair)
{
    public static GeneratorReply Drafted(ProblemDraft draft, string replyJson) => new(draft, replyJson, null, CanRepair: true);

    public static GeneratorReply Malformed(string replyJson, string error) => new(null, replyJson, error, CanRepair: true);

    public static GeneratorReply Failed(string error) => new(null, "", error, CanRepair: false);
}

/// <summary>Drafts original Problems with an LLM (spec §8). The real implementation calls Claude; tests use fixed drafts.</summary>
public interface IProblemGenerator
{
    /// <summary>Why generation can't run right now (e.g. no API key), or null when it can.</summary>
    string? UnavailableReason { get; }

    /// <summary>
    /// Drafts a Problem. <paramref name="repairs"/> holds this generation's earlier replies and their errors, oldest
    /// first, so the generator can ask for a corrected draft. Never throws for API or network failures; only for cancellation.
    /// </summary>
    Task<GeneratorReply> GenerateAsync(GenerationRequest request, IReadOnlyList<RepairRound> repairs, CancellationToken cancellationToken);
}
