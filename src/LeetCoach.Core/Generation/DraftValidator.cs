using System.Text.Json;
using LeetCoach.Core.Common;
using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Generation;

/// <summary>
/// Spec §8.2, step 2: checks a generated draft's shape and turns it into a Draft <see cref="Problem"/>.
/// Mistakes the model should fix are returned as errors, phrased for the repair prompt; harmless slips (a taken
/// slug, an Expected Time out of range, an unknown extra Pattern) are corrected quietly instead of costing a repair.
/// What a draft must contain depends on the request's Verification Profile (spec §12.3, §12.7): an Algorithmic draft
/// has large-case generators and a Brute Force; a Fluency draft has Answer Rules, a Plain Solution and, when its
/// signature needs them, Provided Types.
/// </summary>
public static class DraftValidator
{
    public const int MinVisibleCases = 2;
    public const int MaxVisibleCases = 3;
    public const int MinHiddenCases = 6;
    public const int MaxHiddenCases = 12;
    public const int MinLargeCases = 1;
    public const int MaxLargeCases = 2;
    public const int MinHints = 2;
    public const int MaxTitleLength = 80;
    public const int MaxStatementLength = 12_000;
    public const int MaxCodeLength = 20_000;
    public const int MaxCaseJsonLength = 4_000;
    public const int MaxLinkedPatterns = 3;

    /// <summary>The Expected Times a draft may set for itself; anything else falls back to its Problem Set's default.</summary>
    public const int MinAlgorithmicMinutes = 5;
    public const int MinFluencyMinutes = 2;
    public const int MaxFluencyMinutes = 60;

    /// <summary>The Time Limit used while verifying, before the Reference Solution's own timings set the real one.</summary>
    public const int VerificationTimeLimitMs = 10_000;

    /// <summary>Stands in for a large case's expected output until verification computes it.</summary>
    public const string PendingExpectedJson = "null";

    public sealed record Conversion(Problem? Problem, IReadOnlyList<string> Errors);

