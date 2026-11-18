using System.Globalization;
using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Generation;

/// <summary>What verification measured, for the review screen and the generation log.</summary>
public sealed record VerificationSummary(
    int SmallCases,
    int LargeCases,
    double SlowestReferenceMs,
    int TimeLimitMs,
    int BruteForceTimeouts);

/// <summary>A verified copy of the Problem, or the reasons it failed, phrased so the model can fix them.</summary>
public sealed record Verification(Problem? Problem, IReadOnlyList<string> Errors, VerificationSummary? Summary)
{
    /// <summary>
    /// Relational only: the Plausible Mistakes that passed every hidden case. A repair must keep them and add a case that
    /// catches them (spec §13.7).
    /// </summary>
    public IReadOnlyList<PlausibleMistake> UncaughtMistakes { get; init; } = [];

    public static Verification Failed(params IEnumerable<string> errors) => new(null, errors.ToList(), null);
}

/// <summary>
/// Spec §8.2, step 3, and §7.3: runs a Problem's Reference Solution through the real judge.
/// <list type="number">
/// <item>The Reference Solution must compile and pass every small Test Case, which the model wrote independently.</item>
/// <item>The large-case generators must run; the Reference Solution's outputs become their expected values, and its
/// slowest case sets the Time Limit (10×, at least 2 s).</item>
/// <item>The finished Problem is judged exactly as a Submit would judge it, so a checker that rejects the Reference
/// Solution's own output, or a Time Limit that is too tight, is caught here rather than by the user.</item>
/// <item>The brute force, a second independent solution, must agree on every small case and exceed the Time Limit
/// on at least one large case: that cross-checks the expected values and proves the large cases separate the
/// intended complexity from a naive one.</item>
/// </list>
/// </summary>
public sealed class ProblemVerifier(ICodeRunner runner)
{
    public const int MinTimeLimitMs = 2_000;
    public const int TimeLimitFactor = 10;

    /// <summary>A slower Reference Solution would need a Time Limit over 20 s, which makes Submit tedious.</summary>
    public const int MaxReferenceMs = 2_000;

    /// <summary>Large cases test speed; a huge expected output would bloat the Catalogue file for no gain.</summary>
    public const int MaxLargeExpectedChars = 100_000;

    private const int MaxListed = 6;
    private const int MaxShownChars = 400;

    /// <summary>Verifies an Algorithms Problem (spec §8.2, §7.3).</summary>
    public Task<Verification> VerifyAsync(Problem problem, IProgress<string>? progress, CancellationToken cancellationToken) =>
        VerifyAsync(problem, VerificationProfile.Algorithmic, progress, cancellationToken);

    /// <summary>Verifies a Problem by its Problem Set's Verification Profile (spec §12.3, ADR 0008).</summary>
    public Task<Verification> VerifyAsync(Problem problem, VerificationProfile profile, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(problem);
        return profile switch
        {
            VerificationProfile.Algorithmic => VerifyAlgorithmicAsync(problem, progress, cancellationToken),
            VerificationProfile.Fluency => VerifyFluencyAsync(problem, progress, cancellationToken),
            VerificationProfile.Relational => VerifyRelationalAsync(problem, progress, cancellationToken),
            _ => Task.FromResult(Verification.Failed($"Unknown Verification Profile {profile}.")),
        };
    }

