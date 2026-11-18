using System.Data;
using System.Data.SqlTypes;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace LeetCoach.Infrastructure.Judging.Sql;

/// <summary>
/// Judges SQL answers against SQL Server (spec §13.3). The query is checked before anything runs
/// (<see cref="SqlQueryChecker"/>). Each Run or Submit gets a scratch database built from the Problem's schema and dropped
/// afterwards; each case inserts its rows in a transaction, runs the query under the Time Limit, reads at most
/// <see cref="MaxRows"/> rows and rolls back. Results are compared by <see cref="ResultSetComparer"/> (spec §13.5).
/// Everything the query does is reported as a verdict; only the server failing, or the Problem's own data, is an internal error.
/// </summary>
internal sealed partial class SqlQueryRunner(SqlServerHost host, JudgeGate gate, ILogger<SqlQueryRunner> logger) : ICodeRunner
{
    /// <summary>More rows than any expected result: an accidental cross join is reported, not read forever.</summary>
    public const int MaxRows = 5_000;

    /// <summary>A bound on the result's size in characters, for the same reason.</summary>
    public const int MaxOutputChars = 2_000_000;

    /// <summary>Rows shown on screen; the comparison always sees them all.</summary>
    public const int DisplayRows = 200;

    private const int DisplayInputChars = 20_000;

    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(30);

