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