    private async Task<Verification> VerifyAlgorithmicAsync(Problem problem, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var cases = Labelled(problem);
        var small = cases.Count(c => !c.TestCase.IsLarge);
        var large = cases.Count - small;
        if (small == 0)
        {
            return Verification.Failed("The problem has no small Test Cases to check the Reference Solution against.");
        }

        // 1. The Reference Solution against the small cases, computing the large cases' outputs as it goes.
        progress?.Report($"Running the Reference Solution on {small} small and {large} large test case(s)");
        var first = await RunAsync(problem, problem.ReferenceSolution, cases, expectLarge: false, DraftValidator.VerificationTimeLimitMs, RunMode.Run, AnswerRules.None, cancellationToken);
        if (Unfinished(first, RunMode.Run, "referenceSolution") is { } stopped)
        {
            return Verification.Failed(stopped);
        }

        var errors = new List<string>();
        var computed = new Dictionary<TestCase, string>();
        foreach (var result in first.Cases)
        {
            var labelled = cases[result.Index];
            if (!labelled.TestCase.IsLarge)
            {
                if (result.IsFailure)
                {
                    errors.Add(DescribeReferenceFailure(labelled.Label, result));
                }
            }
            else if (result.Verdict == CaseVerdict.Executed && result.ActualJson is { } output)
            {
                if (output.Length > MaxLargeExpectedChars)
                {
                    errors.Add($"{labelled.Label}: the output is {output.Length:N0} characters long. Large cases test speed, so shape them so the answer stays small (under {MaxLargeExpectedChars:N0} characters), e.g. a count or a single value.");
                }
                else
                {
                    computed[labelled.TestCase] = output;
                }
            }
            else
            {
                errors.Add(DescribeLargeFailure(labelled.Label, result));
            }
        }

        if (errors.Count > 0)
        {
            return Verification.Failed(Limit(errors));
        }

        var slowestCase = first.Cases.MaxBy(c => c.ElapsedMs)!;
        var slowest = slowestCase.ElapsedMs;
        if (slowest > MaxReferenceMs)
        {
            return Verification.Failed(
                $"The Reference Solution took {Ms(slowest)} on {cases[slowestCase.Index].Label}. Keep every case under {Ms(MaxReferenceMs)} for the intended solution (make the large input smaller), so the Time Limit stays reasonable.");
        }

        var verified = problem.Clone();
        verified.TimeLimitMs = TimeLimitFor(slowest);
        // Clone keeps the list order, so each copy sits at its original's index.
        for (var i = 0; i < problem.TestCases.Count; i++)
        {
            if (computed.TryGetValue(problem.TestCases[i], out var output))
            {
                verified.TestCases[i].ExpectedJson = output;
            }
        }

        // 2. The finished Problem, judged exactly as a Submit would judge it.
        progress?.Report($"Judging the Reference Solution as a Submit, with a {Ms(verified.TimeLimitMs)} Time Limit");
        var verifiedCases = Labelled(verified);
        var submit = await RunAsync(verified, verified.ReferenceSolution, verifiedCases, expectLarge: true, verified.TimeLimitMs, RunMode.Submit, AnswerRules.None, cancellationToken);
        if (Unfinished(submit, RunMode.Submit, "referenceSolution") is { } submitStopped)
        {
            return Verification.Failed(submitStopped);
        }

        if (!submit.AllPassed)
        {
            var failure = submit.FirstFailure!;
            return Verification.Failed(
                $"Judged as a Submit with the final Time Limit of {Ms(verified.TimeLimitMs)}, the Reference Solution failed {verifiedCases[failure.Index].Label}: {Verdict(failure)}."
                + (verified.Comparison == ComparisonMode.Checker ? " Check that `checkerCode` accepts every correct answer, including the Reference Solution's." : ""));
        }

        // 3. The brute force: a second, independent solution.
        var timeouts = 0;
        if (!string.IsNullOrWhiteSpace(verified.BruteForceSolution))
        {
            progress?.Report("Cross-checking with the brute force");
            var brute = await RunAsync(verified, verified.BruteForceSolution, verifiedCases, expectLarge: true, verified.TimeLimitMs, RunMode.Run, AnswerRules.None, cancellationToken);
            if (Unfinished(brute, RunMode.Run, "bruteForceSolution") is { } bruteStopped)
            {
                return Verification.Failed(bruteStopped);
            }

            foreach (var result in brute.Cases)
            {
                var labelled = verifiedCases[result.Index];
                if (labelled.TestCase.IsLarge && result.Verdict is CaseVerdict.TimeLimitExceeded or CaseVerdict.MemoryLimitExceeded)
                {
                    timeouts++;
                }
                else if (result.Verdict == CaseVerdict.WrongAnswer)
                {
                    errors.Add(
                        $"The brute force disagrees on {labelled.Label}: it returned {Shorten(result.ActualDisplay)}, but the expected output is {Shorten(result.ExpectedDisplay)}"
                        + (labelled.TestCase.IsLarge
                            ? " (computed by the Reference Solution). One of the two solutions is wrong."
                            : " (and the Reference Solution agrees with it). Work this case out by hand: fix the expected output if it is wrong, otherwise fix the brute force.")
                        + $" Input: {Shorten(result.InputDisplay)}");
                }
                else if (result.IsFailure && !labelled.TestCase.IsLarge)
                {
                    errors.Add($"The brute force failed {labelled.Label}: {Verdict(result)}. It must be correct on every small case.");
                }
            }

            if (errors.Count == 0 && timeouts == 0 && large > 0)
            {
                var bruteSlowest = brute.Cases.Where(c => verifiedCases[c.Index].TestCase.IsLarge).Select(c => c.ElapsedMs).DefaultIfEmpty(0).Max();
                errors.Add(
                    $"The brute force finished every large case within the {Ms(verified.TimeLimitMs)} Time Limit (its slowest took {Ms(bruteSlowest)}), so the large cases don't separate the intended solution from a naive one. "
                    + "Make the large inputs big enough that the brute force exceeds the limit while the Reference Solution stays fast, or make the brute force the genuinely naive approach.");
            }

            if (errors.Count > 0)
            {
                return Verification.Failed(Limit(errors));
            }
        }

        return new Verification(verified, [], new VerificationSummary(small, large, slowest, verified.TimeLimitMs, timeouts));
    }

