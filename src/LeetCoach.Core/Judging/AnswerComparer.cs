using System.Globalization;
using System.Text;
using System.Text.Json;
using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Judging;

/// <summary>Compares a solution's output with the expected output (spec §6.3).</summary>
public static class AnswerComparer
{
    private const double Tolerance = 1e-5;

    /// <summary>
    /// Compares two JSON values. <see cref="ComparisonMode.Checker"/> is decided by the Problem's checker
    /// inside the judge, so it can't be compared here.
    /// </summary>
    public static bool AreEqual(ComparisonMode mode, JsonElement expected, JsonElement actual) => mode switch
    {
        ComparisonMode.Exact => Equal(expected, actual, tolerant: false),
        ComparisonMode.Tolerance => Equal(expected, actual, tolerant: true),
        ComparisonMode.Unordered => SameMultiset(expected, actual, Canonical),
        ComparisonMode.UnorderedDeep => SameMultiset(expected, actual, SortedCanonical),
        ComparisonMode.Checker => throw new ArgumentException("Checker comparisons are decided by the Problem's checker.", nameof(mode)),
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
    };

    private static bool Equal(JsonElement a, JsonElement b, bool tolerant)
    {
        if (a.ValueKind == JsonValueKind.Number && b.ValueKind == JsonValueKind.Number)
        {
            return NumbersEqual(a, b, tolerant);
        }

        if (a.ValueKind != b.ValueKind)
        {
            return false;
        }

        switch (a.ValueKind)
        {
            case JsonValueKind.Array:
                if (a.GetArrayLength() != b.GetArrayLength())
                {
                    return false;
                }

                using (var left = a.EnumerateArray())
                using (var right = b.EnumerateArray())
                {
                    while (left.MoveNext() && right.MoveNext())
                    {
                        if (!Equal(left.Current, right.Current, tolerant))
                        {
                            return false;
                        }
                    }
                }

                return true;

            case JsonValueKind.Object:
                var leftProperties = a.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
                var rightProperties = b.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
                return leftProperties.Count == rightProperties.Count
                    && leftProperties.All(p => rightProperties.TryGetValue(p.Key, out var other) && Equal(p.Value, other, tolerant));

            case JsonValueKind.String:
                return a.GetString() == b.GetString();

            default:
                // True, False, Null, Undefined: equal kinds are equal values.
                return true;
        }
    }

    private static bool NumbersEqual(JsonElement a, JsonElement b, bool tolerant)
    {
        if (!tolerant && a.TryGetInt64(out var x) && b.TryGetInt64(out var y))
        {
            return x == y;
        }

        if (!a.TryGetDouble(out var p) || !b.TryGetDouble(out var q))
        {
            return a.GetRawText() == b.GetRawText();
        }

        if (!tolerant)
        {
            return p.Equals(q);
        }

        var difference = Math.Abs(p - q);
        return difference <= Tolerance || difference <= Tolerance * Math.Max(Math.Abs(p), Math.Abs(q));
    }

    private static bool SameMultiset(JsonElement expected, JsonElement actual, Func<JsonElement, string> key)
    {
        if (expected.ValueKind != JsonValueKind.Array || actual.ValueKind != JsonValueKind.Array)
        {
            return Equal(expected, actual, tolerant: false);
        }

        if (expected.GetArrayLength() != actual.GetArrayLength())
        {
            return false;
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in expected.EnumerateArray())
        {
            var k = key(item);
            counts[k] = counts.GetValueOrDefault(k) + 1;
        }

        foreach (var item in actual.EnumerateArray())
        {
            var k = key(item);
            if (!counts.TryGetValue(k, out var count) || count == 0)
            {
                return false;
            }

            counts[k] = count - 1;
        }

        return true;
    }

    /// <summary>A canonical text form: equal values (including 1 and 1.0) give equal text.</summary>
    private static string Canonical(JsonElement element)
    {
        var builder = new StringBuilder();
        WriteCanonical(builder, element, sortArrays: false);
        return builder.ToString();
    }

    /// <summary>Like <see cref="Canonical"/>, but nested arrays are sorted, so their order doesn't matter.</summary>
    private static string SortedCanonical(JsonElement element)
    {
        var builder = new StringBuilder();
        WriteCanonical(builder, element, sortArrays: true);
        return builder.ToString();
    }

    private static void WriteCanonical(StringBuilder builder, JsonElement element, bool sortArrays)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                var items = element.EnumerateArray().Select(e =>
                {
                    var inner = new StringBuilder();
                    WriteCanonical(inner, e, sortArrays);
                    return inner.ToString();
                }).ToList();
                if (sortArrays)
                {
                    items.Sort(StringComparer.Ordinal);
                }

                builder.Append('[').AppendJoin(',', items).Append(']');
                break;

            case JsonValueKind.Object:
                builder.Append('{');
                var first = true;
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (!first)
                    {
                        builder.Append(',');
                    }

                    first = false;
                    builder.Append(JsonSerializer.Serialize(property.Name)).Append(':');
                    WriteCanonical(builder, property.Value, sortArrays);
                }

                builder.Append('}');
                break;

            case JsonValueKind.Number:
                builder.Append(element.TryGetInt64(out var integer)
                    ? integer.ToString(CultureInfo.InvariantCulture)
                    : element.GetDouble().ToString("R", CultureInfo.InvariantCulture));
                break;

            default:
                builder.Append(element.GetRawText());
                break;
        }
    }
}
