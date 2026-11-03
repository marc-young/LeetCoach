namespace LeetCoach.Core.Judging;

public enum RunStatus
{
    /// <summary>The solution compiled and its cases ran (they may still have failed).</summary>
    Completed,

    CompileError,

    /// <summary>Something went wrong in LeetCoach or the Problem's data, not in the solution.</summary>
    InternalError,
}

public enum CaseVerdict
{
    Passed,
    WrongAnswer,
    RuntimeError,
    TimeLimitExceeded,
    MemoryLimitExceeded,

    /// <summary>A custom input couldn't be turned into arguments for the method.</summary>
    InvalidInput,

    /// <summary>A custom input ran; it has no expected output to compare with.</summary>
    Executed,

    /// <summary>
    /// The solution consumed an instrumented sequence in a way the case forbids (spec §12.5): enumerated it too often, read
    /// too much of it, or read it before its result was enumerated. <see cref="CaseResult.Error"/> says which, and where.
    /// </summary>
    SequenceMisuse,
}

public sealed record CompileDiagnostic(string Id, string Message, int Line, int Column, int EndLine, int EndColumn);

public sealed record RuntimeErrorInfo(string Type, string Message, int? Line);

public sealed record CaseResult(
    int Index,
    string Label,
    bool IsHidden,
    bool IsCustom,
    CaseVerdict Verdict,
    string? InputDisplay,
    string? ExpectedDisplay,
    string? ActualDisplay,
    string Console,
    bool ConsoleTruncated,
    double ElapsedMs,
    RuntimeErrorInfo? Error,
    string? Message,
    string? ActualJson = null)
{
    // ActualJson is the complete output, where ActualDisplay may be truncated for the screen. Verification
    // uses it to store a large case's expected output, computed by the Reference Solution (spec §8.2).

    public bool IsFailure => Verdict is not (CaseVerdict.Passed or CaseVerdict.Executed);
}

public sealed record RunResult(
    RunStatus Status,
    IReadOnlyList<CompileDiagnostic> Diagnostics,
    IReadOnlyList<CaseResult> Cases,
    int TotalCases,
    string? InternalError,
    TimeSpan Elapsed)
{
    /// <summary>Every case ran, and none failed.</summary>
    public bool AllPassed => Status == RunStatus.Completed && Cases.Count == TotalCases && !Cases.Any(c => c.IsFailure);

    public int PassedCount => Cases.Count(c => !c.IsFailure);

    public CaseResult? FirstFailure => Cases.FirstOrDefault(c => c.IsFailure);

    public static RunResult CompileFailed(IReadOnlyList<CompileDiagnostic> diagnostics, int totalCases, TimeSpan elapsed) =>
        new(RunStatus.CompileError, diagnostics, [], totalCases, null, elapsed);

    public static RunResult Internal(string message, int totalCases, TimeSpan elapsed) =>
        new(RunStatus.InternalError, [], [], totalCases, message, elapsed);
}
