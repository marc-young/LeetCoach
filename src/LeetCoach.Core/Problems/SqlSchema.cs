using System.Globalization;
using System.Text;

namespace LeetCoach.Core.Problems;

/// <summary>The column types a SQL Problem's schema may use (spec §13.4), grouped by how their values are written in JSON.</summary>
public enum SqlColumnKind
{
    /// <summary><c>tinyint</c>, <c>smallint</c>, <c>int</c>, <c>bigint</c>: a JSON number with no fractional part.</summary>
    WholeNumber,

    /// <summary><c>decimal(p,s)</c> and <c>numeric(p,s)</c>: a JSON number.</summary>
    ExactNumber,

    /// <summary><c>float</c> and <c>real</c>: a JSON number.</summary>
    ApproximateNumber,

    /// <summary><c>varchar(n)</c> and <c>nvarchar(n)</c>: a JSON string.</summary>
    Text,

    /// <summary><c>date</c>: an ISO string, <c>2024-03-01</c>.</summary>
    Date,

    /// <summary><c>datetime2</c>: an ISO string, <c>2024-03-01T09:30:00</c>.</summary>
    DateTime,

    /// <summary><c>time</c>: an ISO string, <c>09:30:00</c>.</summary>
    Time,

    /// <summary><c>bit</c>: <c>true</c> or <c>false</c> (<c>1</c> and <c>0</c> are accepted too).</summary>
    Bit,
}

/// <param name="TypeName">The type as SQL Server writes it, lower case: <c>int</c>, <c>decimal(10,2)</c>, <c>nvarchar(50)</c>.</param>
/// <param name="Precision">For decimals, the total number of digits; for <c>datetime2</c> and <c>time</c>, the fractional-second digits.</param>
/// <param name="Scale">For decimals, the digits after the point.</param>
/// <param name="MaxLength">For text, the most characters a value may have; null for <c>max</c>.</param>
/// <param name="IsUnicode">For text: <c>nvarchar</c> rather than <c>varchar</c>.</param>
public sealed record SqlColumn(
    string Name,
    string TypeName,
    SqlColumnKind Kind,
    bool IsNullable,
    int Precision = 0,
    int Scale = 0,
    int? MaxLength = null,
    bool IsUnicode = false,
    string IntegerType = "")
{
    /// <summary>The smallest value an integer column holds.</summary>
    public long MinInteger => IntegerType switch
    {
        "tinyint" => byte.MinValue,
        "smallint" => short.MinValue,
        "int" => int.MinValue,
        _ => long.MinValue,
    };

    /// <summary>The largest value an integer column holds.</summary>
    public long MaxInteger => IntegerType switch
    {
        "tinyint" => byte.MaxValue,
        "smallint" => short.MaxValue,
        "int" => int.MaxValue,
        _ => long.MaxValue,
    };
}

public sealed record SqlForeignKey(IReadOnlyList<string> Columns, string ReferencedTable, IReadOnlyList<string> ReferencedColumns);

public sealed record SqlTable(
    string Name,
    IReadOnlyList<SqlColumn> Columns,
    IReadOnlyList<string> PrimaryKey,
    IReadOnlyList<IReadOnlyList<string>> UniqueKeys,
    IReadOnlyList<SqlForeignKey> ForeignKeys)
{
    public SqlColumn? Column(string name) => Columns.FirstOrDefault(c => SqlSchema.SameName(c.Name, name));

    public bool IsInPrimaryKey(string column) => PrimaryKey.Any(k => SqlSchema.SameName(k, column));

    /// <summary>The foreign key a single column belongs to, if any, for the schema panel's "→ Table.column".</summary>
    public SqlForeignKey? ForeignKeyOf(string column) =>
        ForeignKeys.FirstOrDefault(fk => fk.Columns.Any(c => SqlSchema.SameName(c, column)));
}