    /// <summary>
    /// The Fluency profile (spec §12.3, ADR 0008). Speed isn't tested, so there are no large cases and no Brute Force:
    /// <list type="number">
    /// <item>The Reference Solution must satisfy every Answer Rule and pass every Test Case.</item>
    /// <item>The finished Problem, with its flat Time Limit, is judged exactly as a Submit would judge it.</item>
    /// <item>The Plain Solution, written without regard to the rules, must pass every Test Case too, which cross-checks
    /// the expected values; and it must break at least one Answer Rule, which proves the rules constrain the answer.</item>
    /// </list>
    /// </summary>
    private async Task<Verification> VerifyFluencyAsync(Problem problem, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var rules = problem.AnswerRules.KnownOnly();
        if (rules == AnswerRules.None)
        {
            return Verification.Failed("A Fluency problem needs at least one Answer Rule, so it can't be solved without the operators it is about.");
        }

        if (AnswerRuleCatalog.AreContradictory(rules))
        {
            return Verification.Failed("Query syntax and Method syntax can't both be required: no answer could satisfy them.");
        }

        if (string.IsNullOrWhiteSpace(problem.PlainSolution))
        {
            return Verification.Failed("A Fluency problem needs a `plainSolution`: an obviously correct solution that ignores the Answer Rules, usually with loops.");
        }

        if (problem.TestCases.Any(t => t.IsLarge || t.GeneratorCode is not null))
        {
            return Verification.Failed("A Fluency problem has no large or generated Test Cases: it tests how the answer is written, not its speed.");
        }

        var cases = Labelled(problem);
        if (cases.Count == 0)
        {
            return Verification.Failed("The problem has no Test Cases to check the Reference Solution against.");
        }

        // 1. The Reference Solution, with the rules.
        progress?.Report($"Running the Reference Solution on {cases.Count} test case(s), with its Answer Rules");
        var first = await RunAsync(problem, problem.ReferenceSolution, cases, expectLarge: true, DraftValidator.VerificationTimeLimitMs, RunMode.Run, rules, cancellationToken);
        if (BrokenRules(first) is { Count: > 0 } broken)
        {
            return Verification.Failed(
            [
                "The Reference Solution breaks its own Answer Rules:",
                .. broken.Take(MaxListed).Select(d => $"  line {d.Line}: {d.Message}"),
            ]);
        }

        if (Unfinished(first, RunMode.Run, "referenceSolution") is { } stopped)
        {
            return Verification.Failed(stopped);
        }

        var errors = first.Cases.Where(c => c.IsFailure).Select(c => DescribeReferenceFailure(cases[c.Index].Label, c)).ToList();
        if (errors.Count > 0)
        {
            return Verification.Failed(Limit(errors));
        }

        var slowestCase = first.Cases.MaxBy(c => c.ElapsedMs)!;
        var slowest = slowestCase.ElapsedMs;
        if (slowest > MaxReferenceMs)
        {
            return Verification.Failed(
                $"The Reference Solution took {Ms(slowest)} on {cases[slowestCase.Index].Label}. A Fluency problem's cases should be small; keep every case under {Ms(MaxReferenceMs)}.");
        }

        // A flat Time Limit: it only stops runaway code, since a Fluency problem doesn't test speed (ADR 0008).
        var verified = problem.Clone();
        verified.TimeLimitMs = MinTimeLimitMs;

        // 2. The finished Problem, judged exactly as a Submit would judge it.
        progress?.Report($"Judging the Reference Solution as a Submit, with a {Ms(verified.TimeLimitMs)} Time Limit");
        var submit = await RunAsync(verified, verified.ReferenceSolution, cases, expectLarge: true, verified.TimeLimitMs, RunMode.Submit, rules, cancellationToken);
        if (Unfinished(submit, RunMode.Submit, "referenceSolution") is { } submitStopped)
        {
            return Verification.Failed(submitStopped);
        }

        if (!submit.AllPassed)
        {
            var failure = submit.FirstFailure!;
            return Verification.Failed(
                $"Judged as a Submit with the Time Limit of {Ms(verified.TimeLimitMs)}, the Reference Solution failed {cases[failure.Index].Label}: {Verdict(failure)}."
                + (verified.Comparison == ComparisonMode.Checker ? " Check that `checkerCode` accepts every correct answer, including the Reference Solution's." : ""));
        }

        // 3. The Plain Solution: correct without the rules, refused with them.
        progress?.Report("Cross-checking with the Plain Solution");
        var plain = await RunAsync(verified, verified.PlainSolution!, cases, expectLarge: true, verified.TimeLimitMs, RunMode.Run, AnswerRules.None, cancellationToken);
        if (Unfinished(plain, RunMode.Run, "plainSolution") is { } plainStopped)
        {
            return Verification.Failed(plainStopped);
        }

        foreach (var result in plain.Cases.Where(c => c.IsFailure))
        {
            var label = cases[result.Index].Label;
            errors.Add(result.Verdict == CaseVerdict.WrongAnswer
                ? $"The Plain Solution disagrees on {label}: it returned {Shorten(result.ActualDisplay)}, but the expected output is {Shorten(result.ExpectedDisplay)} (and the Reference Solution agrees with it). "
                    + $"Work this case out by hand: fix the expected output if it is wrong, otherwise fix the Plain Solution. Input: {Shorten(result.InputDisplay)}"
                : $"The Plain Solution failed {label}: {Verdict(result)}. It must be correct on every case.");
        }

        if (errors.Count > 0)
        {
            return Verification.Failed(Limit(errors));
        }

        var constrained = await RunAsync(verified, verified.PlainSolution!, cases.Take(1).ToList(), expectLarge: true, verified.TimeLimitMs, RunMode.Run, rules, cancellationToken);
        if (BrokenRules(constrained) is not { Count: > 0 })
        {
            var names = string.Join(", ", AnswerRuleCatalog.In(rules).Select(r => r.Title));
            return Verification.Failed(
                $"The Plain Solution satisfies every Answer Rule ({names}), so the rules don't show that the problem needs its operators. "
                + "Write the Plain Solution the obvious way without them (e.g. with loops), or choose rules that the obvious solution breaks.");
        }

        return new Verification(verified, [], new VerificationSummary(cases.Count, 0, slowest, verified.TimeLimitMs, 0));
    }

