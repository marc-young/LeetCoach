using System.Diagnostics;
using LeetCoach.Core.Judging;
using LeetCoach.Infrastructure.Judging.Sql;
using Microsoft.Data.SqlClient;
using Microsoft.Data.SqlClient.Diagnostics;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>
/// The SQL judge against real SQL Server LocalDB (spec §13.3–13.5): what it accepts, how it compares, and that nothing a
/// query does — wrong statements, runaway recursion, cross joins, bad data, a stopped server — escapes as an exception.
/// </summary>
public sealed class SqlJudgeTests
{
    private const string Shop = """
        CREATE TABLE Customers (
            id int PRIMARY KEY,
            name nvarchar(50) NOT NULL,
            city nvarchar(50) NULL
        );
        CREATE TABLE Orders (
            id int PRIMARY KEY,
            customer_id int NOT NULL REFERENCES Customers(id),
            amount decimal(10,2) NOT NULL,
            placed_on date NOT NULL
        );
        """;

    private const string Data = """
        {"Customers": [{"id": 1, "name": "Ann", "city": "Leeds"}, {"id": 2, "name": "Bo", "city": null}, {"id": 3, "name": "Cy", "city": "York"}],
         "Orders": [{"id": 10, "customer_id": 1, "amount": 100, "placed_on": "2024-03-01"},
                    {"id": 11, "customer_id": 1, "amount": 50.5, "placed_on": "2024-03-02"},
                    {"id": 12, "customer_id": 2, "amount": 20, "placed_on": "2024-03-02"}]}
        """;

    private const string Totals = """[{"name": "Ann", "total": 150.50}, {"name": "Bo", "total": 20}, {"name": "Cy", "total": 0}]""";