/// <summary>
/// A SQL Problem's tables (spec §13.4), read from <c>CREATE TABLE</c> statements by a small strict parser of Core's own,
/// as Provided Types are (spec §12.14 item 2): Core references no SQL library, and a mistake should be explained when the
/// Problem is stored, not when SQL Server refuses it at run time. Only what is listed below is accepted:
/// <code>
/// CREATE TABLE Orders (
///     id int PRIMARY KEY,
///     customer_id int NOT NULL REFERENCES Customers(id),
///     placed_on date NOT NULL,
///     amount decimal(10,2) NULL,
///     CONSTRAINT uq_orders UNIQUE (customer_id, placed_on)
/// );
/// </code>
/// Column constraints: <c>NULL</c>, <c>NOT NULL</c>, <c>PRIMARY KEY</c>, <c>UNIQUE</c>, <c>REFERENCES t(c)</c>. Table
/// constraints: <c>PRIMARY KEY (…)</c>, <c>UNIQUE (…)</c>, <c>FOREIGN KEY (…) REFERENCES t(…)</c>, each optionally named.
/// Names may be bracketed (<c>[Order]</c>). <c>--</c> and <c>/* */</c> comments are allowed. The judge doesn't run this
/// text: it runs <see cref="ToDdl"/>, built from what was parsed, so nothing the parser didn't understand reaches the server.
/// </summary>
public sealed class SqlSchema
{
    public const int MaxSourceLength = 8_000;
    public const int MaxTables = 10;
    public const int MaxColumns = 30;
    public const int MaxNameLength = 64;

    private SqlSchema(IReadOnlyList<SqlTable> tables, IReadOnlyList<string> errors)
    {
        Tables = tables;
        Errors = errors;
    }

    /// <summary>The tables, in the order the schema declares them.</summary>
    public IReadOnlyList<SqlTable> Tables { get; }

    /// <summary>What is wrong with the schema; empty when it is valid.</summary>
    public IReadOnlyList<string> Errors { get; }

    public bool IsValid => Errors.Count == 0 && Tables.Count > 0;

    /// <summary>Table and column names compare as SQL Server compares them under the judge's case-insensitive collation.</summary>
    public static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public SqlTable? Table(string name) => Tables.FirstOrDefault(t => SameName(t.Name, name));

    /// <summary>
    /// The tables in an order rows can be inserted in: every table after the tables its foreign keys point to. A table
    /// may point at itself (an employee's manager); cycles through other tables are refused by <see cref="Parse"/>.
    /// </summary>
    public IReadOnlyList<SqlTable> InsertOrder()
    {
        var ordered = new List<SqlTable>();
        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var remaining = Tables.ToList();
        while (remaining.Count > 0)
        {
            var next = remaining.FirstOrDefault(t => t.ForeignKeys.All(fk => SameName(fk.ReferencedTable, t.Name) || placed.Contains(fk.ReferencedTable)))
                ?? remaining[0]; // Only reachable with a cycle, which Parse refuses; never loop forever on bad data.
            ordered.Add(next);
            placed.Add(next.Name);
            remaining.Remove(next);
        }

        return ordered;
    }

    /// <summary>The statements the judge runs to create the tables: canonical, bracketed, and built only from what was parsed.</summary>
    public string ToDdl()
    {
        var builder = new StringBuilder();
        foreach (var table in Tables)
        {
            var lines = table.Columns.Select(c => $"    {Quote(c.Name)} {c.TypeName} {(c.IsNullable ? "NULL" : "NOT NULL")}").ToList();
            if (table.PrimaryKey.Count > 0)
            {
                lines.Add($"    PRIMARY KEY ({string.Join(", ", table.PrimaryKey.Select(Quote))})");
            }

            lines.AddRange(table.UniqueKeys.Select(key => $"    UNIQUE ({string.Join(", ", key.Select(Quote))})"));
            lines.AddRange(table.ForeignKeys.Select(fk =>
                $"    FOREIGN KEY ({string.Join(", ", fk.Columns.Select(Quote))}) REFERENCES {Quote(fk.ReferencedTable)} ({string.Join(", ", fk.ReferencedColumns.Select(Quote))})"));
            builder.Append("CREATE TABLE ").Append(Quote(table.Name)).Append(" (\n").Append(string.Join(",\n", lines)).Append("\n);\n");
        }

        return builder.ToString();
    }