    /// <param name="draft">What the generator returned.</param>
    /// <param name="request">What was asked for: the Pattern always comes first, and the difficulty is the one requested.</param>
    /// <param name="patterns">Every Pattern, including merged ones, to resolve the draft's Pattern slugs.</param>
    /// <param name="takenSlugs">Slugs already used by Problems of any status.</param>
    public static Conversion ToProblem(
        ProblemDraft draft, GenerationRequest request, IReadOnlyList<Pattern> patterns, IReadOnlySet<string> takenSlugs, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(request);
        var profile = request.Profile;
        var fluency = profile == VerificationProfile.Fluency;
        var errors = new List<string>();

        var title = Clean(draft.Title);
        Require(errors, title.Length > 0, "`title` is empty.");
        Require(errors, title.Length <= MaxTitleLength, $"`title` is longer than {MaxTitleLength} characters.");

        var statement = Clean(draft.StatementMarkdown);
        Require(errors, statement.Length > 0, "`statementMarkdown` is empty.");
        Require(errors, statement.Length <= MaxStatementLength, $"`statementMarkdown` is longer than {MaxStatementLength} characters.");

        if (draft.Signature is not { } signature)
        {
            errors.Add("`signature` is missing.");
            return new Conversion(null, errors);
        }

        // Provided Types come first: the signature may name them (spec §12.4). An Algorithmic draft has none.
        var providedTypes = fluency && !string.IsNullOrWhiteSpace(draft.ProvidedTypes) ? Clean(draft.ProvidedTypes) : null;
        var provided = ProvidedTypes.Parse(providedTypes);
        errors.AddRange(provided.Errors.Select(e => $"`providedTypes`: {e}"));

        signature = Normalise(signature);
        errors.AddRange(signature.Validate(provided.Names).Select(e => $"`signature`: {e}"));
        var parameterCount = signature.Parameters.Count;

        var comparison = Enum.IsDefined(draft.Comparison) ? draft.Comparison : ComparisonMode.Exact;
        var checker = string.IsNullOrWhiteSpace(draft.CheckerCode) ? null : Clean(draft.CheckerCode);
        if (comparison == ComparisonMode.Checker)
        {
            Require(errors, checker is not null, "`comparison` is Checker, so `checkerCode` must define `public static class Checker` with `public static bool Check(JsonElement input, JsonElement expected, JsonElement actual)`.");
            Require(errors, checker is null || checker.Contains("class Checker", StringComparison.Ordinal), "`checkerCode` must define `public static class Checker`.");
        }
        else
        {
            // A checker only runs in Checker mode; keeping one elsewhere would just confuse a reviewer.
            checker = null;
        }

        CheckCount(errors, "visibleTestCases", draft.VisibleTestCases.Count, MinVisibleCases, MaxVisibleCases);
        CheckCount(errors, "hiddenTestCases", draft.HiddenTestCases.Count, MinHiddenCases, MaxHiddenCases);
        if (!fluency)
        {
            CheckCount(errors, "largeTestCaseGenerators", draft.LargeTestCaseGenerators.Count, MinLargeCases, MaxLargeCases);
        }

        CheckCount(errors, "hints", draft.Hints.Count, MinHints, ProblemValidator.MaxHints);

        var testCases = new List<TestCase>();
        var seenInputs = new Dictionary<string, string>(StringComparer.Ordinal);
        AddSmallCases(errors, testCases, seenInputs, draft.VisibleTestCases, "Visible test case", hidden: false, parameterCount);
        AddSmallCases(errors, testCases, seenInputs, draft.HiddenTestCases, "Hidden test case", hidden: true, parameterCount);

        // A Fluency Problem has no large cases (ADR 0008) and its schema has no field for them, so any that turn up are dropped.
        IReadOnlyList<string> generators = fluency ? [] : draft.LargeTestCaseGenerators;
        foreach (var (generator, index) in generators.Select((g, i) => (g, i)))
        {
            var label = $"Large test case generator {index + 1}";
            var code = Clean(generator);
            if (code.Length == 0 || !code.Contains("return", StringComparison.Ordinal))
            {
                errors.Add($"{label} must be a method body that ends with `return [arg1, arg2, …];`.");
                continue;
            }

            Require(errors, code.Length <= MaxCodeLength, $"{label} is longer than {MaxCodeLength} characters.");
            testCases.Add(new TestCase
            {
                Order = testCases.Count + 1,
                GeneratorCode = code,
                ExpectedJson = PendingExpectedJson,
                IsHidden = true,
                IsLarge = true,
            });
        }

        var hints = draft.Hints.Select(Clean).ToList();
        Require(errors, hints.All(h => h.Length > 0), "Every hint must have text.");

        var reference = Clean(draft.ReferenceSolution);
        CheckSolution(errors, "referenceSolution", reference);
        string? bruteForce = null;
        string? plain = null;
        var rules = AnswerRules.None;
        if (fluency)
        {
            plain = Clean(draft.PlainSolution);
            CheckSolution(errors, "plainSolution", plain);
            Require(errors, reference.Length == 0 || reference != plain, "`plainSolution` must be a different solution from `referenceSolution`: the obvious one, written without regard to the Answer Rules (e.g. with loops).");
            rules = ReadAnswerRules(errors, draft.AnswerRules);
        }
        else
        {
            bruteForce = Clean(draft.BruteForceSolution);
            CheckSolution(errors, "bruteForceSolution", bruteForce);
            Require(errors, reference.Length == 0 || reference != bruteForce, "`bruteForceSolution` must be a different, slower approach than `referenceSolution`.");
        }

        if (errors.Count > 0)
        {
            return new Conversion(null, errors);
        }

        var (minMinutes, maxMinutes) = fluency ? (MinFluencyMinutes, MaxFluencyMinutes) : (MinAlgorithmicMinutes, ProblemValidator.MaxExpectedMinutes);

        var problem = new Problem
        {
            Slug = Slugs.Unique(Slugs.From(string.IsNullOrWhiteSpace(draft.Slug) ? title : draft.Slug, "problem"), takenSlugs),
            Title = title,
            Difficulty = request.Difficulty,
            ExpectedMinutes = draft.ExpectedMinutes >= minMinutes && draft.ExpectedMinutes <= maxMinutes
                ? draft.ExpectedMinutes
                : request.ProblemSet?.DefaultExpectedMinutes(request.Difficulty) ?? Problem.DefaultExpectedMinutes(request.Difficulty),
            StatementMarkdown = statement,
            Signature = signature,
            Comparison = comparison,
            CheckerCode = checker,
            ReferenceSolution = reference,
            BruteForceSolution = bruteForce,
            AnswerRules = rules,
            PlainSolution = plain,
            ProvidedTypes = providedTypes,
            TimeLimitMs = VerificationTimeLimitMs,

            // A LINQ Problem is about operators, not a known algorithm problem, so a link would mislead (spec §12.7).
            SimilarLeetCodeUrl = fluency ? null : SafeLeetCodeUrl(draft.SimilarLeetCodeUrl),
            Status = ProblemStatus.Draft,
            Source = ProblemSource.Generated,
            CreatedAt = now,
            Patterns = LinkedPatterns(draft.PatternSlugs, request.Pattern, patterns)
                .Select((id, position) => new ProblemPattern { PatternId = id, Position = position })
                .ToList(),
            TestCases = testCases,
            Hints = hints.Select((text, i) => new Hint { Order = i + 1, Text = text }).ToList(),
        };

        var remaining = ProblemValidator.Validate(problem, profile);
        return remaining.Count == 0 ? new Conversion(problem, []) : new Conversion(null, remaining);
    }

