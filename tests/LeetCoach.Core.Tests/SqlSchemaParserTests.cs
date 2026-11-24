using System.Globalization;
using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Tests;

/// <summary>
/// The exact output of the schema parser (spec §13.4): every error message word for word, with its line and its
/// "(at …)" position, the order several errors come in, the canonical DDL and the column each type spelling reads as.
/// <see cref="SqlProblemTests"/> checks fragments; these pin the whole text so a refactor can't change it unnoticed.
/// </summary>
public sealed class SqlSchemaParserTests
{
    private const string TypeList =
        "Use int, bigint, smallint, tinyint, decimal(p,s), float, real, varchar(n), nvarchar(n), date, datetime2, time or bit.";

    private const string OnlyCreateTable = "A schema holds only CREATE TABLE statements.";

    private const string NoCheck = "CHECK constraints aren't supported: describe the rule in the statement and keep the Test Cases to it.";

    private const string NoIdentityOrDefault = "isn't supported: every Test Case gives every column's value.";

    private const string UsableName =
        "isn't a usable name: use letters, digits and underscores, starting with a letter, at most 64 characters.";

    [Theory]
    // Parse's own checks.
    [InlineData(null, "The schema is missing: write one CREATE TABLE statement per table.")]
    [InlineData("  \n ", "The schema is missing: write one CREATE TABLE statement per table.")]
    [InlineData(";", "The schema declares no tables.")]
    [InlineData("-- only a comment", "The schema declares no tables.")]
    // The tokenizer.
    [InlineData("CREATE TABLE T (id int);\n/* never\nclosed", "Line 2: a /* comment is never closed.")]
    [InlineData("CREATE TABLE T (\n[id int);", "Line 2: a [name] is never closed.")]
    // Statements.
    [InlineData("@", "Line 1: unexpected '@'. " + OnlyCreateTable + " (at '@')")]
    [InlineData("CREATE TABLE T (x int); @", "Line 1: unexpected '@'. " + OnlyCreateTable + " (at '@')")]
    [InlineData("DROP TABLE T;", "Line 1: Each statement must be CREATE TABLE. (at 'DROP')")]
    [InlineData("CREATE VIEW V;", "Line 1: Each statement must be CREATE TABLE. (at 'VIEW')")]
    [InlineData("CREATE", "Line 1: Each statement must be CREATE TABLE. (at the end)")]
    [InlineData("CREATE TABLE dbo.T (id int);", "Line 1: Write the table name on its own ('T'), without a schema such as 'dbo.'. (at '(')")]
    [InlineData("CREATE TABLE T id int", "Line 1: Expected '(' after CREATE TABLE T. (at 'id')")]
    [InlineData("CREATE TABLE T (id int", "Line 1: Expected ',' or ')' in CREATE TABLE T. (at the end)")]
    [InlineData("CREATE TABLE T (id int x)", "Line 1: Expected ',' or ')' in CREATE TABLE T. (at 'x')")]
    [InlineData("CREATE TABLE T (x int) GO", "Line 1: unexpected text after the CREATE TABLE statement. " + OnlyCreateTable + " (at 'GO')")]
    // Table constraints.
    [InlineData("CREATE TABLE T (id int, PRIMARY (id));", "Line 1: Expected KEY after PRIMARY. (at '(')")]
    [InlineData("CREATE TABLE T (id int, FOREIGN (id));", "Line 1: Expected KEY after FOREIGN. (at '(')")]
    [InlineData("CREATE TABLE T (id int, FOREIGN KEY (id) U(id));", "Line 1: Expected REFERENCES after FOREIGN KEY (…). (at 'U')")]
    [InlineData("CREATE TABLE T (id int, CHECK (id > 0));", "Line 1: " + NoCheck + " (at '(')")]
    [InlineData("CREATE TABLE T (id int, CONSTRAINT c id int);", "Line 1: Expected PRIMARY KEY, UNIQUE or FOREIGN KEY after CONSTRAINT c. (at 'id')")]
    [InlineData("CREATE TABLE T (id int, PRIMARY KEY (id), PRIMARY KEY (id));", "Line 1: Table 'T' declares more than one primary key. (at ')')")]
    [InlineData("CREATE TABLE T (id int, UNIQUE id);", "Line 1: Expected '(' before a list of columns. (at 'id')")]
    [InlineData("CREATE TABLE T (id int, UNIQUE (id x));", "Line 1: Expected ')' after a list of columns. (at 'x')")]
    // Column constraints.
    [InlineData("CREATE TABLE T (id int PRIMARY);", "Line 1: Expected KEY after PRIMARY. (at ')')")]
    [InlineData("CREATE TABLE T (id int NOT);", "Line 1: Expected NULL after NOT. (at ')')")]
    [InlineData("CREATE TABLE T (id int NULL NOT NULL);", "Line 1: Column 'id' is declared both NULL and NOT NULL. (at ')')")]
    [InlineData("CREATE TABLE T (id int NOT NULL NULL);", "Line 1: Column 'id' is declared both NULL and NOT NULL. (at ')')")]
    [InlineData("CREATE TABLE T (id int PRIMARY KEY, x int PRIMARY KEY);", "Line 1: Table 'T' declares more than one primary key. (at ')')")]
    [InlineData("CREATE TABLE T (id int NULL PRIMARY KEY);", "Line 1: Column 'id' is NULL but part of the primary key. (at ')')")]
    [InlineData("CREATE TABLE T (id int IDENTITY(1,1));", "Line 1: IDENTITY " + NoIdentityOrDefault + " (at 'IDENTITY')")]
    [InlineData("CREATE TABLE T (id int default 1);", "Line 1: DEFAULT " + NoIdentityOrDefault + " (at 'default')")]
    [InlineData("CREATE TABLE T (id int CHECK (id > 0));", "Line 1: " + NoCheck + " (at 'CHECK')")]
    [InlineData("CREATE TABLE T (name varchar(10) COLLATE Latin1_General_CS_AS);", "Line 1: COLLATE isn't supported: every table uses the judge's case-insensitive collation. (at 'COLLATE')")]
    // Names.
    [InlineData("CREATE TABLE ();", "Line 1: Expected a table name. (at '(')")]
    [InlineData("CREATE TABLE T ();", "Line 1: Expected a column name. (at ')')")]
    [InlineData("CREATE TABLE T (id int, CONSTRAINT , UNIQUE (id));", "Line 1: Expected a constraint name. (at ',')")]
    [InlineData("CREATE TABLE T (id int REFERENCES (id));", "Line 1: Expected the referenced table. (at '(')")]
    [InlineData("CREATE TABLE [bad name] (id int);", "Line 1: 'bad name' " + UsableName + " (at 'bad name')")]
    [InlineData("CREATE TABLE T ([1st] int);", "Line 1: '1st' " + UsableName + " (at '1st')")]
    // Types: sizes and unsupported names are reported at the token after the type.
    [InlineData("CREATE TABLE T (x", "Line 1: Expected a type for column 'x'. (at the end)")]
    [InlineData("CREATE TABLE T (x 'text');", "Line 1: Expected a type for column 'x'. (at ''')")]
    [InlineData("CREATE TABLE T (x float(54));", "Line 1: float(54) for column 'x': the precision must be between 1 and 53. (at ')')")]
    [InlineData("CREATE TABLE T (x float(0));", "Line 1: float(0) for column 'x': the precision must be between 1 and 53. (at ')')")]
    [InlineData("CREATE TABLE T (x float(1,2));", "Line 1: Too many numbers in a type's parentheses. (at '2')")]
    [InlineData("CREATE TABLE T (x float(x));", "Line 1: Expected a number. (at 'x')")]
    [InlineData("CREATE TABLE T (x decimal(40,2));", "Line 1: decimal(40,2) for column 'x': the precision must be 1–38 and the scale 0–precision. (at ')')")]
    [InlineData("CREATE TABLE T (x numeric(5,6));", "Line 1: decimal(5,6) for column 'x': the precision must be 1–38 and the scale 0–precision. (at ')')")]
    [InlineData("CREATE TABLE T (x decimal(10 2));", "Line 1: Expected ')' after a type's size. (at '2')")]
    [InlineData("CREATE TABLE T (x nvarchar);", "Line 1: nvarchar needs a length for column 'x', e.g. nvarchar(50). (at ')')")]
    [InlineData("CREATE TABLE T (x VARCHAR);", "Line 1: varchar needs a length for column 'x', e.g. varchar(50). (at ')')")]
    [InlineData("CREATE TABLE T (x nvarchar(5000));", "Line 1: nvarchar(5000) for column 'x': the length must be 1–4,000, or max. (at ')')")]
    [InlineData("CREATE TABLE T (x varchar(0));", "Line 1: varchar(0) for column 'x': the length must be 1–8,000, or max. (at ')')")]
    [InlineData("CREATE TABLE T (x varchar(10, 2));", "Line 1: Expected ')' after the length of column 'x'. (at ',')")]
    [InlineData("CREATE TABLE T (x datetime2(8));", "Line 1: datetime2(8) for column 'x': the fractional-second precision must be 0–7. (at ')')")]
    [InlineData("CREATE TABLE T (x time(9));", "Line 1: time(9) for column 'x': the fractional-second precision must be 0–7. (at ')')")]
    [InlineData("CREATE TABLE T (id char(3));", "Line 1: Column 'id' uses char, which isn't supported. " + TypeList + " (at '(')")]
    [InlineData("CREATE TABLE T (id MONEY);", "Line 1: Column 'id' uses money, which isn't supported. " + TypeList + " (at ')')")]
    [InlineData("CREATE TABLE T (id Blob);", "Line 1: Column 'id' has an unknown type 'Blob'. " + TypeList + " (at ')')")]
    [InlineData("CREATE TABLE T (\n  id int,\n  x blob\n);", "Line 4: Column 'x' has an unknown type 'blob'. " + TypeList + " (at ')')")]
    // Checks after parsing.
    [InlineData("CREATE TABLE T (id int); CREATE TABLE t (x int);", "The table 'T' is declared more than once.")]
    [InlineData("CREATE TABLE T (id int, ID int);", "Table 'T' declares the column 'id' more than once.")]
    [InlineData("CREATE TABLE T (id int, PRIMARY KEY (nope));", "Table 'T': the primary key names 'nope', which isn't one of its columns.")]
    [InlineData("CREATE TABLE T (id int, PRIMARY KEY (id, ID));", "Table 'T': the primary key names a column twice.")]
    [InlineData("CREATE TABLE T (id int, UNIQUE (nope));", "Table 'T': the UNIQUE constraint names 'nope', which isn't one of its columns.")]
    [InlineData("CREATE TABLE T (id int, UNIQUE (id, id));", "Table 'T': the UNIQUE constraint names a column twice.")]
    [InlineData("CREATE TABLE T (id int PRIMARY KEY, FOREIGN KEY (nope) REFERENCES T(id));", "Table 'T': the foreign key names 'nope', which isn't one of its columns.")]
    [InlineData("CREATE TABLE T (a int, b int, UNIQUE (a, b), FOREIGN KEY (a, a) REFERENCES T(a, b));", "Table 'T': the foreign key names a column twice.")]
    [InlineData("CREATE TABLE T (id int REFERENCES U(id));", "Table 'T' has a foreign key to 'U', which isn't in the schema.")]
    [InlineData("CREATE TABLE U (id int PRIMARY KEY); CREATE TABLE T (a int, b int, FOREIGN KEY (a, b) REFERENCES u(id));", "Table 'T''s foreign key to 'U' names 2 column(s) but references 1.")]
    [InlineData("CREATE TABLE U (id int); CREATE TABLE T (u int REFERENCES U(id));", "Table 'T''s foreign key must reference U's primary key or a UNIQUE constraint, not (id).")]
    [InlineData("CREATE TABLE U (id bigint PRIMARY KEY); CREATE TABLE T (u int REFERENCES U(ID));", "Table 'T'.u is int but references U.id, which is bigint; the types must match.")]
    [InlineData(
        "CREATE TABLE A (id int PRIMARY KEY, b int REFERENCES B(id)); CREATE TABLE B (id int PRIMARY KEY, c int REFERENCES C(id)); CREATE TABLE C (id int PRIMARY KEY, b int REFERENCES B(id));",
        "The foreign keys form a cycle (B → C → B), so there's no order to insert rows in. A table may only refer to itself or to tables that don't refer back.")]
    public void Each_error_message_is_reported_word_for_word(string? source, string expected)
    {
        var schema = ParseInvariant(source);

        Assert.Equal([expected], schema.Errors);
        Assert.Empty(schema.Tables);
        Assert.False(schema.IsValid);
    }

