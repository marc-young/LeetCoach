using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Tests;

/// <summary>
/// The SQL Problem Set's pure pieces (spec §13.2–13.5): reading a schema, reading a Test Case's rows, comparing result sets
/// and validating a Relational Problem. Every bad input is refused with a reason; nothing here throws on it.
/// </summary>
public sealed class SqlProblemTests
{
    private const string Shop = """
        -- Customers place orders.
        CREATE TABLE Customers (
            id int PRIMARY KEY,
            name nvarchar(50) NOT NULL,
            city varchar(30) NULL
        );
        /* Each order belongs to one customer. */
        CREATE TABLE [Orders] (
            id int,
            customer_id int NOT NULL REFERENCES Customers(id),
            amount decimal(10, 2) NOT NULL,
            placed_on date NOT NULL,
            CONSTRAINT pk_orders PRIMARY KEY (id)
        );
        """;

    [Fact]
    public void A_schema_reads_its_tables_columns_and_keys()
    {
        var schema = SqlSchema.Parse(Shop);

        Assert.True(schema.IsValid, string.Join(" ", schema.Errors));
        Assert.Equal(["Customers", "Orders"], schema.Tables.Select(t => t.Name));
        var orders = schema.Table("orders")!;
        Assert.Equal(["id", "customer_id", "amount", "placed_on"], orders.Columns.Select(c => c.Name));
        Assert.Equal(["int", "int", "decimal(10,2)", "date"], orders.Columns.Select(c => c.TypeName));
        Assert.False(orders.Column("id")!.IsNullable);
        Assert.True(schema.Table("Customers")!.Column("city")!.IsNullable);
        Assert.Equal(["id"], orders.PrimaryKey);
        Assert.Equal("Customers", Assert.Single(orders.ForeignKeys).ReferencedTable);
        Assert.Equal(["Customers", "Orders"], schema.InsertOrder().Select(t => t.Name));
    }

    [Fact]
    public void The_judge_runs_canonical_ddl_built_from_what_was_parsed()
    {
        var ddl = SqlSchema.Parse(Shop).ToDdl();

        Assert.Contains("CREATE TABLE [Orders] (", ddl, StringComparison.Ordinal);
        Assert.Contains("[amount] decimal(10,2) NOT NULL", ddl, StringComparison.Ordinal);
        Assert.Contains("FOREIGN KEY ([customer_id]) REFERENCES [Customers] ([id])", ddl, StringComparison.Ordinal);
        Assert.DoesNotContain("--", ddl, StringComparison.Ordinal);
        Assert.True(SqlSchema.Parse(ddl).IsValid);
    }

    [Fact]
    public void Tables_insert_parents_first_whatever_the_declaration_order()
    {
        var schema = SqlSchema.Parse("""
            CREATE TABLE Lines (id int PRIMARY KEY, order_id int REFERENCES Orders(id));
            CREATE TABLE Orders (id int PRIMARY KEY, customer_id int REFERENCES Customers(id));
            CREATE TABLE Customers (id int PRIMARY KEY, referred_by int NULL REFERENCES Customers(id));
            """);

        Assert.True(schema.IsValid, string.Join(" ", schema.Errors));
        Assert.Equal(["Customers", "Orders", "Lines"], schema.InsertOrder().Select(t => t.Name));
    }