    /// <summary>
    /// The Answer Rules named in a Fluency draft (spec §12.6). An unknown name is an error rather than ignored, since the
    /// model meant some constraint by it; so are no rules at all and a contradictory pair.
    /// </summary>
    public static AnswerRules ReadAnswerRules(List<string> errors, IReadOnlyList<string>? names)
    {
        ArgumentNullException.ThrowIfNull(errors);
        var rules = AnswerRules.None;
        var unknown = false;
        var known = string.Join(", ", AnswerRuleCatalog.All.Select(r => r.Rule));
        foreach (var name in names ?? [])
        {
            var trimmed = name?.Trim() ?? "";
            var match = AnswerRuleCatalog.All.FirstOrDefault(r => string.Equals(r.Rule.ToString(), trimmed, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                unknown = true;
                errors.Add($"`answerRules`: “{trimmed}” isn't an Answer Rule. Choose from {known}.");
            }
            else
            {
                rules |= match.Rule;
            }
        }

        if (rules == AnswerRules.None && !unknown)
        {
            errors.Add($"`answerRules` is empty. A LINQ problem needs at least one ({known}), so it can't be solved without the operators it is about; `NoLoops` is the usual choice.");
        }

        if (AnswerRuleCatalog.AreContradictory(rules))
        {
            errors.Add("`answerRules` asks for both QuerySyntax and MethodSyntax, which no answer can satisfy. Keep at most one of them.");
        }

        return rules;
    }

    /// <summary>
    /// Only a link to a LeetCode problem page is kept; anything else (another site, a made-up scheme) is dropped,
    /// since the link is shown to the user as-is.
    /// </summary>
    public static string? SafeLeetCodeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.Host is not ("leetcode.com" or "www.leetcode.com")
            || !uri.AbsolutePath.StartsWith("/problems/", StringComparison.Ordinal))
        {
            return null;
        }

