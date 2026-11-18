using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LeetCoach.Core.Judging;

/// <summary>A result set read from JSON: column names in order, and each row's values in that order.</summary>
public sealed record ResultTable(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<JsonElement>> Rows);

/// <summary>
/// How an actual result set compares with the expected one, for the verdict and for the workspace's row diff (spec §13.5).
/// <see cref="MissingRows"/> are indexes into the expected rows that the actual result lacks; <see cref="UnexpectedRows"/>
/// are indexes into the actual rows that weren't expected.
/// </summary>
public sealed record ResultSetDiff(
    bool IsMatch,
    string? Message,
    IReadOnlyList<int> MissingRows,
    IReadOnlyList<int> UnexpectedRows,
    bool ColumnsMatch);

/// <summary>
/// Compares SQL result sets (spec §13.5). Both are JSON arrays of row objects.
/// <list type="bullet">
/// <item>Rows compare as a multiset (duplicates count), or in order when the Problem is ordered.</item>
/// <item>Columns are matched by name, case-insensitively; their order doesn't matter. An expected result with no rows
/// names no columns, so only the row count is checked then.</item>
/// <item>NULL equals NULL. Numbers compare by value, to 12 significant digits, so <c>150</c> equals <c>150.00</c> and a
/// <c>float</c> sum's last bit doesn't matter. Dates and times compare by the moment they name, so <c>2024-03-01</c>
/// equals <c>2024-03-01T00:00:00</c>. Other strings compare exactly, case and trailing spaces included.</item>
/// </list>
/// </summary>
public static class ResultSetComparer
{
    private const int SignificantDigits = 12;

    private static readonly string[] DateFormats =
    [
        "yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.FFFFFFF",
    ];

    private static readonly string[] TimeFormats = [@"hh\:mm\:ss", @"hh\:mm\:ss\.FFFFFFF"];

    /// <summary>Reads a JSON array of row objects. Null when the text isn't one.</summary>
    public static ResultTable? Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            return Read(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Reads a JSON array of row objects, cloning the values so the result outlives the document.</summary>
    public static ResultTable? Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var columns = new List<string>();
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in root.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (var property in row.EnumerateObject())
            {
                if (index.TryAdd(property.Name, columns.Count))
                {
                    columns.Add(property.Name);
                }
            }
        }

        var rows = new List<IReadOnlyList<JsonElement>>();
        foreach (var row in root.EnumerateArray())
        {
            var values = new JsonElement[columns.Count];
            Array.Fill(values, Null);
            foreach (var property in row.EnumerateObject())
            {
                values[index[property.Name]] = property.Value.Clone();
            }

            rows.Add(values);
        }