    [Theory]
    [InlineData(null, "missing")]
    [InlineData("", "missing")]
    [InlineData("DROP TABLE Customers;", "CREATE TABLE")]
    [InlineData("CREATE TABLE T (id int PRIMARY KEY); INSERT INTO T VALUES (1);", "CREATE TABLE")]
    [InlineData("CREATE TABLE T (id char(3));", "char, which isn't supported")]
    [InlineData("CREATE TABLE T (id money);", "money, which isn't supported")]
    [InlineData("CREATE TABLE T (id datetime);", "datetime, which isn't supported")]
    [InlineData("CREATE TABLE T (id blob);", "unknown type")]
    [InlineData("CREATE TABLE T (id int IDENTITY(1,1));", "IDENTITY isn't supported")]
    [InlineData("CREATE TABLE T (id int DEFAULT 1);", "DEFAULT isn't supported")]
    [InlineData("CREATE TABLE T (id int CHECK (id > 0));", "CHECK constraints")]
    [InlineData("CREATE TABLE T (name varchar(10) COLLATE Latin1_General_CS_AS);", "COLLATE")]
    [InlineData("CREATE TABLE dbo.T (id int);", "without a schema")]
    [InlineData("CREATE TABLE T (id int, id int);", "more than once")]
    [InlineData("CREATE TABLE T (id int); CREATE TABLE t (x int);", "declared more than once")]
    [InlineData("CREATE TABLE T (id int PRIMARY KEY, x int PRIMARY KEY);", "more than one primary key")]
    [InlineData("CREATE TABLE T (id int, PRIMARY KEY (nope));", "isn't one of its columns")]
    [InlineData("CREATE TABLE T (id int REFERENCES U(id));", "isn't in the schema")]
    [InlineData("CREATE TABLE U (id int); CREATE TABLE T (u int REFERENCES U(id));", "primary key or a UNIQUE")]
    [InlineData("CREATE TABLE U (id bigint PRIMARY KEY); CREATE TABLE T (u int REFERENCES U(id));", "types must match")]
    [InlineData("CREATE TABLE A (id int PRIMARY KEY, b int REFERENCES B(id)); CREATE TABLE B (id int PRIMARY KEY, a int REFERENCES A(id));", "cycle (A → B → A)")]
    [InlineData("CREATE TABLE T (x decimal(40,2));", "precision must be 1–38")]
    [InlineData("CREATE TABLE T (x nvarchar(5000));", "1–4,000")]
    [InlineData("CREATE TABLE T (x nvarchar);", "needs a length")]
    [InlineData("CREATE TABLE T (id int NULL PRIMARY KEY);", "NULL but part of the primary key")]
    [InlineData("CREATE TABLE T (id int NULL NOT NULL);", "both NULL and NOT NULL")]
    [InlineData("CREATE TABLE T (id int", "Expected ',' or ')'")]
    [InlineData("CREATE TABLE T (id int); /* never closed", "never closed")]
    [InlineData("CREATE TABLE T (x 'text');", "Expected a type for column 'x'")]
    [InlineData("CREATE TABLE T (x int) GO", "unexpected")]
    [InlineData("CREATE TABLE T (x int); @", "unexpected '@'")]
    [InlineData("CREATE TABLE [bad name] (id int);", "isn't a usable name")]
    [InlineData("CREATE TABLE T ();", "Expected a column name")]
    public void A_schema_outside_the_supported_subset_is_refused_with_a_reason(string? source, string message)
    {
        var schema = SqlSchema.Parse(source);

        Assert.False(schema.IsValid);
        Assert.Contains(schema.Errors, e => e.Contains(message, StringComparison.Ordinal));
        Assert.Empty(schema.Tables);
    }

    [Fact]
    public void Test_case_rows_are_read_strictly_against_the_schema()
    {
        var schema = SqlSchema.Parse(Shop);

        var data = SqlTestData.Parse(schema, """
            {"customers": [{"ID": 1, "name": "Ann", "city": null}],
             "Orders": [{"id": 5, "customer_id": 1, "amount": 12.5, "placed_on": "2024-03-01"}]}
            """);

        Assert.True(data.IsValid, string.Join(" ", data.Errors));
        var orders = data.Tables.Single(t => t.Table.Name == "Orders");
        Assert.Equal([5L, 1L, 12.5m, new DateTime(2024, 3, 1)], orders.Rows[0]);
        Assert.Null(data.Tables.Single(t => t.Table.Name == "Customers").Rows[0][2]);
    }

