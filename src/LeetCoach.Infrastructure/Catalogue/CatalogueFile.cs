using System.Text.Json;
using System.Text.Json.Serialization;
using LeetCoach.Core.Problems;

namespace LeetCoach.Infrastructure.Catalogue;

/// <summary>The shape of <c>data/catalogue.json</c> (spec §8.4).</summary>
internal sealed class CatalogueFile
{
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

internal sealed class CataloguePattern
{
    public string Slug { get; set; } = "";

    public string Name { get; set; } = "";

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

    public ProblemSignature? Signature { get; set; }

    public ComparisonMode Comparison { get; set; }

    public MultilineText? CheckerCode { get; set; }

    public MultilineText ReferenceSolution { get; set; } = new("");

    /// <summary>A slower, independent solution that verification cross-checks the Test Cases with (spec §8.2).</summary>
    public MultilineText? BruteForceSolution { get; set; }

    public int TimeLimitMs { get; set; } = 2000;

    public string? SimilarLeetCodeUrl { get; set; }

    public List<string> Hints { get; set; } = [];

    public List<CatalogueTestCase> TestCases { get; set; } = [];
}

internal sealed class CatalogueTestCase
{
    /// <summary>A JSON array with one value per parameter; omitted when <see cref="Generator"/> is set.</summary>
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