        return new ResultTable(columns, rows);
    }

    /// <summary>What is wrong with an expected result set, or an empty list: Test Cases are checked when a Problem is stored.</summary>
    public static IReadOnlyList<string> ValidateExpected(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return ["The expected output is missing."];
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array)
            {
                return ["The expected output must be an array of row objects, e.g. [{\"name\": \"Ann\", \"total\": 30}]."];
            }

            HashSet<string>? columns = null;
            var errors = new List<string>();
            var number = 0;
            foreach (var row in root.EnumerateArray())
            {
                number++;
                if (row.ValueKind != JsonValueKind.Object)
                {
                    errors.Add($"Expected row {number} must be an object with one property per column.");
                    continue;
                }

                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var property in row.EnumerateObject())
                {
                    if (property.Name.Length == 0)
                    {
                        errors.Add($"Expected row {number} has a column with no name.");
                    }

                    if (!names.Add(property.Name))
                    {
                        errors.Add($"Expected row {number} names the column '{property.Name}' twice.");
                    }

                    if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    {
                        errors.Add($"Expected row {number}, '{property.Name}': a result value is a number, string, true, false or null.");
                    }
                }

                if (columns is null)
                {
                    columns = names;
                }
                else if (!columns.SetEquals(names))
                {
                    errors.Add($"Expected row {number} has different columns from row 1; every row has the same columns.");
                }
            }

            if (columns is { Count: 0 })
            {
                errors.Add("The expected rows have no columns.");
            }

            return errors.Distinct().Take(6).ToList();
        }
        catch (JsonException ex)
        {
            return [$"The expected output isn't valid JSON: {ex.Message}"];
        }
    }

    public static ResultSetDiff Compare(string? expectedJson, string? actualJson, bool ordered)
    {
        var expected = Read(expectedJson);
        var actual = Read(actualJson);
        if (expected is null)
        {
            return new ResultSetDiff(false, "The expected output isn't a result set.", [], [], false);
        }

        return actual is null
            ? new ResultSetDiff(false, "The query's output isn't a result set.", [], [], false)
            : Compare(expected, actual, ordered);
    }

    public static ResultSetDiff Compare(ResultTable expected, ResultTable actual, bool ordered)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);

        // An empty expected result names no columns, so only the count can be wrong.
        if (expected.Rows.Count == 0)
        {
            return actual.Rows.Count == 0
                ? new ResultSetDiff(true, null, [], [], true)
                : new ResultSetDiff(false, $"Expected no rows, but the query returned {Rows(actual.Rows.Count)}.", [], [.. Enumerable.Range(0, actual.Rows.Count)], true);
        }

        // No rows carry no column names either, so there is nothing to check but the count: every expected row is missing.
        if (actual.Rows.Count == 0)
        {
            return new ResultSetDiff(false, $"The query returned no rows; expected {Rows(expected.Rows.Count)}.", [.. Enumerable.Range(0, expected.Rows.Count)], [], true);
        }

        if (ColumnProblem(expected.Columns, actual.Columns) is { } columnMessage)
        {
            return new ResultSetDiff(false, columnMessage, [], [], false);
        }

        // Read the actual values in the expected column order.
        var positions = expected.Columns.Select(name => actual.Columns.ToList().FindIndex(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase))).ToArray();
        var expectedKeys = expected.Rows.Select(RowKey).ToList();
        var actualKeys = actual.Rows.Select(row => RowKey(positions.Select(p => row[p]).ToList())).ToList();

        return ordered ? CompareOrdered(expectedKeys, actualKeys) : CompareUnordered(expectedKeys, actualKeys);
    }

    private static ResultSetDiff CompareUnordered(List<string> expected, List<string> actual)
    {
        var (missing, unexpected) = Unmatched(expected, actual);
        if (missing.Count == 0 && unexpected.Count == 0)
        {
            return new ResultSetDiff(true, null, [], [], true);
        }

        return new ResultSetDiff(false, Describe(missing.Count, unexpected.Count, expected.Count, actual.Count), missing, unexpected, true);
    }

    private static ResultSetDiff CompareOrdered(List<string> expected, List<string> actual)
    {
        var (missing, unexpected) = Unmatched(expected, actual);
        if (missing.Count > 0 || unexpected.Count > 0)
        {
            return new ResultSetDiff(false, Describe(missing.Count, unexpected.Count, expected.Count, actual.Count), missing, unexpected, true);
        }

        var first = Enumerable.Range(0, expected.Count).FirstOrDefault(i => expected[i] != actual[i], -1);
        return first < 0
            ? new ResultSetDiff(true, null, [], [], true)
            : new ResultSetDiff(false, $"The rows are right, but not in the order asked for: row {first + 1} is out of place. Check the ORDER BY.", [], [first], true);
    }

    /// <summary>Multiset difference: which expected rows have no partner in the actual ones, and the reverse.</summary>
    private static (List<int> Missing, List<int> Unexpected) Unmatched(List<string> expected, List<string> actual)
    {
        var available = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
        for (var i = 0; i < actual.Count; i++)
        {
            if (!available.TryGetValue(actual[i], out var queue))
            {
                available[actual[i]] = queue = new Queue<int>();
            }

            queue.Enqueue(i);
        }

        var missing = new List<int>();
        var matched = new HashSet<int>();
        for (var i = 0; i < expected.Count; i++)
        {
            if (available.TryGetValue(expected[i], out var queue) && queue.Count > 0)
            {
                matched.Add(queue.Dequeue());
            }
            else
            {
                missing.Add(i);
            }
        }

        return (missing, Enumerable.Range(0, actual.Count).Where(i => !matched.Contains(i)).ToList());
    }

    private static string Describe(int missing, int unexpected, int expectedCount, int actualCount)
    {
        var parts = new List<string>();
        if (missing > 0)
        {
            parts.Add($"{Rows(missing)} expected {(missing == 1 ? "is" : "are")} missing");
        }

        if (unexpected > 0)
        {
            parts.Add($"{Rows(unexpected)} {(unexpected == 1 ? "isn't" : "aren't")} expected");
        }

        var counts = expectedCount == actualCount ? "" : $" (expected {Rows(expectedCount)}, got {actualCount:N0})";
        return string.Join(" and ", parts) + counts + ".";
    }

    private static string? ColumnProblem(IReadOnlyList<string> expected, IReadOnlyList<string> actual)
    {
        var missing = expected.Where(e => !actual.Contains(e, StringComparer.OrdinalIgnoreCase)).ToList();
        var extra = actual.Where(a => !expected.Contains(a, StringComparer.OrdinalIgnoreCase)).ToList();
        if (missing.Count == 0 && extra.Count == 0)
        {
            return null;
        }

        var has = actual.Count == 0 ? "the result has no columns" : $"the result has {Names(actual)}";
        if (missing.Count > 0 && extra.Count > 0)
        {
            return $"Expected {(missing.Count == 1 ? "a column" : "columns")} {Names(missing)}, but {has}. Name each column with AS to match the statement.";
        }

        return missing.Count > 0
            ? $"Expected {(missing.Count == 1 ? "a column" : "columns")} {Names(missing)}, but {has}."
            : $"The result has {(extra.Count == 1 ? "an extra column" : "extra columns")} {Names(extra)}; expected only {Names(expected)}.";
    }

    private static string Names(IEnumerable<string> names) => string.Join(", ", names.Select(n => $"`{n}`"));

    private static string Rows(int count) => count == 1 ? "1 row" : $"{count:N0} rows";

    private static string RowKey(IReadOnlyList<JsonElement> values)
    {
        var builder = new StringBuilder();
        foreach (var value in values)
        {
            builder.Append(Normalize(value)).Append('\u001F');
        }

        return builder.ToString();
    }

    /// <summary>A value's comparison key: equal keys mean equal values under the rules above.</summary>
    public static string Normalize(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null or JsonValueKind.Undefined:
                return "n";
            case JsonValueKind.True:
                return "b:1";
            case JsonValueKind.False:
                return "b:0";
            case JsonValueKind.Number:
                return "d:" + NormalizeNumber(value.GetRawText());
            case JsonValueKind.String:
                var text = value.GetString()!;
                if (DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var moment))
                {
                    return "t:" + moment.Ticks.ToString(CultureInfo.InvariantCulture);
                }

                return TimeSpan.TryParseExact(text, TimeFormats, CultureInfo.InvariantCulture, out var time) && time >= TimeSpan.Zero && time < TimeSpan.FromDays(1)
                    ? "h:" + time.Ticks.ToString(CultureInfo.InvariantCulture)
                    : "s:" + text;
            default:
                return "j:" + value.GetRawText();
        }
    }

    /// <summary>A number rounded to 12 significant digits, written without trailing zeros or exponent quirks.</summary>
    private static string NormalizeNumber(string raw)
    {
        if (decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            if (number == decimal.Truncate(number))
            {
                return TrimZeros(number.ToString(CultureInfo.InvariantCulture));
            }

            var magnitude = (int)Math.Floor(Math.Log10((double)Math.Abs(number)));
            var decimals = Math.Clamp(SignificantDigits - 1 - magnitude, 0, 28);
            return TrimZeros(decimal.Round(number, decimals, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture));
        }

        // Beyond decimal's range: compare as doubles to the same precision.
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var real)
            ? real.ToString("E" + (SignificantDigits - 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)
            : raw;
    }

    private static string TrimZeros(string text) =>
        text.Contains('.', StringComparison.Ordinal) ? text.TrimEnd('0').TrimEnd('.') : text;

    private static readonly JsonElement Null = JsonDocument.Parse("null").RootElement.Clone();
}
