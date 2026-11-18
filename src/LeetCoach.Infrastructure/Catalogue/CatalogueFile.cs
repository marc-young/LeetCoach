using System.Text.Json;
using System.Text.Json.Serialization;
using LeetCoach.Core.Problems;

namespace LeetCoach.Infrastructure.Catalogue;

/// <summary>The shape of <c>data/catalogue.json</c> (spec §8.4).</summary>
internal sealed class CatalogueFile
{
    /// <summary>Left out of older files, whose Patterns all belong to Algorithms (spec §12.8).</summary>
    public List<CatalogueProblemSet> ProblemSets { get; set; } = [];

    public List<CataloguePattern> Patterns { get; set; } = [];

    public List<CatalogueProblem> Problems { get; set; } = [];

    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(), new MultilineTextConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };
}

/// <summary>
/// A Problem Set's identity and verification rules (spec §12.8). The planning settings aren't part of the Catalogue: they
/// are the user's, and a Problem Set new to the database starts inactive with one Problem a day (spec §12.2).
/// </summary>
internal sealed class CatalogueProblemSet
{
    public string Slug { get; set; } = "";

    public string Name { get; set; } = "";

    public string Description { get; set; } = "";

    public int Order { get; set; }

    public VerificationProfile Verification { get; set; }

    /// <summary>The default Expected Time at each difficulty, for Problems that leave theirs out.</summary>
    public int EasyMinutes { get; set; } = 15;

    public int MediumMinutes { get; set; } = 25;

    public int HardMinutes { get; set; } = 40;
}

internal sealed class CataloguePattern
{
    public string Slug { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>The Problem Set's slug; left out for Algorithms.</summary>
    public string? ProblemSet { get; set; }

    public string Description { get; set; } = "";

    public int TeachingOrder { get; set; }
}

internal sealed class CatalogueProblem
{
    public string Slug { get; set; } = "";

    public string Title { get; set; } = "";

    public Difficulty Difficulty { get; set; }

    /// <summary>The Expected Time in minutes; defaults from <see cref="Difficulty"/> when omitted.</summary>
    public int? ExpectedMinutes { get; set; }

    /// <summary>Pattern slugs; the first is the Problem's default Target Pattern.</summary>
    public List<string> Patterns { get; set; } = [];

    public MultilineText Statement { get; set; } = new("");

    /// <summary>The positional records the signature uses (spec §12.4), as C# source.</summary>
    public MultilineText? ProvidedTypes { get; set; }

    /// <summary>Left out for a SQL Problem, which has a <see cref="Schema"/> instead (spec §13.8).</summary>
    public ProblemSignature? Signature { get; set; }

    /// <summary>For a SQL Problem: its <c>CREATE TABLE</c> statements (spec §13.4).</summary>
    public MultilineText? Schema { get; set; }

    public ComparisonMode Comparison { get; set; }

    public MultilineText? CheckerCode { get; set; }

    public MultilineText ReferenceSolution { get; set; } = new("");

    /// <summary>A slower, independent solution that verification cross-checks the Test Cases with (spec §8.2).</summary>
    public MultilineText? BruteForceSolution { get; set; }

    /// <summary>For a Fluency Problem: the names of its Answer Rules (spec §12.6), e.g. <c>["NoLoops"]</c>.</summary>
    public List<string> AnswerRules { get; set; } = [];

    /// <summary>For a Fluency Problem: a solution that ignores the Answer Rules and must break one (spec §12.3).</summary>
    public MultilineText? PlainSolution { get; set; }

    /// <summary>For a SQL Problem: a second correct query, written another way (spec §13.2).</summary>
    public MultilineText? AlternativeSolution { get; set; }

    /// <summary>For a SQL Problem: realistic wrong queries that the hidden cases must catch (spec §13.2).</summary>
    public List<CataloguePlausibleMistake> PlausibleMistakes { get; set; } = [];

    public int TimeLimitMs { get; set; } = 2000;

    public string? SimilarLeetCodeUrl { get; set; }

    public List<string> Hints { get; set; } = [];

    public List<CatalogueTestCase> TestCases { get; set; } = [];
}

internal sealed class CataloguePlausibleMistake
{
    public MultilineText Query { get; set; } = new("");

    /// <summary>What is wrong with the query, e.g. "an inner join drops the customers with no orders".</summary>
    public string Description { get; set; } = "";
}

internal sealed class CatalogueTestCase
{
    /// <summary>
    /// A JSON array with one value per parameter, or for a SQL Problem an object with one array of rows per table; omitted
    /// when <see cref="Generator"/> is set.
    /// </summary>
    public JsonElement? Input { get; set; }

    public JsonElement Expected { get; set; }

    public bool Hidden { get; set; }

    public bool Large { get; set; }

    public MultilineText? Generator { get; set; }
}

/// <summary>Text that the Catalogue file may write either as one string or as an array of lines, for readable diffs.</summary>
[JsonConverter(typeof(MultilineTextConverter))]
internal sealed record MultilineText(string Value)
{
    public override string ToString() => Value;
}

internal sealed class MultilineTextConverter : JsonConverter<MultilineText>
{
    public override MultilineText Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return new MultilineText(reader.GetString() ?? "");
        }

        if (reader.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException("Expected a string or an array of lines.");
        }

        var lines = new List<string>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            lines.Add(reader.TokenType == JsonTokenType.String
                ? reader.GetString() ?? ""
                : throw new JsonException("Every line must be a string."));
        }

        return new MultilineText(string.Join('\n', lines));
    }

    public override void Write(Utf8JsonWriter writer, MultilineText value, JsonSerializerOptions options)
    {
        var lines = value.Value.Split('\n');
        if (lines.Length == 1)
        {
            writer.WriteStringValue(value.Value);
            return;
        }

        writer.WriteStartArray();
        foreach (var line in lines)
        {
            writer.WriteStringValue(line);
        }

        writer.WriteEndArray();
    }
}
