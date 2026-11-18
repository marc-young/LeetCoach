using System.Globalization;
using System.Text.Json;

namespace LeetCoach.Core.Problems;

/// <summary>One table's rows for a Test Case, in the table's column order, converted to the values the judge inserts.</summary>
public sealed record SqlTableRows(SqlTable Table, IReadOnlyList<object?[]> Rows);

/// <summary>A Test Case's tables, or what is wrong with them.</summary>
public sealed record SqlTestDataParse(IReadOnlyList<SqlTableRows> Tables, IReadOnlyList<string> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// Reads a SQL Problem's Test Case input (spec §13.4): a JSON object with one property per table, each an array of row
/// objects. It is strict, like Provided Types in a Test Case (spec §12.4), so a typo can't silently test something else:
/// every table and every column must be given, nothing unknown is allowed, <c>null</c> only in a nullable column, and every
/// value must fit its column, since SQL Server would otherwise round, truncate or replace it without saying so. Table and
/// column names match case-insensitively, as SQL Server matches them. Keys and foreign keys are checked by the server
/// when the rows are inserted.
/// <para>Values become: <see cref="long"/> for integers, <see cref="decimal"/>, <see cref="double"/>, <see cref="string"/>,
/// <see cref="System.DateTime"/> for <c>date</c> and <c>datetime2</c>, <see cref="TimeSpan"/> for <c>time</c>, and
/// <see cref="bool"/> for <c>bit</c>.</para>
/// </summary>
public static class SqlTestData
{
    public const int MaxRowsPerTable = 1_000;

    private const int MaxErrors = 8;

    private static readonly string[] DateTimeFormats =
    [
        "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.FFFFFFF",
    ];

    private static readonly string[] TimeFormats = [@"hh\:mm", @"hh\:mm\:ss", @"hh\:mm\:ss\.FFFFFFF"];

    public static SqlTestDataParse Parse(SqlSchema schema, string? inputJson)
    {
        ArgumentNullException.ThrowIfNull(schema);
        if (!schema.IsValid)
        {
            return new SqlTestDataParse([], ["The Problem's schema is invalid."]);
        }

        if (string.IsNullOrWhiteSpace(inputJson))
        {
            return new SqlTestDataParse([], [$"The input is empty. Give an object with one property per table: {Example(schema)}."]);
        }

        try
        {
            using var document = JsonDocument.Parse(inputJson, new JsonDocumentOptions { MaxDepth = 16 });
            return Parse(schema, document.RootElement);
        }
        catch (JsonException ex)
        {
            return new SqlTestDataParse([], [$"The input isn't valid JSON: {ex.Message}"]);
        }
    }

    public static SqlTestDataParse Parse(SqlSchema schema, JsonElement input)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var errors = new List<string>();
        if (input.ValueKind != JsonValueKind.Object)
        {
            return new SqlTestDataParse([], [$"The input must be an object with one property per table: {Example(schema)}."]);
        }

        var given = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in input.EnumerateObject())
        {
            if (schema.Table(property.Name) is null)
            {
                errors.Add($"There's no table named '{property.Name}'. The tables are {string.Join(", ", schema.Tables.Select(t => t.Name))}.");
            }
            else if (!given.TryAdd(property.Name, property.Value))
            {
                errors.Add($"The table '{property.Name}' is given more than once.");
            }
        }

        var tables = new List<SqlTableRows>();
        foreach (var table in schema.Tables)
        {
            if (!given.TryGetValue(table.Name, out var rowsElement))
            {
                errors.Add($"The table '{table.Name}' is missing. Give every table, with [] for an empty one.");
                continue;
            }

            if (rowsElement.ValueKind != JsonValueKind.Array)
            {
                errors.Add($"'{table.Name}' must be an array of rows, e.g. [{ExampleRow(table)}].");
                continue;
            }

            var count = rowsElement.GetArrayLength();
            if (count > MaxRowsPerTable)
            {
                errors.Add($"'{table.Name}' has {count:N0} rows; at most {MaxRowsPerTable:N0} are allowed.");
                continue;
            }

            var rows = new List<object?[]>(count);
            var rowNumber = 0;
            foreach (var rowElement in rowsElement.EnumerateArray())
            {
                rowNumber++;
                if (ReadRow(table, rowElement, $"{table.Name} row {rowNumber}", errors) is { } row)
                {
                    rows.Add(row);
                }

                if (errors.Count >= MaxErrors)
                {
                    break;
                }
            }

            tables.Add(new SqlTableRows(table, rows));
            if (errors.Count >= MaxErrors)
            {
                break;
            }
        }

        if (errors.Count > MaxErrors)
        {
            errors = [.. errors.Take(MaxErrors), "…and more like these."];
        }

        return errors.Count == 0 ? new SqlTestDataParse(tables, []) : new SqlTestDataParse([], errors);
    }

    /// <summary>A short example of the input's shape, naming the schema's tables.</summary>
    public static string Example(SqlSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        return "{" + string.Join(", ", schema.Tables.Take(3).Select(t => $"\"{t.Name}\": [{ExampleRow(t)}]")) + (schema.Tables.Count > 3 ? ", …" : "") + "}";
    }

    private static string ExampleRow(SqlTable table) =>
        "{" + string.Join(", ", table.Columns.Take(3).Select(c => $"\"{c.Name}\": {ExampleValue(c)}")) + (table.Columns.Count > 3 ? ", …" : "") + "}";

    private static string ExampleValue(SqlColumn column) => column.Kind switch
    {
        SqlColumnKind.WholeNumber => "1",
        SqlColumnKind.ExactNumber => "9.99",
        SqlColumnKind.ApproximateNumber => "1.5",
        SqlColumnKind.Date => "\"2024-03-01\"",
        SqlColumnKind.DateTime => "\"2024-03-01T09:30:00\"",
        SqlColumnKind.Time => "\"09:30:00\"",
        SqlColumnKind.Bit => "true",
        _ => "\"text\"",
    };

    private static object?[]? ReadRow(SqlTable table, JsonElement rowElement, string where, List<string> errors)
    {
        if (rowElement.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{where} must be an object with one property per column, e.g. {ExampleRow(table)}.");
            return null;
        }

        var values = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        var ok = true;
        foreach (var property in rowElement.EnumerateObject())
        {
            if (table.Column(property.Name) is null)
            {
                errors.Add($"{where}: '{table.Name}' has no column '{property.Name}'. Its columns are {string.Join(", ", table.Columns.Select(c => c.Name))}.");
                ok = false;
            }
            else if (!values.TryAdd(property.Name, property.Value))
            {
                errors.Add($"{where}: the column '{property.Name}' is given more than once.");
                ok = false;
            }
        }

        var row = new object?[table.Columns.Count];
        for (var i = 0; i < table.Columns.Count; i++)
        {
            var column = table.Columns[i];
            if (!values.TryGetValue(column.Name, out var value))
            {
                errors.Add($"{where}: the column '{column.Name}' is missing. Give every column; use null for a missing value in a nullable column.");
                ok = false;
                continue;
            }

            if (Convert(column, value) is { } problem)
            {
                if (problem.Error is { } error)
                {
                    errors.Add($"{where}, '{column.Name}': {error}");
                    ok = false;
                }
                else
                {
                    row[i] = problem.Value;
                }
            }
        }

        return ok ? row : null;
    }

    private readonly record struct Converted(object? Value, string? Error);

    private static Converted Convert(SqlColumn column, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            return column.IsNullable ? new Converted(null, null) : new Converted(null, $"the column is NOT NULL, so it needs a value.");
        }

        switch (column.Kind)
        {
            case SqlColumnKind.WholeNumber:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var integer))
                {
                    return Fail($"expected a whole number for {column.TypeName}, got {Describe(value)}.");
                }

                return integer < column.MinInteger || integer > column.MaxInteger
                    ? Fail($"{integer} doesn't fit in {column.TypeName} ({column.MinInteger} to {column.MaxInteger}).")
                    : new Converted(integer, null);

            case SqlColumnKind.ExactNumber:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var number))
                {
                    return Fail($"expected a number for {column.TypeName}, got {Describe(value)}.");
                }

                // SQL Server would round extra decimal places away without a word, so the expected output could be wrong.
                var scale = (decimal.GetBits(number)[3] >> 16) & 0xFF;
                var digits = IntegerDigits(number);
                if (scale > column.Scale && decimal.Round(number, column.Scale) != number)
                {
                    return Fail($"{value.GetRawText()} has more than {column.Scale} decimal place(s), which {column.TypeName} would round away.");
                }

                return digits > column.Precision - column.Scale
                    ? Fail($"{value.GetRawText()} is too large for {column.TypeName}.")
                    : new Converted(number, null);

            case SqlColumnKind.ApproximateNumber:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var real) || !double.IsFinite(real))
                {
                    return Fail($"expected a number for {column.TypeName}, got {Describe(value)}.");
                }

                return column.TypeName == "real" && Math.Abs(real) > float.MaxValue
                    ? Fail($"{value.GetRawText()} is too large for real.")
                    : new Converted(real, null);

            case SqlColumnKind.Text:
                if (value.ValueKind != JsonValueKind.String)
                {
                    return Fail($"expected a string for {column.TypeName}, got {Describe(value)}.");
                }

                var text = value.GetString()!;
                if (column.MaxLength is { } max && text.Length > max)
                {
                    return Fail($"the text is {text.Length} characters long, but {column.TypeName} holds at most {max}.");
                }

                // varchar keeps only its code page's characters, and SQL Server turns the rest into '?' silently.
                return !column.IsUnicode && text.FirstOrDefault(c => !IsLatin1Safe(c)) is var bad && bad != default
                    ? Fail($"'{bad}' can't be stored in {column.TypeName}. Use nvarchar for text outside Latin-1.")
                    : text.Contains('\0', StringComparison.Ordinal)
                        ? Fail("the text contains a NUL character.")
                        : new Converted(text, null);

            case SqlColumnKind.Date:
                return value.ValueKind == JsonValueKind.String
                    && DateTime.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                    ? new Converted(date, null)
                    : Fail($"expected a date written \"yyyy-MM-dd\", got {Describe(value)}.");

            case SqlColumnKind.DateTime:
                if (value.ValueKind != JsonValueKind.String
                    || !DateTime.TryParseExact(value.GetString(), DateTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var moment))
                {
                    return Fail($"expected a date and time written \"yyyy-MM-ddTHH:mm:ss\", got {Describe(value)}.");
                }

                return FractionDigits(moment.TimeOfDay) > column.Precision
                    ? Fail($"{value.GetString()} has more fractional-second digits than {column.TypeName} keeps.")
                    : new Converted(moment, null);

            case SqlColumnKind.Time:
                if (value.ValueKind != JsonValueKind.String
                    || !TimeSpan.TryParseExact(value.GetString(), TimeFormats, CultureInfo.InvariantCulture, out var time)
                    || time < TimeSpan.Zero || time >= TimeSpan.FromDays(1))
                {
                    return Fail($"expected a time written \"HH:mm:ss\", got {Describe(value)}.");
                }

                return FractionDigits(time) > column.Precision
                    ? Fail($"{value.GetString()} has more fractional-second digits than {column.TypeName} keeps.")
                    : new Converted(time, null);

            case SqlColumnKind.Bit:
                return value.ValueKind switch
                {
                    JsonValueKind.True => new Converted(true, null),
                    JsonValueKind.False => new Converted(false, null),
                    JsonValueKind.Number when value.TryGetInt32(out var bit) && bit is 0 or 1 => new Converted(bit == 1, null),
                    _ => Fail($"expected true or false for bit, got {Describe(value)}."),
                };

            default:
                return Fail($"the column type {column.TypeName} isn't supported.");
        }

        static Converted Fail(string error) => new(null, error);
    }

    /// <summary>Characters that mean the same in Latin-1 and in Windows-1252, varchar's code page under the judge's collation.</summary>
    private static bool IsLatin1Safe(char c) => c is '\t' or '\n' or '\r' or (>= ' ' and <= '~') or (>= ' ' and <= 'ÿ');

    private static int IntegerDigits(decimal number)
    {
        var whole = decimal.Truncate(Math.Abs(number));
        return whole == 0 ? 0 : whole.ToString(CultureInfo.InvariantCulture).Length;
    }

    private static int FractionDigits(TimeSpan timeOfDay)
    {
        var ticks = timeOfDay.Ticks % TimeSpan.TicksPerSecond;
        if (ticks == 0)
        {
            return 0;
        }

        var digits = 7;
        while (ticks % 10 == 0)
        {
            ticks /= 10;
            digits--;
        }

        return digits;
    }

    private static string Describe(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => $"the string \"{Shorten(value.GetString()!)}\"",
        JsonValueKind.Number => $"the number {value.GetRawText()}",
        JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
        JsonValueKind.Array => "an array",
        JsonValueKind.Object => "an object",
        _ => value.ValueKind.ToString().ToLowerInvariant(),
    };

    private static string Shorten(string text) => text.Length <= 40 ? text : string.Concat(text.AsSpan(0, 40), "…");
}
