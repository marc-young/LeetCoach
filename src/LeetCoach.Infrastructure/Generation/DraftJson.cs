using System.Text.Json;
using System.Text.Json.Serialization;
using LeetCoach.Core.Generation;
using LeetCoach.Core.Problems;

namespace LeetCoach.Infrastructure.Generation;

/// <summary>
/// Reads the model's reply (JSON matching <see cref="GenerationPrompt.SchemaJson"/> or <see cref="GenerationPrompt.FluencySchemaJson"/>)
/// into a <see cref="ProblemDraft"/>. One reader serves both: a field the profile's schema doesn't have is simply absent.
/// Missing or null fields become empty values for <see cref="DraftValidator"/> to report, so a sloppy reply is
/// repaired rather than crashing the pipeline.
/// </summary>
internal static class DraftJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public static (ProblemDraft? Draft, string? Error) Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (null, "The reply was empty.");
        }

        Reply? reply;
        try
        {
            reply = JsonSerializer.Deserialize<Reply>(Unfence(text), Options);
        }
        catch (JsonException ex)
        {
            return (null, $"The reply isn't a valid JSON draft: {ex.Message}");
        }

        if (reply is null)
        {
            return (null, "The reply was JSON null rather than a draft.");
        }

        return (new ProblemDraft
        {
            Title = reply.Title ?? "",
            Slug = reply.Slug ?? "",
            Difficulty = Enum.TryParse<Difficulty>(reply.Difficulty, ignoreCase: true, out var difficulty) ? difficulty : Difficulty.Medium,
            ExpectedMinutes = reply.ExpectedMinutes ?? 0,
            StatementMarkdown = reply.StatementMarkdown ?? "",
            Signature = reply.Signature is { } signature
                ? new ProblemSignature
                {
                    MethodName = signature.MethodName ?? "",
                    ReturnType = signature.ReturnType ?? "",
                    Parameters = (signature.Parameters ?? []).Where(p => p is not null).Select(p => new SignatureParameter(p!.Name ?? "", p.Type ?? "")).ToList(),
                    OutputParameterIndex = signature.OutputParameterIndex,
                }
                : null,
            Comparison = Enum.TryParse<ComparisonMode>(reply.Comparison, ignoreCase: true, out var comparison) ? comparison : ComparisonMode.Exact,
            CheckerCode = reply.CheckerCode,
            VisibleTestCases = Cases(reply.VisibleTestCases),
            HiddenTestCases = Cases(reply.HiddenTestCases),
            LargeTestCaseGenerators = (reply.LargeTestCaseGenerators ?? []).Select(g => g ?? "").ToList(),
            Hints = (reply.Hints ?? []).Select(h => h ?? "").ToList(),
            ReferenceSolution = reply.ReferenceSolution ?? "",
            BruteForceSolution = reply.BruteForceSolution ?? "",
            SimilarLeetCodeUrl = reply.SimilarLeetCodeUrl,
            ProvidedTypes = reply.ProvidedTypes,
            AnswerRules = (reply.AnswerRules ?? []).Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r!).ToList(),
            PlainSolution = reply.PlainSolution ?? "",
            Schema = reply.Schema,
            AlternativeSolution = reply.AlternativeSolution ?? "",
            // A null or malformed entry becomes empty strings, which the validator reports (spec §13.7).
            PlausibleMistakes = (reply.PlausibleMistakes ?? []).Select(Mistake).ToList(),
            PatternSlugs = (reply.PatternSlugs ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).ToList(),
        }, null);
    }

    /// <summary>An entry that isn't an object, or lacks a field, keeps what it has and leaves the rest empty, for the validator to report.</summary>
    private static PlausibleMistake Mistake(JsonElement entry) =>
        entry.ValueKind == JsonValueKind.Object ? new PlausibleMistake(Field(entry, "query"), Field(entry, "description")) : new PlausibleMistake("", "");

    private static string Field(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static List<DraftTestCase> Cases(List<ReplyTestCase?>? cases) =>
        (cases ?? []).Select(c => new DraftTestCase(Text(c?.Input), Text(c?.Expected))).ToList();

    /// <summary>
    /// The schema asks for JSON text in a string, but a model may still write the value itself (<c>"input": [1, 2]</c>).
    /// Either way, this returns the JSON text.
    /// </summary>
    private static string Text(JsonElement? element) => element switch
    {
        null => "",
        { ValueKind: JsonValueKind.String } value => value.GetString() ?? "",
        { ValueKind: JsonValueKind.Undefined } => "",
        { } value => value.GetRawText(),
    };

    /// <summary>Structured outputs return bare JSON, but a reply wrapped in a Markdown code fence is still accepted.</summary>
    private static string Unfence(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var start = trimmed.IndexOf('\n', StringComparison.Ordinal);
        var end = trimmed.LastIndexOf("```", StringComparison.Ordinal);
        return start >= 0 && end > start ? trimmed[(start + 1)..end].Trim() : trimmed;
    }

    private sealed class Reply
    {
        public string? Title { get; set; }

        public string? Slug { get; set; }

        public string? Difficulty { get; set; }

        public int? ExpectedMinutes { get; set; }

        public string? StatementMarkdown { get; set; }

        public ReplySignature? Signature { get; set; }

        public string? Comparison { get; set; }

        public string? CheckerCode { get; set; }

        public List<ReplyTestCase?>? VisibleTestCases { get; set; }

        public List<ReplyTestCase?>? HiddenTestCases { get; set; }

        public List<string?>? LargeTestCaseGenerators { get; set; }

        public List<string?>? Hints { get; set; }

        public string? ReferenceSolution { get; set; }

        public string? BruteForceSolution { get; set; }

        public string? SimilarLeetCodeUrl { get; set; }

        public string? ProvidedTypes { get; set; }

        public List<string?>? AnswerRules { get; set; }

        public string? PlainSolution { get; set; }

        public string? Schema { get; set; }

        public string? AlternativeSolution { get; set; }

        public List<JsonElement>? PlausibleMistakes { get; set; }

        public List<string?>? PatternSlugs { get; set; }
    }

    private sealed class ReplySignature
    {
        public string? MethodName { get; set; }

        public string? ReturnType { get; set; }

        public List<ReplyParameter?>? Parameters { get; set; }

        public int? OutputParameterIndex { get; set; }
    }

    private sealed class ReplyParameter
    {
        public string? Name { get; set; }

        public string? Type { get; set; }
    }

    private sealed class ReplyTestCase
    {
        public JsonElement? Input { get; set; }

        public JsonElement? Expected { get; set; }
    }
}