    public async Task<RunResult> RunAsync(RunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var stopwatch = Stopwatch.StartNew();
        var total = request.Cases.Count;
        var schema = SqlSchema.Parse(request.Schema);
        if (!schema.IsValid)
        {
            return RunResult.Internal($"The problem's tables are invalid: {string.Join(" ", schema.Errors)}", total, stopwatch.Elapsed);
        }

        var diagnostics = SqlQueryChecker.Check(request.UserCode);
        if (diagnostics.Count > 0)
        {
            return RunResult.CompileFailed(diagnostics, total, stopwatch.Elapsed);
        }

        if (!await gate.EnterAsync(cancellationToken))
        {
            return RunResult.Internal("The run was cancelled.", total, stopwatch.Elapsed);
        }

        try
        {
            return await RunCoreAsync(request, schema, stopwatch, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return RunResult.Internal("The run was cancelled.", total, stopwatch.Elapsed);
        }
        catch (SqlServerUnavailableException ex)
        {
            return RunResult.Internal(ex.Message, total, stopwatch.Elapsed);
        }
        catch (SqlException ex)
        {
            // The server, not the query: start it again next time.
            host.Invalidate();
            LogServerFailed(ex);
            return RunResult.Internal($"SQL Server failed while running the cases ({ex.Message}). Your query wasn't at fault; try again.", total, stopwatch.Elapsed);
        }
        catch (Exception ex)
        {
            LogRunFailed(ex);
            return RunResult.Internal($"The SQL judge failed unexpectedly ({ex.GetType().Name}). Your query wasn't at fault; try again.", total, stopwatch.Elapsed);
        }
        finally
        {
            gate.Exit();
        }
    }

    private async Task<RunResult> RunCoreAsync(RunRequest request, SqlSchema schema, Stopwatch stopwatch, CancellationToken cancellationToken)
    {
        var total = request.Cases.Count;
        var master = await OpenMasterAsync(cancellationToken);
        var name = SqlDatabase.NewName();
        try
        {
            await using (var connection = new SqlConnection(master))
            {
                await connection.OpenAsync(cancellationToken);
                await SqlDatabase.CreateAsync(connection, name, cancellationToken);
            }

            var database = SqlServerHost.ForDatabase(master, name);
            await using (var connection = new SqlConnection(database))
            {
                await connection.OpenAsync(cancellationToken);
                try
                {
                    await SqlDatabase.CreateTablesAsync(connection, schema, cancellationToken);
                }
                catch (SqlException ex) when (!IsServerFailure(ex, connection))
                {
                    return RunResult.Internal($"SQL Server refused the problem's tables: {ex.Message}", total, stopwatch.Elapsed);
                }
            }

            var results = new List<CaseResult>(total);
            for (var index = 0; index < total; index++)
            {
                var result = await RunCaseAsync(database, schema, request, index, cancellationToken);
                results.Add(result);
                if (request.Mode == RunMode.Submit && result.IsFailure)
                {
                    break;
                }
            }

            return new RunResult(RunStatus.Completed, [], results, total, null, stopwatch.Elapsed);
        }
        finally
        {
            await DropQuietlyAsync(master, name);
        }
    }

    /// <summary>The master connection string, restarting the server once if the first connection fails (LocalDB may have stopped).</summary>
    private async Task<string> OpenMasterAsync(CancellationToken cancellationToken)
    {
        var master = await host.GetMasterConnectionStringAsync(cancellationToken);
        try
        {
            // A query, not just an open: a pooled connection to an instance that has since stopped still "opens".
            await using var probe = new SqlConnection(master);
            await probe.OpenAsync(cancellationToken);
            await using var command = probe.CreateCommand();
            command.CommandText = "SELECT 1";
            await command.ExecuteScalarAsync(cancellationToken);
            return master;
        }
        catch (SqlException ex)
        {
            LogReconnecting(ex);
            SqlConnection.ClearAllPools();
            host.Invalidate();
            return await host.GetMasterConnectionStringAsync(cancellationToken);
        }
    }

    private async Task DropQuietlyAsync(string master, string name)
    {
        try
        {
            using var timeout = new CancellationTokenSource(CleanupTimeout);
            await using var connection = new SqlConnection(master);
            await connection.OpenAsync(timeout.Token);
            await SqlDatabase.DropAsync(connection, name, timeout.Token);
        }
        catch (Exception ex) when (ex is SqlException or OperationCanceledException or InvalidOperationException)
        {
            // It is dropped as a leftover the next time the server starts.
            LogDropFailed(ex, name);
        }
    }

    private static async Task<CaseResult> RunCaseAsync(string database, SqlSchema schema, RunRequest request, int index, CancellationToken cancellationToken)
    {
        var runCase = request.Cases[index];
        var input = DisplayInput(runCase.InputJson);
        var data = SqlTestData.Parse(schema, runCase.InputJson);
        if (!data.IsValid)
        {
            return InvalidData(runCase, index, input, string.Join(" ", data.Errors));
        }

        await using var connection = new SqlConnection(database);
        await connection.OpenAsync(cancellationToken);
        await PinSessionAsync(connection, cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await SqlDatabase.InsertAsync(connection, transaction, data.Tables, schema, cancellationToken);
        }
        catch (SqlException ex) when (!IsServerFailure(ex, connection))
        {
            return InvalidData(runCase, index, input, $"The rows break the tables' constraints: {ex.Message}");
        }

        QueryOutcome outcome;
        try
        {
            outcome = await ExecuteAsync(connection, transaction, request.UserCode, request.TimeLimitMs, cancellationToken);
        }
        finally
        {
            await RollBackQuietlyAsync(transaction);
        }

        return Judge(runCase, index, input, outcome, request);
    }

    /// <summary>
    /// Settings a query's meaning depends on, pinned rather than inherited from the login, whose defaults follow how SQL
    /// Server was installed: month and weekday names (<c>DATENAME</c>), which day <c>DATEPART(weekday)</c> counts from, how
    /// an ambiguous date string reads, and the ANSI behaviour of NULL comparisons and concatenation. An answer can't change
    /// them, since <c>SET</c> isn't a query (spec §13.3).
    /// </summary>
    private static async Task PinSessionAsync(SqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SET LANGUAGE us_english; SET DATEFIRST 7; SET DATEFORMAT mdy; SET ANSI_NULLS ON; SET CONCAT_NULL_YIELDS_NULL ON; SET ANSI_WARNINGS ON; SET ARITHABORT ON; SET QUOTED_IDENTIFIER ON;";
        command.CommandTimeout = 30;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task RollBackQuietlyAsync(SqlTransaction transaction)
    {
        try
        {
            if (transaction.Connection is { State: ConnectionState.Open })
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
            // A cancelled query can leave the transaction already rolled back; the database is dropped either way.
        }
    }

    private enum QueryStatus
    {
        Rows,
        TimedOut,
        Failed,
        TooLarge,
    }

    private sealed record QueryOutcome(
        QueryStatus Status,
        double ElapsedMs,
        JsonArray? Rows = null,
        IReadOnlyList<string>? NamingProblems = null,
        RuntimeErrorInfo? Error = null);

    private static async Task<QueryOutcome> ExecuteAsync(SqlConnection connection, SqlTransaction transaction, string code, int timeLimitMs, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = code;

        // The token enforces the Time Limit; the command timeout is only a backstop should cancellation be ignored.
        command.CommandTimeout = (int)Math.Ceiling(timeLimitMs / 1000.0) + 10;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(timeLimitMs);

        var stopwatch = Stopwatch.StartNew();
        SqlDataReader? reader = null;
        var finished = false;
        try
        {
            reader = await command.ExecuteReaderAsync(CommandBehavior.SingleResult, timeout.Token);
            var columns = ColumnNames(reader, out var namingProblems);
            if (UnreadableColumn(reader, columns) is { } unreadable)
            {
                stopwatch.Stop();
                return new QueryOutcome(QueryStatus.Failed, stopwatch.Elapsed.TotalMilliseconds, Error: unreadable);
            }

            var rows = new JsonArray();
            var chars = 0L;
            var tooLarge = false;
            while (await reader.ReadAsync(timeout.Token))
            {
                if (rows.Count == MaxRows || chars > MaxOutputChars)
                {
                    tooLarge = true;
                    break;
                }

                var row = new JsonObject();
                for (var i = 0; i < columns.Count; i++)
                {
                    var value = ReadValue(reader, i);
                    chars += columns[i].Length + (value?.ToJsonString().Length ?? 4) + 4;
                    row[columns[i]] = value;
                }

                rows.Add(row);
            }

            stopwatch.Stop();
            finished = !tooLarge;
            return tooLarge
                ? new QueryOutcome(QueryStatus.TooLarge, stopwatch.Elapsed.TotalMilliseconds, rows, namingProblems)
                : new QueryOutcome(QueryStatus.Rows, stopwatch.Elapsed.TotalMilliseconds, rows, namingProblems);
        }
        catch (Exception) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return new QueryOutcome(QueryStatus.TimedOut, timeLimitMs);
        }
        catch (SqlException ex) when (ex.Number == -2)
        {
            return new QueryOutcome(QueryStatus.TimedOut, timeLimitMs);
        }
        catch (SqlException ex) when (!IsServerFailure(ex, connection))
        {
            stopwatch.Stop();
            var first = ex.Errors.Count > 0 ? ex.Errors[0] : null;
            var number = first?.Number ?? ex.Number;
            var message = first?.Message ?? ex.Message;
            return new QueryOutcome(
                QueryStatus.Failed,
                stopwatch.Elapsed.TotalMilliseconds,
                Error: new RuntimeErrorInfo($"Msg {number}", message + Advice(number), ErrorLine(code, number, message, first?.LineNumber ?? ex.LineNumber)));
        }
        finally
        {
            if (reader is not null)
            {
                // Stop the server first: disposing a reader drains the rest of the result, which may never end.
                if (!finished)
                {
                    CancelQuietly(command);
                }

                try
                {
                    await reader.DisposeAsync();
                }
                catch (Exception ex) when (ex is SqlException or InvalidOperationException)
                {
                    // The query was cancelled; there is nothing left to read.
                }
            }
        }
    }

    /// <summary>
    /// SQL Server reports the line a statement starts on, which for a one-statement answer is always its first line, so
    /// a multi-line query's error would point at the top. An unknown or ambiguous name is marked where it appears; any
    /// other error keeps its line only when the query is one line long, where it can't mislead.
    /// </summary>
    private static int? ErrorLine(string code, int number, string message, int reported)
    {
        if (number is 207 or 208 or 209 or 4104 or 8120 or 4108 or 1011 or 102)
        {
            var quoted = System.Text.RegularExpressions.Regex.Match(message, "['\"]([^'\"]+)['\"]");
            if (quoted.Success && SqlQueryChecker.LineOfName(code, quoted.Groups[1].Value) is { } line)
            {
                return line;
            }
        }

        var oneLine = code.Trim().AsSpan().IndexOfAny('\r', '\n') < 0;
        return oneLine && reported > 0 ? reported : null;
    }

    /// <summary>What to do about the errors the later Patterns run into, beyond what SQL Server's message says.</summary>
    private static string Advice(int number) => number switch
    {
        530 => " If the recursion should go deeper, end the query with OPTION (MAXRECURSION n), where 0 means no limit; if it should have stopped, check the recursive part's WHERE.",
        9829 => " Cast the value inside STRING_AGG to nvarchar(max) to lift the limit.",
        8134 => " Guard the divisor with NULLIF(divisor, 0).",
        _ => "",
    };

    /// <summary>
    /// A result column the judge can't turn into JSON: the CLR types (hierarchyid, geometry, geography) need an assembly
    /// the app doesn't ship. Asking for it as text is the user's fix, so it is a runtime error on the case, not a judge
    /// failure to retry.
    /// </summary>
    private static RuntimeErrorInfo? UnreadableColumn(SqlDataReader reader, List<string> columns)
    {
        for (var i = 0; i < columns.Count; i++)
        {
            string typeName;
            try
            {
                typeName = reader.GetDataTypeName(i);
                _ = reader.GetFieldType(i);
            }
            catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or TypeLoadException or InvalidCastException or NotSupportedException)
            {
                typeName = "CLR";
            }

            var shortName = typeName[(typeName.LastIndexOf('.') + 1)..];
            if (shortName is "CLR" || shortName.Equals("hierarchyid", StringComparison.OrdinalIgnoreCase)
                || shortName.Equals("geometry", StringComparison.OrdinalIgnoreCase) || shortName.Equals("geography", StringComparison.OrdinalIgnoreCase))
            {
                var described = shortName is "CLR" ? "a CLR type" : shortName;
                return new RuntimeErrorInfo("Unreadable column", $"Column `{columns[i]}` is {described}, which can't be compared as a result. Return it as text with CAST({columns[i]} AS nvarchar(4000)), or .ToString().", null);
            }
        }

        return null;
    }