    /// <summary>
    /// The Relational profile (spec §13.2, ADR 0010). Speed isn't tested and there are no Answer Rules:
    /// <list type="number">
    /// <item>The Reference Solution must pass every Test Case, and then again judged as a Submit with the flat Time Limit.</item>
    /// <item>The Alternative Solution, written a different way, must pass every Test Case too, which cross-checks the
    /// expected outputs.</item>
    /// <item>Every Plausible Mistake must be a valid query that fails at least one hidden Test Case, which proves the hidden
    /// cases catch the bugs the Pattern is about.</item>
    /// </list>
    /// </summary>
    private async Task<Verification> VerifyRelationalAsync(Problem problem, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (ProblemValidator.Validate(problem, VerificationProfile.Relational) is { Count: > 0 } invalid)
        {
            return Verification.Failed(Limit([.. invalid]));
        }

        var cases = Labelled(problem);

        // 1. The Reference Solution.
        progress?.Report($"Running the Reference Solution on {cases.Count} test case(s)");
        var first = await RunAsync(problem, problem.ReferenceSolution, cases, expectLarge: true, DraftValidator.VerificationTimeLimitMs, RunMode.Run, AnswerRules.None, cancellationToken);
        if (Unfinished(first, RunMode.Run, "referenceSolution") is { } stopped)
        {
            return Verification.Failed(stopped);
        }

        var errors = first.Cases.Where(c => c.IsFailure).Select(c => DescribeReferenceFailure(cases[c.Index].Label, c)).ToList();
        if (errors.Count > 0)
        {
            return Verification.Failed(Limit(errors));
        }

        var slowestCase = first.Cases.MaxBy(c => c.ElapsedMs)!;
        var slowest = slowestCase.ElapsedMs;
        if (slowest > MaxReferenceMs)
        {
            return Verification.Failed(
                $"The Reference Solution took {Ms(slowest)} on {cases[slowestCase.Index].Label}. A SQL problem's tables should be small; keep every case under {Ms(MaxReferenceMs)}.");
        }

        // A flat Time Limit: it only stops runaway queries, since a SQL problem doesn't test speed (ADR 0010).
        var verified = problem.Clone();
        verified.TimeLimitMs = MinTimeLimitMs;

        progress?.Report($"Judging the Reference Solution as a Submit, with a {Ms(verified.TimeLimitMs)} Time Limit");
        var submit = await RunAsync(verified, verified.ReferenceSolution, cases, expectLarge: true, verified.TimeLimitMs, RunMode.Submit, AnswerRules.None, cancellationToken);
        if (Unfinished(submit, RunMode.Submit, "referenceSolution") is { } submitStopped)
        {
            return Verification.Failed(submitStopped);
        }

        if (!submit.AllPassed)
        {
            var failure = submit.FirstFailure!;
            return Verification.Failed($"Judged as a Submit with the Time Limit of {Ms(verified.TimeLimitMs)}, the Reference Solution failed {cases[failure.Index].Label}: {Verdict(failure)}.");
        }

        // 2. The Alternative Solution: an independent cross-check of the expected outputs.
        if (DraftValidator.SameQuery(verified.AlternativeSolution, verified.ReferenceSolution))
        {
            return Verification.Failed("The Alternative Solution is the Reference Solution again. Write it a different way (e.g. a subquery instead of a join), so the two can cross-check each other.");
        }

        progress?.Report("Cross-checking with the Alternative Solution");
        var alternative = await RunAsync(verified, verified.AlternativeSolution!, cases, expectLarge: true, verified.TimeLimitMs, RunMode.Run, AnswerRules.None, cancellationToken);
        if (Unfinished(alternative, RunMode.Run, "alternativeSolution") is { } alternativeStopped)
        {
            return Verification.Failed(alternativeStopped);
        }

        foreach (var result in alternative.Cases.Where(c => c.IsFailure))
        {
            var label = cases[result.Index].Label;
            errors.Add(result.Verdict == CaseVerdict.WrongAnswer
                ? $"The Alternative Solution disagrees on {label}: {result.Message ?? "different rows."} It returned {Shorten(result.ActualDisplay)}, but the expected output is {Shorten(result.ExpectedDisplay)} (and the Reference Solution agrees with it). "
                    + $"Work this case out by hand: fix the expected output if it is wrong, otherwise fix the Alternative Solution. Input: {Shorten(result.InputDisplay)}"
                : $"The Alternative Solution failed {label}: {Verdict(result)}. It must be correct on every case.");
        }

        if (errors.Count > 0)
        {
            return Verification.Failed(Limit(errors));
        }

        // 3. Each Plausible Mistake must be caught by a hidden case.
        progress?.Report($"Checking that the hidden cases catch each of the {verified.PlausibleMistakes.Count} Plausible Mistakes");
        var uncaught = new List<PlausibleMistake>();
        for (var i = 0; i < verified.PlausibleMistakes.Count; i++)
        {
            var mistake = verified.PlausibleMistakes[i];
            var run = await RunAsync(verified, mistake.Query, cases, expectLarge: true, verified.TimeLimitMs, RunMode.Run, AnswerRules.None, cancellationToken);
            if (Unfinished(run, RunMode.Run, $"plausibleMistakes[{i}].query") is { } mistakeStopped)
            {
                errors.AddRange(run.Status == RunStatus.CompileError
                    ? [$"Plausible Mistake {i + 1} (“{Shorten(mistake.Description)}”) must be a query that runs and returns wrong rows, but it is refused:", .. mistakeStopped.Skip(1)]
                    : mistakeStopped);
                continue;
            }

            if (run.Cases.Any(c => c.IsFailure && UnknownNameErrors.Contains(c.Error?.Type ?? "")))
            {
                // A name the schema doesn't have is a query that can't run against these tables, not a mistake caught by
                // the data. Counting it would let a repair "catch" a mistake by renaming the column it reads.
                uncaught.Add(mistake);
                var failure = run.Cases.First(c => c.IsFailure && UnknownNameErrors.Contains(c.Error?.Type ?? ""));
                errors.Add(
                    $"Plausible Mistake {i + 1} (“{Shorten(mistake.Description)}”) refers to a name the schema doesn't have ({failure.Error!.Type}: {Shorten(failure.Error.Message)}). "
                    + "It must run against the tables and return wrong rows, so a hidden case catches it by its data.");
                continue;
            }

            if (!run.Cases.Any(c => c.IsHidden && c.IsFailure && c.Error?.Type != "InvalidTestData"))
            {
                uncaught.Add(mistake);
                errors.Add(
                    $"Plausible Mistake {i + 1} (“{Shorten(mistake.Description)}”) passes every hidden Test Case"
                    + (run.Cases.Any(c => c.IsFailure) ? " (it only fails a visible one)" : "")
                    + ". Add a hidden case that it gets wrong: one with the rows that expose this mistake.");
            }
        }

        return errors.Count > 0
            ? Verification.Failed(Limit(errors)) with { UncaughtMistakes = uncaught }
            : new Verification(verified, [], new VerificationSummary(cases.Count, 0, slowest, verified.TimeLimitMs, 0));
    }