        return uri.GetLeftPart(UriPartial.Path);
    }

    /// <summary>
    /// Trimmed text with <c>\n</c> line endings. The Catalogue file stores multi-line text as lines, so a stray
    /// <c>\r\n</c> would come back changed after an export and import.
    /// </summary>
    public static string Clean(string? text) =>
        (text ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();

    /// <summary>Type names without stray spaces (<c>IList&lt; int &gt;</c>), as the compiler and the harness expect them.</summary>
    private static ProblemSignature Normalise(ProblemSignature signature) => signature with
    {
        MethodName = (signature.MethodName ?? "").Trim(),
        ReturnType = Compact(signature.ReturnType),
        Parameters = (signature.Parameters ?? []).Select(p => new SignatureParameter((p.Name ?? "").Trim(), Compact(p.Type))).ToList(),
    };

    private static string Compact(string? type) =>
        (type ?? "").Replace(" ", "", StringComparison.Ordinal);

    /// <summary>The requested Pattern first, then the draft's other known Patterns, without duplicates.</summary>
    private static List<int> LinkedPatterns(IReadOnlyList<string> slugs, Pattern requested, IReadOnlyList<Pattern> patterns)
    {
        var resolve = Planning.Planner.PatternResolver(patterns);
        var bySlug = patterns.ToDictionary(p => p.Slug, StringComparer.OrdinalIgnoreCase);
        var linked = new List<int> { resolve(requested.Id) };
        foreach (var slug in slugs)
        {
            if (linked.Count < MaxLinkedPatterns && slug is not null && bySlug.TryGetValue(slug.Trim(), out var pattern) && !linked.Contains(resolve(pattern.Id)))
            {
                linked.Add(resolve(pattern.Id));
            }
        }

        return linked;
    }

    private static void AddSmallCases(
        List<string> errors,
        List<TestCase> testCases,
        Dictionary<string, string> seenInputs,
        IReadOnlyList<DraftTestCase> cases,
        string kind,
        bool hidden,
        int parameterCount)
    {
        foreach (var (testCase, index) in cases.Select((c, i) => (c, i)))
        {
            var label = $"{kind} {index + 1}";
            var input = CompactJson(testCase?.Input, out var inputError);
            var expected = CompactJson(testCase?.Expected, out var expectedError);
            if (input is null)
            {
                errors.Add($"{label}: `input` isn't valid JSON ({inputError}).");
            }
            else if (!IsArgumentList(input, parameterCount))
            {
                errors.Add($"{label}: `input` must be a JSON array with exactly {parameterCount} element(s), one per parameter.");
            }
            else if (input.Length > MaxCaseJsonLength)
            {
                errors.Add($"{label}: `input` is too long for a small case ({input.Length} characters); move big inputs to a generator.");
            }
            else if (seenInputs.TryGetValue(input, out var duplicate))
            {
                errors.Add($"{label} has the same input as {duplicate}; every small case should test something different.");
            }
            else
            {
                seenInputs[input] = label;
            }

            if (expected is null)
            {
                errors.Add($"{label}: `expected` isn't valid JSON ({expectedError}).");
            }

            if (input is not null && expected is not null)
            {
                testCases.Add(new TestCase { Order = testCases.Count + 1, InputJson = input, ExpectedJson = expected, IsHidden = hidden });
            }
        }
    }

    private static void CheckSolution(List<string> errors, string field, string code)
    {
        if (code.Length == 0)
        {
            errors.Add($"`{field}` is empty.");
            return;
        }

        Require(errors, code.Contains("class Solution", StringComparison.Ordinal), $"`{field}` must define `public class Solution`.");
        Require(errors, code.Length <= MaxCodeLength, $"`{field}` is longer than {MaxCodeLength} characters.");
    }

    private static void CheckCount(List<string> errors, string field, int count, int min, int max) =>
        Require(errors, count >= min && count <= max, $"`{field}` has {count} item(s); it needs between {min} and {max}.");

    /// <summary>Compact JSON text, or null with the parser's complaint when the text isn't JSON.</summary>
    private static string? CompactJson(string? text, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "it's empty";
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return JsonSerializer.Serialize(document.RootElement);
        }
        catch (JsonException ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private static bool IsArgumentList(string json, int parameterCount)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Array && document.RootElement.GetArrayLength() == parameterCount;
    }

    private static void Require(List<string> errors, bool condition, string message)
    {
        if (!condition)
        {
            errors.Add(message);
        }
    }
}