    [Fact]
    public void A_schema_longer_than_the_limit_is_refused_before_it_is_read()
    {
        var schema = ParseInvariant("--" + new string('x', SqlSchema.MaxSourceLength - 1));

        Assert.Equal(["The schema is longer than 8,000 characters."], schema.Errors);
    }

    [Fact]
    public void Too_many_tables_is_refused()
    {
        var source = string.Join("\n", Enumerable.Range(1, 11).Select(i => $"CREATE TABLE T{i} (id int);"));

        Assert.Equal(["The schema declares 11 tables; at most 10 are allowed."], ParseInvariant(source).Errors);
    }

    [Fact]
    public void Too_many_columns_is_refused()
    {
        var source = $"CREATE TABLE T ({string.Join(", ", Enumerable.Range(1, 31).Select(i => $"c{i} int"))});";

        Assert.Equal(["Table 'T' has 31 columns; at most 30 are allowed."], ParseInvariant(source).Errors);
    }

    [Fact]
    public void A_table_of_only_constraints_has_no_columns()
    {
        Assert.Equal(
            ["Table 'T' has no columns.", "Table 'T': the UNIQUE constraint names 'id', which isn't one of its columns."],
            ParseInvariant("CREATE TABLE T (UNIQUE (id));").Errors);
    }