    /// <summary>SQL Server's errors for a column, table or alias that doesn't exist, or a column name two tables share.</summary>
    private static readonly HashSet<string> UnknownNameErrors = new(StringComparer.Ordinal) { "Msg 207", "Msg 208", "Msg 209", "Msg 4104" };

    /// <summary>The broken Answer Rules a run was refused for, or an empty list.</summary>
    private static List<CompileDiagnostic> BrokenRules(RunResult result) =>
        result.Status == RunStatus.CompileError
            ? result.Diagnostics.Where(d => AnswerRuleCatalog.IsAnswerRuleDiagnostic(d.Id)).ToList()
            : [];

    /// <summary>Spec §7.3: 10× the Reference Solution's slowest case, rounded up to 100 ms, and at least 2 s.</summary>
    public static int TimeLimitFor(double slowestMs) =>
        Math.Max(MinTimeLimitMs, (int)Math.Ceiling(slowestMs * TimeLimitFactor / 100.0) * 100);

    private sealed record LabelledCase(TestCase TestCase, string Label);

    /// <summary>Visible cases, then hidden ones, each in order: the order Submit uses.</summary>
    private static List<LabelledCase> Labelled(Problem problem)
    {
        var visible = problem.TestCases.Where(t => !t.IsHidden).OrderBy(t => t.Order).Select((t, i) => new LabelledCase(t, $"Visible test case {i + 1}"));
        var hidden = problem.TestCases.Where(t => t.IsHidden && !t.IsLarge).OrderBy(t => t.Order).Select((t, i) => new LabelledCase(t, $"Hidden test case {i + 1}"));
        var large = problem.TestCases.Where(t => t.IsHidden && t.IsLarge).OrderBy(t => t.Order).Select((t, i) => new LabelledCase(t, $"Large test case {i + 1}"));

        // Large cases are hidden, so Submit orders them among the hidden ones by Order.
        var hiddenAll = hidden.Concat(large).OrderBy(c => c.TestCase.Order);
        return [.. visible, .. hiddenAll];
    }

