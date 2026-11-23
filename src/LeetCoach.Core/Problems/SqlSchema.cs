using System.Text;

namespace LeetCoach.Core.Problems;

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
public sealed partial class SqlSchema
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

        var tables = new List<SqlTable>();
        try
        {
            var parser = new Parser(Tokenize(source));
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
            CheckTable(errors, table, byName);
        }

        if (errors.Count == 0 && FindCycle(tables) is { } cycle)
        {
            errors.Add($"The foreign keys form a cycle ({cycle}), so there's no order to insert rows in. A table may only refer to itself or to tables that don't refer back.");
        }

        return errors;
    }

    private static void CheckTable(List<string> errors, SqlTable table, Dictionary<string, SqlTable> byName)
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
            CheckForeignKey(errors, table, fk, byName);
        }
    }

    /// <summary>A foreign key must point at a table in the schema, at its primary key or a UNIQUE constraint, column for column of the same type.</summary>
    private static void CheckForeignKey(List<string> errors, SqlTable table, SqlForeignKey fk, Dictionary<string, SqlTable> byName)
    {
        var where = $"Table '{table.Name}'";
        if (!byName.TryGetValue(fk.ReferencedTable, out var target))
        {
            errors.Add($"{where} has a foreign key to '{fk.ReferencedTable}', which isn't in the schema.");
            return;
        }

        if (fk.Columns.Count != fk.ReferencedColumns.Count)
        {
            errors.Add($"{where}'s foreign key to '{target.Name}' names {fk.Columns.Count} column(s) but references {fk.ReferencedColumns.Count}.");
            return;
        }

        var referencedIsKey = SameColumns(target.PrimaryKey, fk.ReferencedColumns) || target.UniqueKeys.Any(k => SameColumns(k, fk.ReferencedColumns));
        if (!referencedIsKey)
        {
            errors.Add($"{where}'s foreign key must reference {target.Name}'s primary key or a UNIQUE constraint, not ({string.Join(", ", fk.ReferencedColumns)}).");
            return;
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
            foreach (var next in ReferencedTables(table, byName))
            {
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

    /// <summary>The other tables in the schema a table's foreign keys point to, each once.</summary>
    private static IEnumerable<SqlTable> ReferencedTables(SqlTable table, Dictionary<string, SqlTable> byName) =>
        table.ForeignKeys
            .Select(fk => fk.ReferencedTable)
            .Where(t => !SameName(t, table.Name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(t => byName.GetValueOrDefault(t))
            .OfType<SqlTable>();
}