    [Fact]
    public void Checks_report_every_problem_in_declaration_order()
    {
        var schema = ParseInvariant("""
            CREATE TABLE T (
                id int, id int, x int, u int,
                PRIMARY KEY (id, id, nope),
                UNIQUE (zz),
                FOREIGN KEY (x) REFERENCES Missing(id),
                FOREIGN KEY (u, x) REFERENCES U(id),
                FOREIGN KEY (gone) REFERENCES U(code)
            );
            CREATE TABLE U (id bigint PRIMARY KEY, code int UNIQUE, w int REFERENCES T(x));
            CREATE TABLE t (y int);
            """);

        Assert.Equal(
            [
                "The table 'T' is declared more than once.",
                "Table 'T' declares the column 'id' more than once.",
                "Table 'T': the primary key names 'nope', which isn't one of its columns.",
                "Table 'T': the primary key names a column twice.",
                "Table 'T': the UNIQUE constraint names 'zz', which isn't one of its columns.",
                "Table 'T' has a foreign key to 'Missing', which isn't in the schema.",
                "Table 'T''s foreign key to 'U' names 2 column(s) but references 1.",
                "Table 'T': the foreign key names 'gone', which isn't one of its columns.",
                "Table 'U''s foreign key must reference T's primary key or a UNIQUE constraint, not (x).",
            ],
            schema.Errors);
        Assert.Empty(schema.Tables);
    }