    private Task<RunResult> RunAsync(
        Problem problem, string code, List<LabelledCase> cases, bool expectLarge, int timeLimitMs, RunMode mode, AnswerRules rules, CancellationToken cancellationToken)
    {
        var runCases = cases
            .Select(c => new RunCase(
                c.Label,
                c.TestCase.InputJson,
                c.TestCase.GeneratorCode,
                c.TestCase.IsLarge && !expectLarge ? null : c.TestCase.ExpectedJson,
                c.TestCase.IsHidden,
                IsCustom: false))
            .ToList();
        var request = RunRequest.For(problem, code, runCases, mode, timeLimitMs, rules);
        return runner.RunAsync(request, cancellationToken);
    }

    /// <summary>Why a run produced no per-case results to look at, or null if it did.</summary>
    private static string[]? Unfinished(RunResult result, RunMode mode, string field)
    {
        switch (result.Status)
        {
            case RunStatus.CompileError:
                return
                [
                    $"`{field}` doesn't compile:",
                    .. result.Diagnostics.Take(MaxListed).Select(d => $"  line {d.Line}, column {d.Column}: {d.Id} {d.Message}"),
                ];
            case RunStatus.InternalError:
                return [$"The judge couldn't run `{field}`: {result.InternalError}"];
            default:
                // Run mode always reports every case; anything else means the judge gave up part-way.
                return result.Cases.Count == 0 || (mode == RunMode.Run && result.Cases.Count != result.TotalCases)
                    ? [$"The judge stopped part-way through the cases for `{field}`. Try again."]
                    : null;
        }
    }