    /// <summary>A name as a bracketed T-SQL identifier. Names are checked to contain no brackets, but escape anyway.</summary>
    public static string Quote(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";

    public static SqlSchema Parse(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return new SqlSchema([], ["The schema is missing: write one CREATE TABLE statement per table."]);
        }

        if (source.Length > MaxSourceLength)
        {
            return new SqlSchema([], [$"The schema is longer than {MaxSourceLength:N0} characters."]);
        }

        var (tokens, tokenError) = Tokenize(source);
        if (tokenError is not null)
        {
            return new SqlSchema([], [tokenError]);
        }

        var parser = new Parser(tokens);
        var tables = new List<SqlTable>();
        try
        {
            while (!parser.AtEnd)
            {
                if (parser.TryTake(";"))
                {
                    continue;
                }

                tables.Add(parser.CreateTable());
                if (!parser.AtEnd && !parser.IsNext(";") && !parser.IsKeyword("CREATE"))
                {
                    parser.Unexpected();
                }
            }
        }
        catch (SchemaSyntaxException ex)
        {
            return new SqlSchema([], [ex.Message]);
        }

        var errors = Check(tables);
        return new SqlSchema(errors.Count == 0 ? tables : [], errors);
    }

    private static List<string> Check(List<SqlTable> tables)
    {
        var errors = new List<string>();
        if (tables.Count == 0)
        {
            errors.Add("The schema declares no tables.");
        }

        if (tables.Count > MaxTables)
        {
            errors.Add($"The schema declares {tables.Count} tables; at most {MaxTables} are allowed.");
        }

        foreach (var duplicate in tables.GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            errors.Add($"The table '{duplicate.Key}' is declared more than once.");
        }

        var byName = tables.DistinctBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var table in tables)
        {
            var where = $"Table '{table.Name}'";
            if (table.Columns.Count == 0)
            {
                errors.Add($"{where} has no columns.");
            }

            if (table.Columns.Count > MaxColumns)
            {
                errors.Add($"{where} has {table.Columns.Count} columns; at most {MaxColumns} are allowed.");
            }

            foreach (var duplicate in table.Columns.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                errors.Add($"{where} declares the column '{duplicate.Key}' more than once.");
            }

            CheckKey(errors, table, table.PrimaryKey, "primary key");
            foreach (var key in table.UniqueKeys)
            {
                CheckKey(errors, table, key, "UNIQUE constraint");
            }

            foreach (var fk in table.ForeignKeys)
            {
                CheckKey(errors, table, fk.Columns, "foreign key");
                if (!byName.TryGetValue(fk.ReferencedTable, out var target))
                {
                    errors.Add($"{where} has a foreign key to '{fk.ReferencedTable}', which isn't in the schema.");
                    continue;
                }

                if (fk.Columns.Count != fk.ReferencedColumns.Count)
                {
                    errors.Add($"{where}'s foreign key to '{target.Name}' names {fk.Columns.Count} column(s) but references {fk.ReferencedColumns.Count}.");
                    continue;
                }

                var referencedIsKey = SameColumns(target.PrimaryKey, fk.ReferencedColumns) || target.UniqueKeys.Any(k => SameColumns(k, fk.ReferencedColumns));
                if (!referencedIsKey)
                {
                    errors.Add($"{where}'s foreign key must reference {target.Name}'s primary key or a UNIQUE constraint, not ({string.Join(", ", fk.ReferencedColumns)}).");
                    continue;
                }

                for (var i = 0; i < fk.Columns.Count; i++)
                {
                    var from = table.Column(fk.Columns[i]);
                    var to = target.Column(fk.ReferencedColumns[i]);
                    if (from is not null && to is not null && !string.Equals(from.TypeName, to.TypeName, StringComparison.Ordinal))
                    {
                        errors.Add($"{where}.{from.Name} is {from.TypeName} but references {target.Name}.{to.Name}, which is {to.TypeName}; the types must match.");
                    }
                }
            }
        }

        if (errors.Count == 0 && FindCycle(tables) is { } cycle)
        {
            errors.Add($"The foreign keys form a cycle ({cycle}), so there's no order to insert rows in. A table may only refer to itself or to tables that don't refer back.");
        }