    [Fact]
    public void Each_mismatched_column_of_a_composite_foreign_key_is_reported()
    {
        var schema = ParseInvariant("""
            CREATE TABLE A (r varchar(10), c smallint, PRIMARY KEY (r, c));
            CREATE TABLE B (r nvarchar(10), c int, FOREIGN KEY (r, c) REFERENCES A(r, c));
            """);

        Assert.Equal(
            [
                "Table 'B'.r is nvarchar(10) but references A.r, which is varchar(10); the types must match.",
                "Table 'B'.c is int but references A.c, which is smallint; the types must match.",
            ],
            schema.Errors);
    }

    [Fact]
    public void A_cycle_is_only_reported_when_nothing_else_is_wrong()
    {
        var schema = ParseInvariant("""
            CREATE TABLE A (id int PRIMARY KEY, b int REFERENCES B(id), id int);
            CREATE TABLE B (id int PRIMARY KEY, a int REFERENCES A(id));
            """);

        Assert.Equal(["Table 'A' declares the column 'id' more than once."], schema.Errors);
    }

    [Fact]
    public void The_ddl_is_canonical_for_every_type_family_and_key()
    {
        var schema = ParseInvariant("""
            CREATE TABLE Accounts (region varchar(10), code smallint, PRIMARY KEY (region, code));
            CREATE TABLE [Entries] (
                id bigint PRIMARY KEY,
                region varchar(10) NOT NULL,
                code smallint NOT NULL,
                tiny tinyint,
                n integer,
                amount numeric(10, 2) NULL,
                ratio float,
                approx real,
                note nvarchar(max),
                on_day date,
                at_time datetime2(3),
                clock time(0),
                flag bit NOT NULL,
                parent bigint REFERENCES Entries(id),
                CONSTRAINT uq_entries UNIQUE (region, code, on_day),
                FOREIGN KEY (region, code) REFERENCES Accounts (region, code)
            );
            """);

        Assert.True(schema.IsValid, string.Join(" ", schema.Errors));
        Assert.Equal(
            "CREATE TABLE [Accounts] (\n"
            + "    [region] varchar(10) NOT NULL,\n"
            + "    [code] smallint NOT NULL,\n"
            + "    PRIMARY KEY ([region], [code])\n"
            + ");\n"
            + "CREATE TABLE [Entries] (\n"
            + "    [id] bigint NOT NULL,\n"
            + "    [region] varchar(10) NOT NULL,\n"
            + "    [code] smallint NOT NULL,\n"
            + "    [tiny] tinyint NULL,\n"
            + "    [n] int NULL,\n"
            + "    [amount] decimal(10,2) NULL,\n"
            + "    [ratio] float NULL,\n"
            + "    [approx] real NULL,\n"
            + "    [note] nvarchar(max) NULL,\n"
            + "    [on_day] date NULL,\n"
            + "    [at_time] datetime2(3) NULL,\n"
            + "    [clock] time(0) NULL,\n"
            + "    [flag] bit NOT NULL,\n"
            + "    [parent] bigint NULL,\n"
            + "    PRIMARY KEY ([id]),\n"
            + "    UNIQUE ([region], [code], [on_day]),\n"
            + "    FOREIGN KEY ([parent]) REFERENCES [Entries] ([id]),\n"
            + "    FOREIGN KEY ([region], [code]) REFERENCES [Accounts] ([region], [code])\n"
            + ");\n",
            schema.ToDdl());
        Assert.Equal(["Accounts", "Entries"], schema.InsertOrder().Select(t => t.Name));
    }

