using System.Text.Json;
using LeetCoach.Core.Judging;

namespace LeetCoach.Core.Problems;

/// <summary>Checks a Problem's data is complete and consistent before it is stored or run.</summary>
public static class ProblemValidator
{
    public const int MaxHints = 3;

    public const int MaxExpectedMinutes = 180;

    /// <summary>A Relational Problem's Plausible Mistakes (spec §13.2): enough to cover the Pattern's traps, few enough to review.</summary>
    public const int MinPlausibleMistakes = 2;

    public const int MaxPlausibleMistakes = 4;

    public const int MaxMistakeDescriptionLength = 300;

    /// <summary>Returns what is wrong with an Algorithms Problem, or an empty list when it is valid.</summary>
    public static IReadOnlyList<string> Validate(Problem problem) => Validate(problem, VerificationProfile.Algorithmic);

    /// <summary>
    /// Returns what is wrong with the Problem for its Problem Set's Verification Profile (spec §12.3), or an empty list
    /// when it is valid. Only the data is checked here; running the solutions is the verifier's job.
    /// </summary>
    public static IReadOnlyList<string> Validate(Problem problem, VerificationProfile profile)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var errors = new List<string>();
        ValidateForProfile(errors, problem, profile);
        Require(errors, !string.IsNullOrWhiteSpace(problem.Slug), "The slug is missing.");
        Require(errors, !string.IsNullOrWhiteSpace(problem.Title), "The title is missing.");
        Require(errors, !string.IsNullOrWhiteSpace(problem.StatementMarkdown), "The statement is missing.");
        Require(errors, !string.IsNullOrWhiteSpace(problem.ReferenceSolution), "The Reference Solution is missing.");
        Require(errors, problem.ExpectedMinutes is >= 1 and <= MaxExpectedMinutes, $"The Expected Time must be between 1 and {MaxExpectedMinutes} minutes.");
        Require(errors, problem.TimeLimitMs is >= 100 and <= 60_000, "The Time Limit must be between 100 ms and 60 s.");
        Require(errors, problem.Patterns.Count > 0, "The problem must be linked to at least one Pattern.");
        Require(errors, problem.Hints.Count <= MaxHints, $"A problem has at most {MaxHints} Hints.");
        Require(errors, problem.TestCases.Any(t => !t.IsHidden), "The problem needs at least one visible Test Case.");
        Require(errors, problem.TestCases.Any(t => t.IsHidden), "The problem needs at least one hidden Test Case.");
        Require(
            errors,
            problem.Comparison != ComparisonMode.Checker || !string.IsNullOrWhiteSpace(problem.CheckerCode),
            "Checker comparison needs CheckerCode.");

        if (profile == VerificationProfile.Relational)
        {
            ValidateSql(errors, problem);
            return errors;
        }

        Require(errors, problem.Schema is null, "A schema is only for SQL problems.");
        Require(errors, problem.AlternativeSolution is null, "An Alternative Solution is only for SQL problems.");
        Require(errors, problem.PlausibleMistakes.Count == 0, "Plausible Mistakes are only for SQL problems.");

        var provided = ProvidedTypes.Parse(problem.ProvidedTypes);
        errors.AddRange(provided.Errors);
        errors.AddRange(problem.Signature.Validate(provided.Names));

        foreach (var testCase in problem.TestCases.OrderBy(t => t.Order))
        {
            var label = $"Test Case {testCase.Order}";
            var hasInput = testCase.InputJson is not null;
            var hasGenerator = !string.IsNullOrWhiteSpace(testCase.GeneratorCode);
            if (hasInput == hasGenerator)
            {
                errors.Add($"{label} must have exactly one of an input or a generator.");
            }

            if (hasGenerator && !testCase.IsHidden)
            {
                errors.Add($"{label} is generated, so it must be hidden.");
            }

            if (hasInput)
            {
                ValidateInput(errors, label, testCase.InputJson!, problem.Signature);
            }

            if (!IsJson(testCase.ExpectedJson))
            {
                errors.Add($"{label}'s expected output isn't valid JSON.");
            }
        }

