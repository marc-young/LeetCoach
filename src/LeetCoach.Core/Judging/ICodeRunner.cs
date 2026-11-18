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
/// <param name="Schema">For a SQL Problem (spec §13.3): its <c>CREATE TABLE</c> statements. The code is then one T-SQL
/// query, each case's input is the rows of the tables, and <see cref="Comparison"/> is <see cref="ComparisonMode.Exact"/>
/// for an ordered result and <see cref="ComparisonMode.Unordered"/> otherwise.</param>
public sealed record RunRequest(
    ProblemSignature Signature,
    ComparisonMode Comparison,
    string? CheckerCode,
    int TimeLimitMs,
    string UserCode,
    IReadOnlyList<RunCase> Cases,
    RunMode Mode,
    AnswerRules AnswerRules = AnswerRules.None,
    string? ProvidedTypes = null,
    string? Schema = null)
{
    /// <summary>The request for a Problem's own settings: the judge, rules and types a Submit would use.</summary>
    public static RunRequest For(Problem problem, string code, IReadOnlyList<RunCase> cases, RunMode mode, int? timeLimitMs = null, AnswerRules? rules = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        return new RunRequest(
            problem.Signature, problem.Comparison, problem.CheckerCode, timeLimitMs ?? problem.TimeLimitMs, code, cases, mode,
            rules ?? problem.AnswerRules, problem.ProvidedTypes, problem.Schema);
    }
}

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
