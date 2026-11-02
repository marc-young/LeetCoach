using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Judging;

/// <summary>Compiles a solution and runs it against Test Cases (spec §7.1).</summary>
public interface ICodeRunner
{
    /// <summary>
    /// Never throws for anything the solution does; compile errors, crashes and timeouts are reported in the result.
    /// </summary>
    Task<RunResult> RunAsync(RunRequest request, CancellationToken cancellationToken);
}

public enum RunMode
{
    /// <summary>Run every case, even after one fails.</summary>
    Run,

    /// <summary>Stop at the first failing case.</summary>
    Submit,
}

/// <param name="AnswerRules">Checked from the code after it compiles and before any case runs (spec §12.6); a broken
/// rule is reported as a compile error.</param>
/// <param name="ProvidedTypes">The Problem's Provided Types (spec §12.4), compiled into the same assembly as the user's code.</param>
public sealed record RunRequest(
    ProblemSignature Signature,
    ComparisonMode Comparison,
    string? CheckerCode,
    int TimeLimitMs,
    string UserCode,
    IReadOnlyList<RunCase> Cases,
    RunMode Mode,
    AnswerRules AnswerRules = AnswerRules.None,
    string? ProvidedTypes = null);

/// <summary>One case to execute. Exactly one of <see cref="InputJson"/> and <see cref="GeneratorCode"/> is set.</summary>
public sealed record RunCase(
    string Label,
    string? InputJson,
    string? GeneratorCode,
    string? ExpectedJson,
    bool IsHidden,
    bool IsCustom)
{
    public static RunCase FromTestCase(TestCase testCase, string label) =>
        new(label, testCase.InputJson, testCase.GeneratorCode, testCase.ExpectedJson, testCase.IsHidden, IsCustom: false);

    public static RunCase Custom(string label, string inputJson) =>
        new(label, inputJson, GeneratorCode: null, ExpectedJson: null, IsHidden: false, IsCustom: true);
}