    private static string DescribeReferenceFailure(string label, CaseResult result) => result.Verdict switch
    {
        CaseVerdict.WrongAnswer =>
            $"{label}: the Reference Solution returned {Shorten(result.ActualDisplay)}, but the expected output is {Shorten(result.ExpectedDisplay)}. "
            + $"Input: {Shorten(result.InputDisplay)}. Work it out by hand: either the expected output or the solution is wrong.",
        _ when result.Error?.Type == "InvalidTestData" =>
            $"{label}: the input doesn't match the signature ({result.Error.Message}).",
        _ => $"{label}: the Reference Solution failed with {Verdict(result)}. Input: {Shorten(result.InputDisplay)}",
    };

    private static string DescribeLargeFailure(string label, CaseResult result) => result.Verdict switch
    {
        CaseVerdict.TimeLimitExceeded =>
            $"{label}: the Reference Solution didn't finish within {Ms(DraftValidator.VerificationTimeLimitMs)}. Make the generated input smaller or the solution faster.",
        _ when result.Error?.Type == "InvalidTestData" =>
            $"{label}: the generator failed. {result.Error.Message}",
        _ => $"{label}: the Reference Solution failed with {Verdict(result)}.",
    };

    private static string Verdict(CaseResult result)
    {
        var text = result.Verdict switch
        {
            CaseVerdict.WrongAnswer => $"a wrong answer ({Shorten(result.ActualDisplay)} instead of {Shorten(result.ExpectedDisplay)})",
            CaseVerdict.TimeLimitExceeded => "Time Limit Exceeded",
            CaseVerdict.MemoryLimitExceeded => "Memory Limit Exceeded",
            CaseVerdict.SequenceMisuse => $"Sequence Misuse ({result.Error?.Message ?? result.Message})"
                + (result.Error?.Line is { } misuseLine ? $" (line {misuseLine})" : "")
                + ". Check the case's limits, and that the solution reads its input the way the Problem asks",
            _ => result.Error is { } error
                ? $"{error.Type}: {error.Message}" + (error.Line is { } line ? $" (line {line})" : "")
                : result.Message ?? result.Verdict.ToString(),
        };
        return text;
    }

    private static List<string> Limit(List<string> errors) =>
        errors.Count <= MaxListed ? errors : [.. errors.Take(MaxListed), $"…and {errors.Count - MaxListed} more like these."];

    private static string Shorten(string? text)
    {
        var value = (text ?? "(none)").Replace('\n', ' ');
        return value.Length <= MaxShownChars ? value : string.Concat(value.AsSpan(0, MaxShownChars), "…");
    }

    private static string Ms(double ms) => ms.ToString("N0", CultureInfo.InvariantCulture) + " ms";
}