    [Theory]
    [InlineData("[]", "must be an object")]
    [InlineData("{\"Customers\": []}", "The table 'Orders' is missing")]
    [InlineData("{\"Customers\": [], \"Orders\": [], \"Extra\": []}", "no table named 'Extra'")]
    [InlineData("{\"Customers\": {}, \"Orders\": []}", "must be an array of rows")]
    [InlineData("{\"Customers\": [[1, \"Ann\", null]], \"Orders\": []}", "must be an object with one property per column")]
    [InlineData("{\"Customers\": [{\"id\": 1, \"name\": \"Ann\"}], \"Orders\": []}", "the column 'city' is missing")]
    [InlineData("{\"Customers\": [{\"id\": 1, \"name\": \"Ann\", \"city\": null, \"age\": 3}], \"Orders\": []}", "no column 'age'")]
    [InlineData("{\"Customers\": [{\"id\": 1, \"name\": null, \"city\": null}], \"Orders\": []}", "NOT NULL")]
    [InlineData("{\"Customers\": [{\"id\": 1.5, \"name\": \"Ann\", \"city\": null}], \"Orders\": []}", "whole number")]
    [InlineData("{\"Customers\": [{\"id\": 3000000000, \"name\": \"Ann\", \"city\": null}], \"Orders\": []}", "doesn't fit in int")]
    [InlineData("{\"Customers\": [{\"id\": \"1\", \"name\": \"Ann\", \"city\": null}], \"Orders\": []}", "the string \"1\"")]
    [InlineData("{\"Customers\": [{\"id\": 1, \"name\": \"Ann\", \"city\": \"Łódź\"}], \"Orders\": []}", "can't be stored in varchar(30)")]
    [InlineData("{\"Customers\": [{\"id\": 1, \"name\": \"Ann\", \"city\": \"Llanfairpwllgwyngyllgogerychwyrndrobwll\"}], \"Orders\": []}", "holds at most 30")]
    [InlineData("{\"Customers\": [], \"Orders\": [{\"id\": 1, \"customer_id\": 1, \"amount\": 1.005, \"placed_on\": \"2024-03-01\"}]}", "more than 2 decimal place")]
    [InlineData("{\"Customers\": [], \"Orders\": [{\"id\": 1, \"customer_id\": 1, \"amount\": 123456789, \"placed_on\": \"2024-03-01\"}]}", "too large for decimal(10,2)")]
    [InlineData("{\"Customers\": [], \"Orders\": [{\"id\": 1, \"customer_id\": 1, \"amount\": 1, \"placed_on\": \"01/03/2024\"}]}", "yyyy-MM-dd")]
    [InlineData("{\"Customers\": [], \"Orders\": [{\"id\": 1, \"customer_id\": 1, \"amount\": 1, \"placed_on\": \"2024-02-30\"}]}", "yyyy-MM-dd")]
    [InlineData("not json", "isn't valid JSON")]
    [InlineData("", "The input is empty")]
    public void Test_case_rows_that_could_mislead_are_refused(string input, string message)
    {
        var data = SqlTestData.Parse(SqlSchema.Parse(Shop), input);

        Assert.False(data.IsValid);
        Assert.Contains(data.Errors, e => e.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void Every_column_type_reads_its_json_form()
    {
        var schema = SqlSchema.Parse("CREATE TABLE T (a tinyint, b bigint, c float, d real, e datetime2(3), f time(0), g bit, h bit, i nvarchar(max), j numeric(5));");

        var data = SqlTestData.Parse(schema, """{"T": [{"a": 255, "b": 9007199254740993, "c": 1e3, "d": 0.5, "e": "2024-03-01T09:30:00.125", "f": "23:59:59", "g": true, "h": 0, "i": "Łódź", "j": 12345}]}""");

        Assert.True(data.IsValid, string.Join(" ", data.Errors));
        Assert.Equal(
            [255L, 9007199254740993L, 1000d, 0.5d, new DateTime(2024, 3, 1, 9, 30, 0, 125), new TimeSpan(23, 59, 59), true, false, "Łódź", 12345m],
            data.Tables[0].Rows[0]);
    }

    [Theory]
    [InlineData("""[{"n": 1, "name": "Ann"}, {"n": 2, "name": "Bo"}]""", """[{"NAME": "Bo", "N": 2.0}, {"name": "Ann", "n": 1}]""", false, true)]
    [InlineData("""[{"n": 1, "name": "Ann"}, {"n": 2, "name": "Bo"}]""", """[{"name": "Bo", "n": 2}, {"name": "Ann", "n": 1}]""", true, false)]
    [InlineData("""[{"n": 1}, {"n": 1}]""", """[{"n": 1}]""", false, false)]
    [InlineData("""[{"n": null}]""", """[{"n": null}]""", false, true)]
    [InlineData("""[{"n": null}]""", """[{"n": 0}]""", false, false)]
    [InlineData("""[{"x": 0.3}]""", """[{"x": 0.30000000000000004}]""", false, true)]
    [InlineData("""[{"x": 150}]""", """[{"x": 150.00}]""", false, true)]
    [InlineData("""[{"x": 1.5}]""", """[{"x": 1.50001}]""", false, false)]
    [InlineData("""[{"d": "2024-03-01"}]""", """[{"d": "2024-03-01T00:00:00"}]""", false, true)]
    [InlineData("""[{"s": "Ann"}]""", """[{"s": "ann"}]""", false, false)]
    [InlineData("""[{"s": "Ann"}]""", """[{"s": "Ann "}]""", false, false)]
    [InlineData("""[{"b": true}]""", """[{"b": 1}]""", false, false)]
    [InlineData("""[]""", """[]""", false, true)]
    [InlineData("""[]""", """[{"n": 1}]""", false, false)]
    [InlineData("""[{"big": 12345678901234567890}]""", """[{"big": 12345678901234567891}]""", false, false)]
    public void Result_sets_compare_by_the_rules_of_spec_13_5(string expected, string actual, bool ordered, bool match)
    {
        var diff = ResultSetComparer.Compare(expected, actual, ordered);

        Assert.Equal(match, diff.IsMatch);
        Assert.Equal(match, diff.Message is null);
    }

    [Fact]
    public void The_diff_names_the_missing_and_unexpected_rows()
    {
        var diff = ResultSetComparer.Compare(
            """[{"name": "Ann"}, {"name": "Bo"}, {"name": "Bo"}, {"name": "Cy"}]""",
            """[{"name": "Bo"}, {"name": "Dee"}, {"name": "Ann"}]""",
            ordered: false);

        Assert.Equal([2, 3], diff.MissingRows);
        Assert.Equal([1], diff.UnexpectedRows);
        Assert.Equal("2 rows expected are missing and 1 row isn't expected (expected 4 rows, got 3).", diff.Message);
    }

    [Fact]
    public void No_rows_means_every_expected_row_is_missing_not_that_the_columns_are_wrong()
    {
        var diff = ResultSetComparer.Compare("""[{"name": "Bowl"}, {"name": "Mat"}]""", "[]", ordered: false);

        Assert.True(diff.ColumnsMatch);
        Assert.Equal([0, 1], diff.MissingRows);
        Assert.Equal("The query returned no rows; expected 2 rows.", diff.Message);
    }

    [Fact]
    public void A_wrong_column_is_explained_before_any_row()
    {
        var diff = ResultSetComparer.Compare("""[{"total_spent": 1}]""", """[{"spent": 1}]""", ordered: false);

        Assert.False(diff.ColumnsMatch);
        Assert.Equal("Expected a column `total_spent`, but the result has `spent`. Name each column with AS to match the statement.", diff.Message);
    }

    [Theory]
    [InlineData("{}", "array of row objects")]
    [InlineData("[1, 2]", "must be an object")]
    [InlineData("""[{"a": 1}, {"b": 1}]""", "different columns")]
    [InlineData("""[{"a": [1]}]""", "a result value is")]
    [InlineData("""[{"a": 1, "A": 2}]""", "twice")]
    [InlineData("""[{}]""", "no columns")]
    [InlineData("nope", "isn't valid JSON")]
    public void An_expected_output_that_isnt_a_result_set_is_refused(string json, string message)
    {
        Assert.Contains(ResultSetComparer.ValidateExpected(json), e => e.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void A_valid_relational_problem_validates()
    {
        Assert.Empty(ProblemValidator.Validate(SqlProblem(), VerificationProfile.Relational));
    }

    [Fact]
    public void A_relational_problem_needs_its_evidence_and_nothing_from_the_other_profiles()
    {
        var problem = SqlProblem();
        problem.AlternativeSolution = null;
        problem.PlausibleMistakes = [new PlausibleMistake("SELECT 1", "only one")];
        problem.PlainSolution = "SELECT 2";
        problem.AnswerRules = AnswerRules.NoLoops;
        problem.Comparison = ComparisonMode.Tolerance;

        var errors = ProblemValidator.Validate(problem, VerificationProfile.Relational);

        Assert.Contains(errors, e => e.Contains("Alternative Solution", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("2–4 Plausible Mistakes", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("no Plain Solution", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("no Answer Rules", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("Unordered", StringComparison.Ordinal));
    }

    [Fact]
    public void A_relational_problems_test_cases_are_checked_against_its_schema()
    {
        var problem = SqlProblem();
        problem.TestCases[1].InputJson = """{"Customers": [{"id": 1}], "Orders": []}""";
        problem.TestCases[1].ExpectedJson = """[{"other": 1}]""";

        var errors = ProblemValidator.Validate(problem, VerificationProfile.Relational);

        Assert.Contains(errors, e => e.StartsWith("Test Case 2: ", StringComparison.Ordinal) && e.Contains("'name' is missing", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("differ from the other Test Cases'", StringComparison.Ordinal));
    }

    [Fact]
    public void A_schema_belongs_only_to_the_sql_problem_set()
    {
        var problem = SqlProblem();

        Assert.Contains(ProblemValidator.Validate(problem, VerificationProfile.Fluency), e => e.Contains("only for SQL problems", StringComparison.Ordinal));
        Assert.Contains(ProblemValidator.Validate(problem, VerificationProfile.Algorithmic), e => e.Contains("only for SQL problems", StringComparison.Ordinal));
    }

    [Fact]
    public void A_bad_schema_is_reported_once_not_as_a_flood_of_case_errors()
    {
        var problem = SqlProblem();
        problem.Schema = "CREATE TABLE Customers (id money);";

        var errors = ProblemValidator.Validate(problem, VerificationProfile.Relational);

        Assert.Single(errors, e => e.StartsWith("Schema: ", StringComparison.Ordinal));
        Assert.DoesNotContain(errors, e => e.StartsWith("Test Case", StringComparison.Ordinal));
    }

    internal static Problem SqlProblem() => new()
    {
        Slug = "spend",
        Title = "Spend",
        StatementMarkdown = "Each customer's total.",
        Signature = ProblemSignature.SqlQuery,
        Schema = Shop,
        Comparison = ComparisonMode.Unordered,
        ReferenceSolution = "SELECT c.name, COALESCE(SUM(o.amount), 0) AS total FROM Customers c LEFT JOIN Orders o ON o.customer_id = c.id GROUP BY c.id, c.name",
        AlternativeSolution = "SELECT c.name, (SELECT COALESCE(SUM(amount), 0) FROM Orders o WHERE o.customer_id = c.id) AS total FROM Customers c",
        PlausibleMistakes =
        [
            new("SELECT c.name, SUM(o.amount) AS total FROM Customers c JOIN Orders o ON o.customer_id = c.id GROUP BY c.name", "An inner join drops customers with no orders."),
            new("SELECT c.name, SUM(o.amount) AS total FROM Customers c LEFT JOIN Orders o ON o.customer_id = c.id GROUP BY c.id, c.name", "SUM over no rows is NULL, not 0."),
        ],
        ExpectedMinutes = 10,
        TimeLimitMs = 2000,
        Patterns = [new ProblemPattern { PatternId = 1, Position = 0 }],
        TestCases =
        [
            new TestCase { Order = 1, InputJson = """{"Customers": [{"id": 1, "name": "Ann", "city": null}], "Orders": []}""", ExpectedJson = """[{"name": "Ann", "total": 0}]""" },
            new TestCase { Order = 2, InputJson = """{"Customers": [], "Orders": []}""", ExpectedJson = "[]", IsHidden = true },
        ],
    };
}