    [Fact]
    public void Each_type_spelling_reads_as_its_column()
    {
        string[] spellings =
        [
            "tinyint", "smallint", "int", "INT", "integer", "bigint", "bit", "date", "real",
            "float", "float(10)", "float(24)", "float(25)", "float(30)", "float(53)",
            "decimal", "decimal(10,2)", "numeric(5)", "dec", "DEC(38, 38)",
            "varchar(1)", "nvarchar(4000)", "varchar(max)", "nvarchar(MAX)",
            "datetime2", "datetime2(3)", "time", "time(0)",
        ];
        var source = $"CREATE TABLE T ({string.Join(", ", spellings.Select((s, i) => $"c{i} {s}"))}, k int NOT NULL);";

        var schema = ParseInvariant(source);

        Assert.True(schema.IsValid, string.Join(" ", schema.Errors));
        SqlColumn[] expected =
        [
            new("c0", "tinyint", SqlColumnKind.WholeNumber, true, IntegerType: "tinyint"),
            new("c1", "smallint", SqlColumnKind.WholeNumber, true, IntegerType: "smallint"),
            new("c2", "int", SqlColumnKind.WholeNumber, true, IntegerType: "int"),
            new("c3", "int", SqlColumnKind.WholeNumber, true, IntegerType: "int"),
            new("c4", "int", SqlColumnKind.WholeNumber, true, IntegerType: "int"),
            new("c5", "bigint", SqlColumnKind.WholeNumber, true, IntegerType: "bigint"),
            new("c6", "bit", SqlColumnKind.Bit, true),
            new("c7", "date", SqlColumnKind.Date, true),
            new("c8", "real", SqlColumnKind.ApproximateNumber, true, Precision: 24),
            new("c9", "float", SqlColumnKind.ApproximateNumber, true, Precision: 53),
            new("c10", "real", SqlColumnKind.ApproximateNumber, true, Precision: 24),
            new("c11", "real", SqlColumnKind.ApproximateNumber, true, Precision: 24),
            new("c12", "float", SqlColumnKind.ApproximateNumber, true, Precision: 53),
            new("c13", "float", SqlColumnKind.ApproximateNumber, true, Precision: 53),
            new("c14", "float", SqlColumnKind.ApproximateNumber, true, Precision: 53),
            new("c15", "decimal(18,0)", SqlColumnKind.ExactNumber, true, Precision: 18, Scale: 0),
            new("c16", "decimal(10,2)", SqlColumnKind.ExactNumber, true, Precision: 10, Scale: 2),
            new("c17", "decimal(5,0)", SqlColumnKind.ExactNumber, true, Precision: 5, Scale: 0),
            new("c18", "decimal(18,0)", SqlColumnKind.ExactNumber, true, Precision: 18, Scale: 0),
            new("c19", "decimal(38,38)", SqlColumnKind.ExactNumber, true, Precision: 38, Scale: 38),
            new("c20", "varchar(1)", SqlColumnKind.Text, true, MaxLength: 1, IsUnicode: false),
            new("c21", "nvarchar(4000)", SqlColumnKind.Text, true, MaxLength: 4000, IsUnicode: true),
            new("c22", "varchar(max)", SqlColumnKind.Text, true, MaxLength: null, IsUnicode: false),
            new("c23", "nvarchar(max)", SqlColumnKind.Text, true, MaxLength: null, IsUnicode: true),
            new("c24", "datetime2(7)", SqlColumnKind.DateTime, true, Precision: 7),
            new("c25", "datetime2(3)", SqlColumnKind.DateTime, true, Precision: 3),
            new("c26", "time(7)", SqlColumnKind.Time, true, Precision: 7),
            new("c27", "time(0)", SqlColumnKind.Time, true, Precision: 0),
            new("k", "int", SqlColumnKind.WholeNumber, false, IntegerType: "int"),
        ];
        Assert.Equal(expected, Assert.Single(schema.Tables).Columns);
    }

    /// <summary>Two messages format a limit with <c>N0</c> in the current culture; pin it so the expected text is fixed.</summary>
    private static SqlSchema ParseInvariant(string? source)
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            return SqlSchema.Parse(source);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }
}