        return errors;
    }

    private static void ValidateForProfile(List<string> errors, Problem problem, VerificationProfile profile)
    {
        switch (profile)
        {
            case VerificationProfile.Algorithmic:
                Require(errors, problem.AnswerRules == AnswerRules.None, "Answer Rules are only for Fluency problems.");
                Require(errors, string.IsNullOrWhiteSpace(problem.PlainSolution), "A Plain Solution is only for Fluency problems.");
                break;

            case VerificationProfile.Fluency:
                // ADR 0008: no large cases and no Brute Force; Answer Rules and a Plain Solution instead.
                Require(errors, problem.AnswerRules.KnownOnly() != AnswerRules.None, "A Fluency problem needs at least one Answer Rule.");
                Require(errors, problem.AnswerRules.KnownOnly() == problem.AnswerRules, "The problem has an Answer Rule this version doesn't know.");
                Require(errors, !AnswerRuleCatalog.AreContradictory(problem.AnswerRules), "Query syntax and Method syntax can't both be required.");
                Require(errors, !string.IsNullOrWhiteSpace(problem.PlainSolution), "A Fluency problem needs a Plain Solution.");
                Require(errors, string.IsNullOrWhiteSpace(problem.BruteForceSolution), "A Fluency problem has no Brute Force; its Plain Solution cross-checks it.");
                Require(errors, problem.TestCases.All(t => !t.IsLarge && t.GeneratorCode is null), "A Fluency problem has no large or generated Test Cases.");
                break;

            case VerificationProfile.Relational:
                // ADR 0010: an Alternative Solution and Plausible Mistakes; none of the other profiles' evidence.
                Require(errors, problem.AnswerRules == AnswerRules.None, "A SQL problem has no Answer Rules.");
                Require(errors, string.IsNullOrWhiteSpace(problem.PlainSolution), "A SQL problem has no Plain Solution; its Alternative Solution cross-checks it.");
                Require(errors, string.IsNullOrWhiteSpace(problem.BruteForceSolution), "A SQL problem has no Brute Force; its Alternative Solution cross-checks it.");
                Require(errors, string.IsNullOrWhiteSpace(problem.ProvidedTypes), "A SQL problem has no Provided Types; its schema declares its tables.");
                Require(errors, problem.TestCases.All(t => !t.IsLarge && t.GeneratorCode is null), "A SQL problem has no large or generated Test Cases.");
                Require(errors, !string.IsNullOrWhiteSpace(problem.AlternativeSolution), "A SQL problem needs an Alternative Solution: a second correct query, written a different way.");
                Require(
                    errors,
                    problem.PlausibleMistakes.Count is >= MinPlausibleMistakes and <= MaxPlausibleMistakes,
                    $"A SQL problem needs {MinPlausibleMistakes}–{MaxPlausibleMistakes} Plausible Mistakes; it has {problem.PlausibleMistakes.Count}.");
                for (var i = 0; i < problem.PlausibleMistakes.Count; i++)
                {
                    var mistake = problem.PlausibleMistakes[i];
                    Require(errors, !string.IsNullOrWhiteSpace(mistake?.Query), $"Plausible Mistake {i + 1} has no query.");
                    Require(errors, !string.IsNullOrWhiteSpace(mistake?.Description), $"Plausible Mistake {i + 1} doesn't say what is wrong with it.");
                    Require(errors, (mistake?.Description?.Length ?? 0) <= MaxMistakeDescriptionLength, $"Plausible Mistake {i + 1}'s description is longer than {MaxMistakeDescriptionLength} characters.");
                }

                Require(
                    errors,
                    problem.Comparison is ComparisonMode.Unordered or ComparisonMode.Exact,
                    "A SQL problem compares rows in any order (Unordered) or in order (Exact).");
                break;

            default:
                errors.Add($"Unknown Verification Profile {profile}.");
                break;
        }
    }

    /// <summary>
    /// A SQL Problem's schema and Test Cases (spec §13.4): the schema parses, every input gives exactly the schema's tables
    /// and columns with values that fit, and every expected output is a result set with the same columns throughout.
    /// </summary>
    private static void ValidateSql(List<string> errors, Problem problem)
    {
        Require(errors, problem.Signature == ProblemSignature.SqlQuery, "A SQL problem has no method signature.");
        var schema = SqlSchema.Parse(problem.Schema);
        errors.AddRange(schema.Errors.Select(e => $"Schema: {e}"));
        if (!schema.IsValid)
        {
            return;
        }

        HashSet<string>? columns = null;
        foreach (var testCase in problem.TestCases.OrderBy(t => t.Order))
        {
            var label = $"Test Case {testCase.Order}";
            if (testCase.InputJson is null)
            {
                errors.Add($"{label} has no input.");
            }
            else
            {
                errors.AddRange(SqlTestData.Parse(schema, testCase.InputJson).Errors.Select(e => $"{label}: {e}"));
            }

            var expectedErrors = ResultSetComparer.ValidateExpected(testCase.ExpectedJson);
            errors.AddRange(expectedErrors.Select(e => $"{label}: {e}"));
            if (expectedErrors.Count == 0 && ResultSetComparer.Read(testCase.ExpectedJson) is { Rows.Count: > 0 } expected)
            {
                var names = expected.Columns.ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (columns is null)
                {
                    columns = names;
                }
                else if (!columns.SetEquals(names))
                {
                    errors.Add($"{label}: the expected columns ({string.Join(", ", expected.Columns)}) differ from the other Test Cases' ({string.Join(", ", columns)}).");
                }
            }
        }

        Require(errors, columns is not null, "At least one Test Case must expect some rows, so the expected columns are known.");
    }

    private static void ValidateInput(List<string> errors, string label, string inputJson, ProblemSignature signature)
    {
        var parameterCount = signature.Parameters.Count;
        try
        {
            using var document = JsonDocument.Parse(inputJson);
            if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() != parameterCount)
            {
                errors.Add($"{label}'s input must be a JSON array of {parameterCount} argument(s).");
                return;
            }

            // Sequence objects (spec §12.5) are checked here, so a mistake is explained when the Problem is stored rather
            // than as broken test data when it runs. Their elements are converted, and checked, by the harness.
            var returnsSequence = SequenceInputs.IsSequenceType(signature.ReturnType);
            var i = 0;
            foreach (var value in document.RootElement.EnumerateArray())
            {
                var parameter = signature.Parameters[i++];
                if (SequenceInputs.IsSequenceObject(parameter.Type, value))
                {
                    errors.AddRange(SequenceInputs.Validate(value, returnsSequence).Select(e => $"{label}, '{parameter.Name}': {e}"));
                }
            }
        }
        catch (JsonException)
        {
            errors.Add($"{label}'s input isn't valid JSON.");
        }
    }

    private static bool IsJson(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static void Require(List<string> errors, bool condition, string message)
    {
        if (!condition)
        {
            errors.Add(message);
        }
    }
}