        return errors;
    }

    private static void CheckKey(List<string> errors, SqlTable table, IReadOnlyList<string> columns, string what)
    {
        foreach (var column in columns.Where(c => table.Column(c) is null))
        {
            errors.Add($"Table '{table.Name}': the {what} names '{column}', which isn't one of its columns.");
        }

        if (columns.Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Count)
        {
            errors.Add($"Table '{table.Name}': the {what} names a column twice.");
        }
    }

    private static bool SameColumns(IReadOnlyList<string> a, IReadOnlyList<string> b) =>
        a.Count > 0 && a.Count == b.Count && a.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(b);

    /// <summary>A cycle through two or more tables, written "A → B → A", or null.</summary>
    private static string? FindCycle(List<SqlTable> tables)
    {
        var byName = tables.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // 1 visiting, 2 done
        var path = new List<string>();

        string? Visit(SqlTable table)
        {
            state[table.Name] = 1;
            path.Add(table.Name);
            foreach (var target in table.ForeignKeys.Select(fk => fk.ReferencedTable).Where(t => !SameName(t, table.Name)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!byName.TryGetValue(target, out var next))
                {
                    continue;
                }

                if (state.GetValueOrDefault(next.Name) == 1)
                {
                    var start = path.FindIndex(n => SameName(n, next.Name));
                    return string.Join(" → ", path.Skip(start).Append(next.Name));
                }

                if (state.GetValueOrDefault(next.Name) == 0 && Visit(next) is { } found)
                {
                    return found;
                }
            }

            path.RemoveAt(path.Count - 1);
            state[table.Name] = 2;
            return null;
        }

        foreach (var table in tables)
        {
            if (state.GetValueOrDefault(table.Name) == 0 && Visit(table) is { } cycle)
            {
                return cycle;
            }
        }

        return null;
    }

    private sealed record Token(string Text, bool IsName, bool IsBracketed, int Line);

    private static (List<Token> Tokens, string? Error) Tokenize(string source)
    {
        var tokens = new List<Token>();
        var line = 1;
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            if (c == '\n')
            {
                line++;
                i++;
            }
            else if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '-' && i + 1 < source.Length && source[i + 1] == '-')
            {
                while (i < source.Length && source[i] != '\n')
                {
                    i++;
                }
            }
            else if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                var end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    return (tokens, $"Line {line}: a /* comment is never closed.");
                }

                line += source.AsSpan(i, end - i).Count('\n');
                i = end + 2;
            }
            else if (c == '[')
            {
                var end = source.IndexOf(']', i + 1);
                if (end < 0)
                {
                    return (tokens, $"Line {line}: a [name] is never closed.");
                }

                tokens.Add(new Token(source[(i + 1)..end], IsName: true, IsBracketed: true, line));
                i = end + 1;
            }
            else if (char.IsAsciiLetter(c) || c == '_')
            {
                var start = i;
                while (i < source.Length && (char.IsAsciiLetterOrDigit(source[i]) || source[i] == '_'))
                {
                    i++;
                }

                tokens.Add(new Token(source[start..i], IsName: true, IsBracketed: false, line));
            }
            else if (char.IsAsciiDigit(c))
            {
                var start = i;
                while (i < source.Length && char.IsAsciiDigit(source[i]))
                {
                    i++;
                }

                tokens.Add(new Token(source[start..i], IsName: false, IsBracketed: false, line));
            }
            else if (c is '(' or ')' or ',' or ';' or '.')
            {
                tokens.Add(new Token(c.ToString(), IsName: false, IsBracketed: false, line));
                i++;
            }
            else
            {
                // Anything else is a token of its own, for the parser to refuse in context (e.g. CHECK (x > 0) as CHECK).
                tokens.Add(new Token(c.ToString(), IsName: false, IsBracketed: false, line));
                i++;
            }
        }

        return (tokens, null);
    }

    private sealed class SchemaSyntaxException(string message) : Exception(message);

    /// <summary>A recursive-descent reader over the tokens. Every mistake throws a <see cref="SchemaSyntaxException"/> with its line.</summary>
    private sealed class Parser(List<Token> tokens)
    {
        private static readonly HashSet<string> Unsupported = new(StringComparer.OrdinalIgnoreCase)
        {
            "char", "nchar", "datetime", "smalldatetime", "datetimeoffset", "money", "smallmoney", "uniqueidentifier",
            "xml", "geography", "geometry", "hierarchyid", "sql_variant", "text", "ntext", "image", "binary", "varbinary",
            "rowversion", "timestamp", "json", "vector",
        };

        private int _position;

        public bool AtEnd => _position >= tokens.Count;

        private Token? Current => AtEnd ? null : tokens[_position];

        private int Line => Current?.Line ?? (tokens.Count == 0 ? 1 : tokens[^1].Line);

        public SqlTable CreateTable()
        {
            if (Current is { IsName: false } stray && stray.Text is not ("(" or ")" or "," or "."))
            {
                throw Error($"unexpected '{stray.Text}'. A schema holds only CREATE TABLE statements.");
            }

            Expect("CREATE", "Each statement must be CREATE TABLE.");
            Expect("TABLE", "Each statement must be CREATE TABLE.");
            var name = Name("a table name");
            if (TryTake("."))
            {
                throw Error($"Write the table name on its own ('{Name("a table name")}'), without a schema such as '{name}.'.");
            }

            Expect("(", $"Expected '(' after CREATE TABLE {name}.");
            var columns = new List<SqlColumn>();
            var primaryKey = new List<string>();
            var uniqueKeys = new List<IReadOnlyList<string>>();
            var foreignKeys = new List<SqlForeignKey>();
            do
            {
                var constraintName = TryTakeKeyword("CONSTRAINT") ? Name("a constraint name") : null;
                if (TryTakeKeyword("PRIMARY"))
                {
                    Expect("KEY", "Expected KEY after PRIMARY.");
                    SetPrimaryKey(primaryKey, NameList(), name);
                }
                else if (TryTakeKeyword("UNIQUE"))
                {
                    uniqueKeys.Add(NameList());
                }
                else if (TryTakeKeyword("FOREIGN"))
                {
                    Expect("KEY", "Expected KEY after FOREIGN.");
                    var from = NameList();
                    Expect("REFERENCES", "Expected REFERENCES after FOREIGN KEY (…).");
                    var target = Name("the referenced table");
                    foreignKeys.Add(new SqlForeignKey(from, target, NameList()));
                }
                else if (TryTakeKeyword("CHECK"))
                {
                    throw Error("CHECK constraints aren't supported: describe the rule in the statement and keep the Test Cases to it.");
                }
                else if (constraintName is not null)
                {
                    throw Error($"Expected PRIMARY KEY, UNIQUE or FOREIGN KEY after CONSTRAINT {constraintName}.");
                }
                else
                {
                    columns.Add(Column(primaryKey, uniqueKeys, foreignKeys, name));
                }
            }
            while (TryTake(","));

            Expect(")", $"Expected ',' or ')' in CREATE TABLE {name}.");

            // A primary key's columns are NOT NULL, as SQL Server makes them.
            var keyed = columns.Select(c => primaryKey.Any(k => SameName(k, c.Name)) ? c with { IsNullable = false } : c).ToList();
            return new SqlTable(name, keyed, primaryKey, uniqueKeys, foreignKeys);
        }

        public bool IsNext(string text) => Current is { IsName: false } token && token.Text == text;

        public bool IsKeyword(string keyword) => Current is { } token && Is(token, keyword);

        public void Unexpected() =>
            throw Error("unexpected text after the CREATE TABLE statement. A schema holds only CREATE TABLE statements.");

        public bool TryTake(string text)
        {
            if (Current is { IsName: false } token && token.Text == text)
            {
                _position++;
                return true;
            }

            return false;
        }

        private SqlColumn Column(List<string> primaryKey, List<IReadOnlyList<string>> uniqueKeys, List<SqlForeignKey> foreignKeys, string table)
        {
            var name = Name("a column name");
            var column = Type(name);
            bool? nullable = null;
            while (Current is { IsName: true, IsBracketed: false })
            {
                if (TryTakeKeyword("CONSTRAINT"))
                {
                    Name("a constraint name");
                }

                if (TryTakeKeyword("NOT"))
                {
                    Expect("NULL", "Expected NULL after NOT.");
                    nullable = SetNullability(nullable, false, name);
                }
                else if (TryTakeKeyword("NULL"))
                {
                    nullable = SetNullability(nullable, true, name);
                }
                else if (TryTakeKeyword("PRIMARY"))
                {
                    Expect("KEY", "Expected KEY after PRIMARY.");
                    SetPrimaryKey(primaryKey, [name], table);
                }
                else if (TryTakeKeyword("UNIQUE"))
                {
                    uniqueKeys.Add([name]);
                }
                else if (TryTakeKeyword("REFERENCES"))
                {
                    var target = Name("the referenced table");
                    foreignKeys.Add(new SqlForeignKey([name], target, NameList()));
                }
                else if (Current is { } other && (Is(other, "IDENTITY") || Is(other, "DEFAULT")))
                {
                    throw Error($"{other.Text.ToUpperInvariant()} isn't supported: every Test Case gives every column's value.");
                }
                else if (Current is { } check && Is(check, "CHECK"))
                {
                    throw Error("CHECK constraints aren't supported: describe the rule in the statement and keep the Test Cases to it.");
                }
                else if (Current is { } collate && Is(collate, "COLLATE"))
                {
                    throw Error("COLLATE isn't supported: every table uses the judge's case-insensitive collation.");
                }
                else
                {
                    break;
                }
            }

            if (nullable is true && primaryKey.Any(k => SameName(k, name)))
            {
                throw Error($"Column '{name}' is NULL but part of the primary key.");
            }

            return column with { IsNullable = nullable ?? true };
        }

        private bool? SetNullability(bool? current, bool value, string column) =>
            current is { } set && set != value ? throw Error($"Column '{column}' is declared both NULL and NOT NULL.") : value;

        private void SetPrimaryKey(List<string> primaryKey, IReadOnlyList<string> columns, string table)
        {
            if (primaryKey.Count > 0)
            {
                throw Error($"Table '{table}' declares more than one primary key.");
            }

            primaryKey.AddRange(columns);
        }

        private SqlColumn Type(string column)
        {
            var token = Current ?? throw Error($"Expected a type for column '{column}'.");
            if (!token.IsName)
            {
                throw Error($"Expected a type for column '{column}'.");
            }

            _position++;
            var type = token.Text.ToLowerInvariant();
            switch (type)
            {
                case "tinyint" or "smallint" or "int" or "bigint":
                    return new SqlColumn(column, type, SqlColumnKind.WholeNumber, true, IntegerType: type);

                case "integer":
                    return new SqlColumn(column, "int", SqlColumnKind.WholeNumber, true, IntegerType: "int");

                case "bit":
                    return new SqlColumn(column, "bit", SqlColumnKind.Bit, true);

                case "date":
                    return new SqlColumn(column, "date", SqlColumnKind.Date, true);

                case "real":
                    return new SqlColumn(column, "real", SqlColumnKind.ApproximateNumber, true, Precision: 24);

                case "float":
                {
                    var bits = OptionalNumbers(1).FirstOrDefault(53);
                    if (bits is < 1 or > 53)
                    {
                        throw Error($"float({bits}) for column '{column}': the precision must be between 1 and 53.");
                    }

                    // SQL Server stores float(1..24) as real and float(25..53) as float.
                    return bits <= 24
                        ? new SqlColumn(column, "real", SqlColumnKind.ApproximateNumber, true, Precision: 24)
                        : new SqlColumn(column, "float", SqlColumnKind.ApproximateNumber, true, Precision: 53);
                }

                case "decimal" or "numeric" or "dec":
                {
                    var numbers = OptionalNumbers(2);
                    var precision = numbers.Count > 0 ? numbers[0] : 18;
                    var scale = numbers.Count > 1 ? numbers[1] : 0;
                    if (precision is < 1 or > 38 || scale < 0 || scale > precision)
                    {
                        throw Error($"decimal({precision},{scale}) for column '{column}': the precision must be 1–38 and the scale 0–precision.");
                    }

                    return new SqlColumn(column, $"decimal({precision},{scale})", SqlColumnKind.ExactNumber, true, precision, scale);
                }

                case "varchar" or "nvarchar":
                {
                    var unicode = type == "nvarchar";
                    var limit = unicode ? 4_000 : 8_000;
                    Expect("(", $"{type} needs a length for column '{column}', e.g. {type}(50).");
                    int? length;
                    if (TryTakeKeyword("MAX"))
                    {
                        length = null;
                    }
                    else
                    {
                        length = Number();
                        if (length is < 1 || length > limit)
                        {
                            throw Error($"{type}({length}) for column '{column}': the length must be 1–{limit:N0}, or max.");
                        }
                    }

                    Expect(")", $"Expected ')' after the length of column '{column}'.");
                    var typeName = $"{type}({(length is { } n ? n.ToString(CultureInfo.InvariantCulture) : "max")})";
                    return new SqlColumn(column, typeName, SqlColumnKind.Text, true, MaxLength: length, IsUnicode: unicode);
                }

                case "datetime2" or "time":
                {
                    var digits = OptionalNumbers(1).FirstOrDefault(7);
                    if (digits is < 0 or > 7)
                    {
                        throw Error($"{type}({digits}) for column '{column}': the fractional-second precision must be 0–7.");
                    }

                    return new SqlColumn(column, $"{type}({digits})", type == "time" ? SqlColumnKind.Time : SqlColumnKind.DateTime, true, Precision: digits);
                }

                default:
                    throw Error(Unsupported.Contains(type)
                        ? $"Column '{column}' uses {type}, which isn't supported. Use int, bigint, smallint, tinyint, decimal(p,s), float, real, varchar(n), nvarchar(n), date, datetime2, time or bit."
                        : $"Column '{column}' has an unknown type '{token.Text}'. Use int, bigint, smallint, tinyint, decimal(p,s), float, real, varchar(n), nvarchar(n), date, datetime2, time or bit.");
            }
        }

        /// <summary>An optional <c>(n)</c> or <c>(n, m)</c> after a type.</summary>
        private List<int> OptionalNumbers(int max)
        {
            var numbers = new List<int>();
            if (!TryTake("("))
            {
                return numbers;
            }

            do
            {
                if (numbers.Count == max)
                {
                    throw Error("Too many numbers in a type's parentheses.");
                }

                numbers.Add(Number());
            }
            while (TryTake(","));

            Expect(")", "Expected ')' after a type's size.");
            return numbers;
        }

        private int Number()
        {
            if (Current is { IsName: false } token && token.Text.All(char.IsAsciiDigit))
            {
                _position++;
                return int.TryParse(token.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : int.MaxValue;
            }

            throw Error("Expected a number.");
        }

        private List<string> NameList()
        {
            Expect("(", "Expected '(' before a list of columns.");
            var names = new List<string>();
            do
            {
                names.Add(Name("a column name"));
            }
            while (TryTake(","));

            Expect(")", "Expected ')' after a list of columns.");
            return names;
        }

        private string Name(string what)
        {
            if (Current is not { IsName: true } token)
            {
                throw Error($"Expected {what}.");
            }

            var name = token.Text;
            if (name.Length is 0 or > MaxNameLength
                || !(char.IsAsciiLetter(name[0]) || name[0] == '_')
                || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            {
                throw Error($"'{name}' isn't a usable name: use letters, digits and underscores, starting with a letter, at most {MaxNameLength} characters.");
            }

            _position++;
            return name;
        }

        private void Expect(string text, string message)
        {
            if (char.IsAsciiLetter(text[0]) ? TryTakeKeyword(text) : TryTake(text))
            {
                return;
            }

            throw Error(message);
        }

        private bool TryTakeKeyword(string keyword)
        {
            if (Current is { } token && Is(token, keyword))
            {
                _position++;
                return true;
            }

            return false;
        }

        private static bool Is(Token token, string keyword) =>
            token is { IsName: true, IsBracketed: false } && string.Equals(token.Text, keyword, StringComparison.OrdinalIgnoreCase);

        private SchemaSyntaxException Error(string message) =>
            new($"Line {Line}: {message}" + (Current is { } token ? $" (at '{token.Text}')" : " (at the end)"));
    }
}