    private static void CancelQuietly(SqlCommand command)
    {
        try
        {
            command.Cancel();
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException)
        {
        }
    }

    /// <summary>The result's column names, made unique for JSON; a missing or repeated name is a problem the user must fix.</summary>
    private static List<string> ColumnNames(SqlDataReader reader, out List<string> problems)
    {
        problems = [];
        var names = new List<string>(reader.FieldCount);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            var name = reader.GetName(i);
            if (string.IsNullOrEmpty(name))
            {
                problems.Add($"Column {i + 1} has no name: give it one with AS.");
                name = $"(column {i + 1})";
            }
            else if (seen.Contains(name))
            {
                problems.Add($"Two columns are named `{name}`: give each column its own name with AS.");
                var n = 2;
                while (seen.Contains($"{name} ({n})"))
                {
                    n++;
                }

                name = $"{name} ({n})";
            }

            seen.Add(name);
            names.Add(name);
        }

        return names;
    }

    /// <summary>A result value as JSON: numbers as numbers, dates and times in ISO form (spec §13.4), anything else as text.</summary>
    private static JsonNode? ReadValue(SqlDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        var type = reader.GetFieldType(ordinal);
        if (type == typeof(decimal) && IsDecimalType(reader.GetDataTypeName(ordinal)))
        {
            // decimal(38, s) can hold more digits than .NET's decimal; keep them as an exact JSON number.
            var exact = reader.GetSqlDecimal(ordinal);
            try
            {
                return JsonValue.Create(exact.Value);
            }
            catch (OverflowException)
            {
                return JsonNode.Parse(exact.ToString());
            }
        }

        if (type == typeof(decimal))
        {
            // money and smallmoney: four decimal places, always within .NET's decimal.
            return JsonValue.Create(reader.GetDecimal(ordinal));
        }

        if (type == typeof(DateTime))
        {
            var moment = reader.GetDateTime(ordinal);
            return string.Equals(reader.GetDataTypeName(ordinal), "date", StringComparison.OrdinalIgnoreCase)
                ? moment.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : moment.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture).TrimEnd('.');
        }

        return ToNode(reader.GetValue(ordinal));
    }

    private static bool IsDecimalType(string typeName) =>
        typeName.Equals("decimal", StringComparison.OrdinalIgnoreCase) || typeName.Equals("numeric", StringComparison.OrdinalIgnoreCase);

    private static JsonValue? ToNode(object value) => value switch
    {
        DBNull => null,
        long or int or short or byte => JsonValue.Create(System.Convert.ToInt64(value, CultureInfo.InvariantCulture)),
        decimal d => JsonValue.Create(d),
        double d => double.IsFinite(d) ? JsonValue.Create(d) : JsonValue.Create(d.ToString(CultureInfo.InvariantCulture)),
        float f => double.IsFinite(f) ? JsonValue.Create(double.Parse(f.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)) : JsonValue.Create(f.ToString(CultureInfo.InvariantCulture)),
        bool b => JsonValue.Create(b),
        string s => JsonValue.Create(s),
        DateTime moment => JsonValue.Create(moment.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture).TrimEnd('.')),
        DateTimeOffset offset => JsonValue.Create(offset.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture)),
        TimeSpan time => JsonValue.Create(time.ToString(@"hh\:mm\:ss\.FFFFFFF", CultureInfo.InvariantCulture).TrimEnd('.')),
        Guid guid => JsonValue.Create(guid.ToString()),
        byte[] bytes => JsonValue.Create("0x" + System.Convert.ToHexString(bytes)),
        INullable { IsNull: true } => null,
        _ => JsonValue.Create(System.Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""),
    };

    private static CaseResult Judge(RunCase runCase, int index, string input, QueryOutcome outcome, RunRequest request)
    {
        var expected = runCase.ExpectedJson;
        CaseResult Result(CaseVerdict verdict, string? message, RuntimeErrorInfo? error = null, JsonArray? rows = null) => new(
            index, runCase.Label, runCase.IsHidden, runCase.IsCustom, verdict, input, expected, rows is null ? null : Display(rows), "", false,
            outcome.ElapsedMs, error, message, rows?.ToJsonString());

        switch (outcome.Status)
        {
            case QueryStatus.TimedOut:
                return Result(CaseVerdict.TimeLimitExceeded, $"The query didn't finish within the {request.TimeLimitMs:N0} ms Time Limit.");

            case QueryStatus.Failed:
                return Result(CaseVerdict.RuntimeError, null, outcome.Error);

            case QueryStatus.TooLarge:
                var tooMany = $"The query returned more than {MaxRows:N0} rows (or more than {MaxOutputChars / 1_000_000:N0} million characters), so it was stopped. Check the joins: a missing join condition multiplies the rows.";
                return Result(expected is null ? CaseVerdict.Executed : CaseVerdict.WrongAnswer, tooMany, rows: outcome.Rows);
        }

        var rows = outcome.Rows!;
        var naming = outcome.NamingProblems is { Count: > 0 } problems ? string.Join(" ", problems.Distinct()) : null;
        if (expected is null)
        {
            return Result(CaseVerdict.Executed, naming, rows: rows);
        }

        if (naming is not null)
        {
            return Result(CaseVerdict.WrongAnswer, naming, rows: rows);
        }

        var diff = ResultSetComparer.Compare(expected, rows.ToJsonString(), ordered: request.Comparison == ComparisonMode.Exact);
        return diff.IsMatch
            ? Result(CaseVerdict.Passed, null, rows: rows)
            : Result(CaseVerdict.WrongAnswer, diff.Message, rows: rows);
    }

    private static CaseResult InvalidData(RunCase runCase, int index, string input, string message) =>
        runCase.IsCustom
            ? new CaseResult(index, runCase.Label, runCase.IsHidden, true, CaseVerdict.InvalidInput, input, null, null, "", false, 0, null, message)
            : new CaseResult(index, runCase.Label, runCase.IsHidden, false, CaseVerdict.RuntimeError, input, runCase.ExpectedJson, null, "", false, 0,
                new RuntimeErrorInfo("InvalidTestData", message, null), null);

    /// <summary>The input as compact JSON for the screen, or the raw text (shortened) if it isn't JSON.</summary>
    private static string DisplayInput(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return "";
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var compact = JsonSerializer.Serialize(document.RootElement);
            return compact.Length <= DisplayInputChars ? compact : json.Length <= DisplayInputChars ? json : json[..DisplayInputChars] + "…";
        }
        catch (JsonException)
        {
            return json.Length <= DisplayInputChars ? json : json[..DisplayInputChars] + "…";
        }
    }

    /// <summary>The first <see cref="DisplayRows"/> rows, still a JSON array so the workspace can draw them as a table.</summary>
    private static string Display(JsonArray rows) =>
        rows.Count <= DisplayRows
            ? rows.ToJsonString()
            : new JsonArray([.. rows.Take(DisplayRows).Select(r => r?.DeepClone())]).ToJsonString();

    /// <summary>
    /// Whether an error came from the server or the connection rather than the query: severity 20 and above ends the
    /// connection, and a closed connection can't have been the query's doing.
    /// </summary>
    private static bool IsServerFailure(SqlException ex, SqlConnection connection) =>
        ex.Class >= 20 || connection.State != ConnectionState.Open;

    [LoggerMessage(Level = LogLevel.Error, Message = "SQL Server failed during a SQL run")]
    private partial void LogServerFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The SQL judge failed unexpectedly")]
    private partial void LogRunFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Couldn't connect to SQL Server; starting it again")]
    private partial void LogReconnecting(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't drop the SQL judge's database {Name}; it will be dropped next time")]
    private partial void LogDropFailed(Exception exception, string name);
}