    private const string TotalsQuery = """
        SELECT c.name, COALESCE(SUM(o.amount), 0) AS total
        FROM Customers c LEFT JOIN Orders o ON o.customer_id = c.id
        GROUP BY c.id, c.name
        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_correct_query_passes_whatever_its_row_and_column_order()
    {
        SqlJudge.SkipUnlessAvailable();
        const string reordered = """
            SELECT COALESCE(SUM(o.amount), 0) AS TOTAL, c.name AS Name
            FROM Customers c LEFT JOIN Orders o ON o.customer_id = c.id
            GROUP BY c.id, c.name
            ORDER BY c.name DESC
            """;

        var result = await SqlJudge.Create().RunAsync(SqlJudge.Request(Shop, reordered, [SqlJudge.Case(Data, Totals)]), Token);

        Assert.True(result.AllPassed, Describe(result));
    }

    [Fact]
    public async Task A_missed_left_join_loses_rows_and_the_message_says_which()
    {
        SqlJudge.SkipUnlessAvailable();
        const string inner = "SELECT c.name, SUM(o.amount) AS total FROM Customers c JOIN Orders o ON o.customer_id = c.id GROUP BY c.name";

        var result = await SqlJudge.Create().RunAsync(SqlJudge.Request(Shop, inner, [SqlJudge.Case(Data, Totals)]), Token);

        var failure = Assert.Single(result.Cases);
        Assert.Equal(CaseVerdict.WrongAnswer, failure.Verdict);
        Assert.Equal("1 row expected is missing (expected 3 rows, got 2).", failure.Message);
        var diff = ResultSetComparer.Compare(failure.ExpectedDisplay, failure.ActualJson, ordered: false);
        Assert.Equal([2], diff.MissingRows);
    }

    [Fact]
    public async Task Ordered_problems_check_the_order_and_unordered_ones_do_not()
    {
        SqlJudge.SkipUnlessAvailable();
        const string expected = """[{"name": "Ann"}, {"name": "Bo"}, {"name": "Cy"}]""";
        var judge = SqlJudge.Create();

        var unordered = await judge.RunAsync(SqlJudge.Request(Shop, "SELECT name FROM Customers ORDER BY name DESC", [SqlJudge.Case(Data, expected)]), Token);
        var wrongOrder = await judge.RunAsync(SqlJudge.Request(Shop, "SELECT name FROM Customers ORDER BY name DESC", [SqlJudge.Case(Data, expected)], ordered: true), Token);
        var rightOrder = await judge.RunAsync(SqlJudge.Request(Shop, "SELECT name FROM Customers ORDER BY name", [SqlJudge.Case(Data, expected)], ordered: true), Token);

        Assert.True(unordered.AllPassed, Describe(unordered));
        Assert.Contains("not in the order", wrongOrder.Cases[0].Message, StringComparison.Ordinal);
        Assert.True(rightOrder.AllPassed, Describe(rightOrder));
    }

    [Theory]
    [InlineData("SELECT c.name, SUM(o.amount) FROM Customers c JOIN Orders o ON o.customer_id = c.id GROUP BY c.name", "Column 2 has no name")]
    [InlineData("SELECT name, name FROM Customers", "Two columns are named `name`")]
    [InlineData("SELECT name AS customer, 0 AS total FROM Customers", "Expected a column `name`, but the result has `customer`, `total`.")]
    [InlineData("SELECT name, 0 AS total, city FROM Customers", "an extra column `city`")]
    public async Task Column_names_are_part_of_the_answer(string query, string message)
    {
        SqlJudge.SkipUnlessAvailable();

        var result = await SqlJudge.Create().RunAsync(SqlJudge.Request(Shop, query, [SqlJudge.Case(Data, Totals)]), Token);

        Assert.Equal(CaseVerdict.WrongAnswer, result.Cases[0].Verdict);
        Assert.Contains(message, result.Cases[0].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DELETE FROM Orders", 1, "not DELETE")]
    [InlineData("SELECT * FROM Customers;\nDROP TABLE Orders", 2, "second statement (DROP)")]
    [InlineData("SELECT name INTO Copy FROM Customers", 1, "SELECT … INTO creates a table")]
    [InlineData("DECLARE @x int = 1; SELECT @x AS x", 1, "not DECLARE")]
    [InlineData("SELECT @n = name FROM Customers", 1, "assigns a variable")]
    [InlineData("SELECT 1 AS x\nGO\nSELECT 2 AS x", 2, "GO splits the code")]
    [InlineData("-- just a comment", 1, "only comments")]
    [InlineData("EXEC sp_who", 1, "not EXEC")]
    [InlineData("WITH t AS (SELECT 1 AS x) DELETE FROM Orders", 1, "not WITH")]
    [InlineData(@"SELECT x.* FROM OPENROWSET(BULK 'C:\Windows\win.ini', SINGLE_CLOB) AS x", 1, "OPENROWSET reads data from outside the database")]
    [InlineData("SELECT name\nFROM Customers\nFOR JSON PATH", 3, "FOR JSON turns the result into one text value")]
    [InlineData("SELEC 1", 1, "SELEC isn't a T-SQL keyword")]
    [InlineData("SET LANGUAGE French;\nSELECT name FROM Customers", 1, "not SET")]
    public async Task Anything_but_one_query_is_refused_before_it_runs(string query, int line, string message)
    {
        // No server needed: the check runs first.
        var result = await SqlJudge.Create().RunAsync(SqlJudge.Request(Shop, query, [SqlJudge.Case(Data, Totals)]), Token);

        Assert.Equal(RunStatus.CompileError, result.Status);
        var diagnostic = result.Diagnostics.First(d => d.Id == "LC0201");
        Assert.Equal(line, diagnostic.Line);
        Assert.Contains(message, diagnostic.Message, StringComparison.Ordinal);
        Assert.Empty(result.Cases);
    }

    [Fact]
    public async Task A_syntax_error_is_marked_where_the_parser_stopped()
    {
        var result = await SqlJudge.Create().RunAsync(SqlJudge.Request(Shop, "SELECT name\nFROM Customers\nWHERE city = 'Leeds' AND", [SqlJudge.Case(Data, Totals)]), Token);

        Assert.Equal(RunStatus.CompileError, result.Status);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.StartsWith("SQL", diagnostic.Id, StringComparison.Ordinal);
        Assert.Equal(3, diagnostic.Line);
    }

    [Fact]
    public async Task Errors_the_server_raises_are_runtime_errors_on_their_line()
    {
        SqlJudge.SkipUnlessAvailable();
        var judge = SqlJudge.Create();

        var divide = await judge.RunAsync(SqlJudge.Request(Shop, "SELECT name,\n  1 / (id - 2) AS total\nFROM Customers", [SqlJudge.Case(Data, Totals)]), Token);
        var unknown = await judge.RunAsync(SqlJudge.Request(Shop, "SELECT nmae AS name, 0 AS total\nFROM Customers", [SqlJudge.Case(Data, Totals)]), Token);

        Assert.Equal(CaseVerdict.RuntimeError, divide.Cases[0].Verdict);
        Assert.Equal("Msg 8134", divide.Cases[0].Error!.Type);
        Assert.Contains("Divide by zero", divide.Cases[0].Error!.Message, StringComparison.Ordinal);
        Assert.Contains("NULLIF", divide.Cases[0].Error!.Message, StringComparison.Ordinal);

        // SQL Server reports the line the statement starts on: misleading for a multi-line query, so it is dropped.
        Assert.Null(divide.Cases[0].Error!.Line);
        Assert.Equal("Msg 207", unknown.Cases[0].Error!.Type);
        Assert.Contains("nmae", unknown.Cases[0].Error!.Message, StringComparison.Ordinal);
        Assert.Equal(1, unknown.Cases[0].Error!.Line);
    }

    [Theory]
    [InlineData("WITH t AS (\n  SELECT c.name, o.amount\n  FROM Customers c JOIN Orders o ON o.customer_id = c.id\n)\nSELECT name, SUM(amout) AS total\nFROM t GROUP BY name", 5, "amout")]
    [InlineData("SELECT c.name, 0 AS total\nFROM Customers c\nJOIN Orders o ON o.customer_id = c.id\nWHERE id > 0", 4, "id")]
    [InlineData("SELECT c.name, SUM(o.amount) AS total\nFROM Customers c\nJOIN Orders o ON o.customer_id = c.id\nGROUP BY c.name\nHAVING x.total > 0", 5, "x.total")]
    [InlineData("SELECT name, 0 AS total\nFROM [Customer]", 2, "Customer")]
    public async Task An_unknown_or_ambiguous_name_is_reported_on_the_line_it_appears(string query, int line, string name)
    {
        SqlJudge.SkipUnlessAvailable();

        var result = await SqlJudge.Create().RunAsync(SqlJudge.Request(Shop, query, [SqlJudge.Case(Data, Totals)]), Token);

        var error = result.Cases[0].Error!;
        Assert.Contains(name, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(line, error.Line);
    }

    [Fact]
    public async Task Exhausted_recursion_says_how_to_allow_more()
    {
        SqlJudge.SkipUnlessAvailable();
        const string deep = "WITH n AS (SELECT 1 AS i UNION ALL SELECT i + 1 FROM n WHERE i < 150) SELECT MAX(i) AS name, 0 AS total FROM n";

        var limited = await SqlJudge.Create().RunAsync(SqlJudge.Request(Shop, deep, [SqlJudge.Case(Data, Totals)]), Token);
        var allowed = await SqlJudge.Create().RunAsync(SqlJudge.Request(Shop, deep + " OPTION (MAXRECURSION 200)", [SqlJudge.Case(Data, """[{"name": 150, "total": 0}]""")]), Token);

        Assert.Equal("Msg 530", limited.Cases[0].Error!.Type);
        Assert.Contains("OPTION (MAXRECURSION n)", limited.Cases[0].Error!.Message, StringComparison.Ordinal);
        Assert.True(allowed.AllPassed, Describe(allowed));
    }

    [Fact]
    public async Task Money_results_compare_by_value_and_clr_types_ask_for_text()
    {
        SqlJudge.SkipUnlessAvailable();
        var judge = SqlJudge.Create();
        const string money = "SELECT c.name, CAST(COALESCE(SUM(o.amount), 0) AS money) AS total FROM Customers c LEFT JOIN Orders o ON o.customer_id = c.id GROUP BY c.id, c.name";
        const string small = "SELECT c.name, CAST(COALESCE(SUM(o.amount), 0) AS smallmoney) AS total FROM Customers c LEFT JOIN Orders o ON o.customer_id = c.id GROUP BY c.id, c.name";
        const string tree = "SELECT name, hierarchyid::GetRoot() AS total FROM Customers";

        var asMoney = await judge.RunAsync(SqlJudge.Request(Shop, money, [SqlJudge.Case(Data, Totals)]), Token);
        var asSmall = await judge.RunAsync(SqlJudge.Request(Shop, small, [SqlJudge.Case(Data, Totals)]), Token);
        var asTree = await judge.RunAsync(SqlJudge.Request(Shop, tree, [SqlJudge.Case(Data, Totals)]), Token);

        Assert.True(asMoney.AllPassed, Describe(asMoney));
        Assert.True(asSmall.AllPassed, Describe(asSmall));
        Assert.Equal(RunStatus.Completed, asTree.Status);
        Assert.Equal(CaseVerdict.RuntimeError, asTree.Cases[0].Verdict);
        Assert.Contains("CAST(total AS nvarchar", asTree.Cases[0].Error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Language_and_date_settings_are_the_judges_not_the_servers()
    {
        SqlJudge.SkipUnlessAvailable();
        const string query = "SELECT DATENAME(weekday, CAST('2024-03-01' AS date)) + ' ' + DATENAME(month, CAST('2024-03-01' AS date)) AS name, DATEPART(weekday, CAST('2024-03-03' AS date)) + MONTH(CAST('02/01/2024' AS datetime2)) AS total";

        var result = await SqlJudge.Create().RunAsync(SqlJudge.Request(Shop, query, [SqlJudge.Case(Data, """[{"name": "Friday March", "total": 3}]""")]), Token);

        // Sunday is day 1 (DATEFIRST 7) and 02/01 is the first of February (DATEFORMAT mdy), on every machine.
        Assert.True(result.AllPassed, Describe(result));
    }

    [Fact]
    public async Task Runaway_queries_stop_at_the_time_limit_or_the_row_limit()
    {
        SqlJudge.SkipUnlessAvailable();
        var judge = SqlJudge.Create();
        const string endless = "WITH n AS (SELECT 1 AS i UNION ALL SELECT i + 1 FROM n) SELECT COUNT(*) AS name, 0 AS total FROM n OPTION (MAXRECURSION 0)";
        const string limited = "WITH n AS (SELECT 1 AS i UNION ALL SELECT i + 1 FROM n) SELECT i AS name, 0 AS total FROM n";
        const string crossJoin = "SELECT a.name, 0 AS total FROM sys.all_objects a CROSS JOIN sys.all_objects b";

        var stopwatch = Stopwatch.StartNew();
        var timedOut = await judge.RunAsync(SqlJudge.Request(Shop, endless, [SqlJudge.Case(Data, Totals)], timeLimitMs: 1_000), Token);
        var timedOutAfter = stopwatch.Elapsed;
        var recursion = await judge.RunAsync(SqlJudge.Request(Shop, limited, [SqlJudge.Case(Data, Totals)]), Token);
        var tooMany = await judge.RunAsync(SqlJudge.Request(Shop, crossJoin, [SqlJudge.Case(Data, Totals)]), Token);

        Assert.Equal(CaseVerdict.TimeLimitExceeded, timedOut.Cases[0].Verdict);
        Assert.True(timedOutAfter < TimeSpan.FromSeconds(10), $"The time limit took {timedOutAfter} to stop the query.");
        Assert.Equal("Msg 530", recursion.Cases[0].Error?.Type);
        Assert.Equal(CaseVerdict.WrongAnswer, tooMany.Cases[0].Verdict);
        Assert.Contains("more than 5,000 rows", tooMany.Cases[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Values_compare_by_meaning_nulls_numbers_dates_and_bits()
    {
        SqlJudge.SkipUnlessAvailable();
        const string schema = "CREATE TABLE T (id int PRIMARY KEY, d date NULL, t datetime2(0) NOT NULL, x decimal(6,2) NOT NULL, f float NOT NULL, ok bit NOT NULL, at time(0) NOT NULL);";
        const string input = """{"T": [{"id": 1, "d": null, "t": "2024-03-01T09:30:00", "x": 150, "f": 0.1, "ok": true, "at": "07:15:00"}]}""";
        const string expected = """[{"d": null, "t": "2024-03-01T09:30:00", "x": 150.00, "f": 0.3, "ok": true, "at": "07:15:00", "day": "2024-03-01"}]""";

        var result = await SqlJudge.Create().RunAsync(
            SqlJudge.Request(schema, "SELECT d, t, x, f + 0.2 AS f, ok, at, CAST(t AS date) AS day FROM T", [SqlJudge.Case(input, expected)]), Token);

        Assert.True(result.AllPassed, Describe(result));
    }

    [Fact]
    public async Task Rows_that_reference_their_own_table_load_in_any_order()
    {
        SqlJudge.SkipUnlessAvailable();
        const string schema = "CREATE TABLE Staff (id int PRIMARY KEY, name nvarchar(20) NOT NULL, manager_id int NULL REFERENCES Staff(id));";
        const string input = """{"Staff": [{"id": 2, "name": "Bo", "manager_id": 1}, {"id": 1, "name": "Ann", "manager_id": null}]}""";

        var result = await SqlJudge.Create().RunAsync(
            SqlJudge.Request(schema, "SELECT s.name, m.name AS manager FROM Staff s LEFT JOIN Staff m ON m.id = s.manager_id", [SqlJudge.Case(input, """[{"name":"Ann","manager":null},{"name":"Bo","manager":"Ann"}]""")]),
            Token);

        Assert.True(result.AllPassed, Describe(result));
    }

    [Theory]
    [InlineData("""{"Customers": [{"id": 1, "name": "Ann", "city": null}, {"id": 1, "name": "Bo", "city": null}], "Orders": []}""", "constraints")]
    [InlineData("""{"Customers": [], "Orders": [{"id": 1, "customer_id": 9, "amount": 1, "placed_on": "2024-01-01"}]}""", "constraints")]
    [InlineData("""{"Customers": [{"id": 1, "nmae": "Ann", "city": null}], "Orders": []}""", "no column 'nmae'")]
    [InlineData("""{"Customers": [{"id": 1, "name": null, "city": null}], "Orders": []}""", "NOT NULL")]
    [InlineData("""{"Customers": []}""", "The table 'Orders' is missing")]
    [InlineData("""not json""", "isn't valid JSON")]
    [InlineData("""{"Customers": [{"id": 1, "name": "Ann", "city": null}], "Orders": [{"id": 1, "customer_id": 1, "amount": 1.234, "placed_on": "2024-01-01"}]}""", "decimal place")]
    public async Task Custom_input_that_cant_exist_is_invalid_input_not_a_crash(string input, string message)
    {
        SqlJudge.SkipUnlessAvailable();

        var result = await SqlJudge.Create().RunAsync(SqlJudge.Request(Shop, TotalsQuery, [SqlJudge.Case(input, expected: null)]), Token);

        Assert.Equal(RunStatus.Completed, result.Status);
        var custom = Assert.Single(result.Cases);
        Assert.Equal(CaseVerdict.InvalidInput, custom.Verdict);
        Assert.Contains(message, custom.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_custom_input_shows_the_rows_without_judging_them()
    {
        SqlJudge.SkipUnlessAvailable();

        var result = await SqlJudge.Create().RunAsync(SqlJudge.Request(Shop, TotalsQuery, [SqlJudge.Case(Data, expected: null)]), Token);

        var custom = Assert.Single(result.Cases);
        Assert.Equal(CaseVerdict.Executed, custom.Verdict);
        Assert.Equal(3, ResultSetComparer.Read(custom.ActualJson)!.Rows.Count);
    }

    [Fact]
    public async Task Each_case_starts_from_its_own_rows_and_submit_stops_at_the_first_failure()
    {
        SqlJudge.SkipUnlessAvailable();
        const string one = """{"Customers": [{"id": 1, "name": "Ann", "city": null}], "Orders": []}""";
        const string none = """{"Customers": [], "Orders": []}""";
        var cases = new[]
        {
            SqlJudge.Case(one, """[{"n": 1}]"""),
            SqlJudge.Case(none, """[{"n": 0}]"""),
            SqlJudge.Case(one, """[{"n": 5}]""", hidden: true),
            SqlJudge.Case(none, """[{"n": 0}]""", hidden: true),
        };
        var judge = SqlJudge.Create();

        var run = await judge.RunAsync(SqlJudge.Request(Shop, "SELECT COUNT(*) AS n FROM Customers", cases), Token);
        var submit = await judge.RunAsync(SqlJudge.Request(Shop, "SELECT COUNT(*) AS n FROM Customers", cases, RunMode.Submit), Token);

        Assert.Equal([CaseVerdict.Passed, CaseVerdict.Passed, CaseVerdict.WrongAnswer, CaseVerdict.Passed], run.Cases.Select(c => c.Verdict));
        Assert.Equal(3, submit.Cases.Count);
        Assert.False(submit.AllPassed);
    }

    [Fact]
    public async Task No_scratch_database_outlives_its_run_even_when_cancelled()
    {
        SqlJudge.SkipUnlessAvailable();
        var judge = SqlJudge.Create();
        await judge.RunAsync(SqlJudge.Request(Shop, TotalsQuery, [SqlJudge.Case(Data, Totals)]), Token);

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var run = judge.RunAsync(
            SqlJudge.Request(Shop, "WITH n AS (SELECT 1 AS i UNION ALL SELECT i + 1 FROM n) SELECT COUNT(*) AS n FROM n OPTION (MAXRECURSION 0)", [SqlJudge.Case(Data, Totals)], timeLimitMs: 30_000),
            cancel.Token);
        var name = await RunningQueryDatabaseAsync(run);
        cancel.Cancel();
        var cancelled = await run;

        Assert.Equal(RunStatus.InternalError, cancelled.Status);
        Assert.False(await DatabaseExistsAsync(name), $"{name} outlived its cancelled run.");
    }

    [Theory]
    [InlineData("CREATE DATABASE")]
    [InlineData("CREATE TABLE")]
    public async Task No_scratch_database_outlives_a_run_cancelled_during_setup(string step)
    {
        SqlJudge.SkipUnlessAvailable();
        var judge = SqlJudge.Create();
        await judge.RunAsync(SqlJudge.Request(Shop, TotalsQuery, [SqlJudge.Case(Data, Totals)]), Token);

        // The cancel is made from SqlClient's own "command starting" event, so it lands inside that setup step every time,
        // not only when a timer happens to fall there. By CREATE TABLE the database exists and must be dropped.
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        string? name = null;
        using var commands = SqlCommandsOfThisProcess.Watch(command =>
        {
            if (command.CommandText.StartsWith("CREATE DATABASE ", StringComparison.Ordinal))
            {
                var at = command.CommandText.IndexOf(SqlServerHost.DatabasePrefix, StringComparison.Ordinal);
                name = command.CommandText[at..(at + SqlServerHost.DatabasePrefix.Length + 32)];
            }

            if (command.CommandText.StartsWith(step, StringComparison.Ordinal))
            {
                cancel.Cancel();
            }
        });
        var cancelled = await judge.RunAsync(SqlJudge.Request(Shop, TotalsQuery, [SqlJudge.Case(Data, Totals)]), cancel.Token);

        Assert.True(cancel.IsCancellationRequested, $"The run never reached {step}.");
        Assert.NotNull(name);
        Assert.Equal(RunStatus.InternalError, cancelled.Status);
        Assert.False(await DatabaseExistsAsync(name), $"{name} outlived its cancelled run.");
    }

    [Fact]
    public async Task A_stopped_server_is_started_again_by_the_next_run()
    {
        SqlJudge.SkipUnlessAvailable();
        await using var restartLock = await SqlJudge.TakeRestartLockAsync(Token);
        using var host = SqlJudge.CreateHost(SqlJudge.RestartInstance);
        var judge = SqlJudge.Create(host);
        Assert.True((await judge.RunAsync(SqlJudge.Request(Shop, TotalsQuery, [SqlJudge.Case(Data, Totals)]), Token)).AllPassed);

        using (var stop = Process.Start(new ProcessStartInfo("SqlLocalDB.exe", ["stop", SqlJudge.RestartInstance, "-k"]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!)
        {
            await stop.WaitForExitAsync(Token);
        }

        var after = await judge.RunAsync(SqlJudge.Request(Shop, TotalsQuery, [SqlJudge.Case(Data, Totals)]), Token);

        Assert.True(after.AllPassed, Describe(after));
    }

    /// <summary>
    /// The scratch database this process's query is running in, once the Run's query has reached the server. Other test
    /// runs may share the LocalDB instance and create judge databases of their own at the same time, so a cancelled Run
    /// is followed by its own database, not by comparing the instance's databases before and after.
    /// </summary>
    private static async Task<string> RunningQueryDatabaseAsync(Task<RunResult> run)
    {
        var master = await SqlJudge.Host.GetMasterConnectionStringAsync(Token);
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync(Token);
        await using var query = connection.CreateCommand();
        query.CommandText = """
            SELECT TOP (1) DB_NAME(r.database_id)
            FROM sys.dm_exec_requests r
            JOIN sys.dm_exec_sessions s ON s.session_id = r.session_id
            WHERE s.host_process_id = @process AND r.command = 'SELECT' AND DB_NAME(r.database_id) LIKE 'LeetCoach[_]Judge[_]%'
            """;
        query.Parameters.AddWithValue("@process", Environment.ProcessId);
        var waited = Stopwatch.StartNew();
        while (!run.IsCompleted && waited.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (await query.ExecuteScalarAsync(Token) is string name)
            {
                return name;
            }

            await Task.Delay(10, Token);
        }

        Assert.Fail($"The run's query never started: {Describe(await run)}");
        return "";
    }

    private static async Task<bool> DatabaseExistsAsync(string name)
    {
        var master = await SqlJudge.Host.GetMasterConnectionStringAsync(Token);
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT DB_ID(@name)";
        command.Parameters.AddWithValue("@name", name);
        return await command.ExecuteScalarAsync(Token) is not DBNull;
    }

    private static string Describe(RunResult result) =>
        $"{result.Status} {result.InternalError} {string.Join("; ", result.Diagnostics.Select(d => d.Message))} "
        + string.Join("; ", result.Cases.Select(c => $"{c.Label} {c.Verdict} {c.Message} {c.Error?.Type} {c.Error?.Message} expected={c.ExpectedDisplay} actual={c.ActualDisplay}"));

    /// <summary>
    /// Every SqlClient command this process starts, seen through SqlClient's diagnostic events on the thread that starts it,
    /// before it is sent. Tests in this assembly run one at a time, so the commands are the test's own Run's.
    /// </summary>
    private sealed class SqlCommandsOfThisProcess(Action<SqlCommand> onStarting) : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly List<IDisposable> _subscriptions = [];

        public static SqlCommandsOfThisProcess Watch(Action<SqlCommand> onStarting)
        {
            var watcher = new SqlCommandsOfThisProcess(onStarting);
            var all = DiagnosticListener.AllListeners.Subscribe(watcher);
            lock (watcher._subscriptions)
            {
                watcher._subscriptions.Add(all);
            }

            return watcher;
        }

        public void OnNext(DiagnosticListener value)
        {
            if (value.Name == "SqlClientDiagnosticListener")
            {
                lock (_subscriptions)
                {
                    _subscriptions.Add(value.Subscribe(this));
                }
            }
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (value.Value is SqlClientCommandBefore starting)
            {
                onStarting(starting.Command);
            }
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }

        public void Dispose()
        {
            lock (_subscriptions)
            {
                _subscriptions.ForEach(s => s.Dispose());
            }
        }
    }
}
