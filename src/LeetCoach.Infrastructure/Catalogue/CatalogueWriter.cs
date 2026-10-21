using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LeetCoach.Infrastructure.Catalogue;

/// <summary>
/// Formats the Catalogue file for people and for git diffs: a value that fits on its line is written inline
/// (<c>{ "input": [ [ 3, 1 ], 4 ], "expected": 3 }</c>), anything longer is spread over several lines, and a list
/// of objects always puts one object per line. The output is a pure function of the data, so exporting an
/// unchanged Catalogue changes nothing.
/// </summary>
internal static class CatalogueWriter
{
    public const int MaxWidth = 120;
    private const int IndentSize = 2;

    private static readonly JsonSerializerOptions ValueOptions = new()
    {
        // Code and statements are full of < > & and ' characters; escaping them would make the file unreadable.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Write(JsonNode root)
    {
        var builder = new StringBuilder();
        WriteNode(builder, root, indent: 0, column: 0);
        builder.Append('\n');
        return builder.ToString();
    }

    /// <summary>Text as one string, or as an array of lines when it has several (the importer accepts both).</summary>
    public static JsonNode Multiline(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        return lines.Length == 1 ? JsonValue.Create(text)! : new JsonArray([.. lines.Select(line => (JsonNode)JsonValue.Create(line)!)]);
    }

    private static void WriteNode(StringBuilder builder, JsonNode? node, int indent, int column)
    {
        var inline = Inline(node);
        if (node is not (JsonObject or JsonArray) || (!MustExpand(node) && column + inline.Length <= MaxWidth))
        {
            builder.Append(inline);
            return;
        }

        var inner = indent + IndentSize;
        var pad = new string(' ', inner);
        if (node is JsonObject obj)
        {
            builder.Append("{\n");
            var first = true;
            foreach (var (name, value) in obj)
            {
                if (!first)
                {
                    builder.Append(",\n");
                }

                first = false;
                var key = JsonSerializer.Serialize(name, ValueOptions) + ": ";
                builder.Append(pad).Append(key);
                WriteNode(builder, value, inner, inner + key.Length);
            }

            builder.Append('\n').Append(' ', indent).Append('}');
            return;
        }

        var array = (JsonArray)node;
        if (IsNumberList(array))
        {
            // A large case's computed output can be thousands of numbers: fill lines rather than one value per line.
            builder.Append("[\n").Append(pad);
            var lineLength = inner;
            for (var i = 0; i < array.Count; i++)
            {
                var item = Inline(array[i]) + (i < array.Count - 1 ? "," : "");
                if (lineLength > inner && lineLength + 1 + item.Length > MaxWidth)
                {
                    builder.Append('\n').Append(pad);
                    lineLength = inner;
                }
                else if (lineLength > inner)
                {
                    builder.Append(' ');
                    lineLength++;
                }

                builder.Append(item);
                lineLength += item.Length;
            }

            builder.Append('\n').Append(' ', indent).Append(']');
            return;
        }

        builder.Append("[\n");
        for (var i = 0; i < array.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(",\n");
            }

            builder.Append(pad);
            WriteNode(builder, array[i], inner, inner);
        }

        builder.Append('\n').Append(' ', indent).Append(']');
    }

    private static string Inline(JsonNode? node) => node switch
    {
        null => "null",
        JsonArray { Count: 0 } => "[]",
        JsonObject { Count: 0 } => "{}",
        JsonArray array => "[ " + string.Join(", ", array.Select(Inline)) + " ]",
        JsonObject obj => "{ " + string.Join(", ", obj.Select(p => JsonSerializer.Serialize(p.Key, ValueOptions) + ": " + Inline(p.Value))) + " }",
        _ => node.ToJsonString(ValueOptions),
    };

    /// <summary>Numbers, booleans and nulls only. Lists of strings (code, statements, hints) stay one line per item.</summary>
    private static bool IsNumberList(JsonArray array) =>
        array.All(item => item is null || (item is JsonValue value && value.GetValueKind() is not JsonValueKind.String));

    /// <summary>A list of objects, or anything containing one, is always one object per line.</summary>
    private static bool MustExpand(JsonNode? node) => node switch
    {
        JsonArray array => array.Any(item => item is JsonObject) || array.Any(MustExpand),
        JsonObject obj => obj.Any(p => MustExpand(p.Value)),
        _ => false,
    };
}
