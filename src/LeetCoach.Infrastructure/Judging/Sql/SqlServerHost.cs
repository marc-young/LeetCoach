using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using LeetCoach.Core.Judging;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LeetCoach.Infrastructure.Judging.Sql;

public sealed class SqlJudgeOptions
{
    public const string Section = "SqlJudge";

    /// <summary>The LocalDB instance the judge creates and uses (spec §13.3). Never the shared <c>MSSQLLocalDB</c>.</summary>
    public string Instance { get; set; } = "LeetCoach";

    /// <summary>
    /// A server to use instead of LocalDB, as a connection string to it. The login must be allowed to create and drop
    /// databases. When set, LocalDB isn't needed.
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>Where <c>SqlLocalDB.exe</c> is, when it isn't on the PATH or in its usual place.</summary>
    public string? SqlLocalDbPath { get; set; }
}

/// <summary>The SQL Server can't be used; the message is for the user.</summary>
internal sealed class SqlServerUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Finds, creates and starts the judge's SQL Server Express LocalDB instance (spec §13.3), or uses the server that
/// configuration names. LocalDB stops itself when idle and SqlClient restarts it on the next connection, so a slow first
/// connection after a pause is normal; <see cref="WarmUpAsync"/> pays for it before the user's Run does.
/// </summary>
internal sealed partial class SqlServerHost(IOptions<SqlJudgeOptions> options, ILogger<SqlServerHost> logger) : ISqlEngine, IDisposable
{
    /// <summary>Every database the judge creates starts with this, so a crash's leftovers can be found and dropped.</summary>
    public const string DatabasePrefix = "LeetCoach_Judge_";

    private static readonly TimeSpan ToolTimeout = TimeSpan.FromSeconds(60);

    private readonly SqlJudgeOptions _options = options.Value;
    private readonly SemaphoreSlim _startLock = new(1, 1);
    private readonly Lazy<string?> _toolPath = new(() => FindTool(options.Value.SqlLocalDbPath));
    private string? _masterConnectionString;

    public string? UnavailableReason
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_options.ConnectionString))
            {
                return null;
            }

            if (!OperatingSystem.IsWindows())
            {
                return "SQL Server Express LocalDB runs only on Windows. Set SqlJudge:ConnectionString to use another SQL Server.";
            }

            return _toolPath.Value is null
                ? "SQL Server Express LocalDB isn't installed. Install it (it comes with Visual Studio, or as a free download from Microsoft) to practise SQL."
                : null;
        }
    }

    public async Task WarmUpAsync(CancellationToken cancellationToken)
    {
        if (UnavailableReason is not null)
        {
            return;
        }

        try
        {
            var master = await GetMasterConnectionStringAsync(cancellationToken);
            await using var connection = new SqlConnection(master);
            await connection.OpenAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // The Run that needs the server will report it.
            LogWarmUpFailed(ex);
        }
    }

    /// <summary>
    /// A connection string to the server's <c>master</c> database, after creating and starting the instance if needed.
    /// The first time, databases a crashed run left behind are dropped.
    /// </summary>
    /// <exception cref="SqlServerUnavailableException">The server can't be used.</exception>
    public async Task<string> GetMasterConnectionStringAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _masterConnectionString) is { } ready)
        {
            return ready;
        }

        await _startLock.WaitAsync(cancellationToken);
        try
        {
            if (_masterConnectionString is { } raced)
            {
                return raced;
            }

            var connectionString = await StartAsync(cancellationToken);
            await DropLeftoversAsync(connectionString, cancellationToken);
            Volatile.Write(ref _masterConnectionString, connectionString);
            return connectionString;
        }
        finally
        {
            _startLock.Release();
        }
    }

    /// <summary>
    /// Forgets that the server was ready, after a connection to it failed, so the next run starts it again, dropping
    /// leftovers as the first start did. That is safe because only the SQL runner calls this, inside the judge's gate and
    /// never while one of its own databases exists.
    /// </summary>
    public void Invalidate() => Volatile.Write(ref _masterConnectionString, null);

    /// <summary>A connection string to one of the judge's databases. Unpooled, so the database can be dropped as soon as it is closed.</summary>
    public static string ForDatabase(string masterConnectionString, string database) =>
        new SqlConnectionStringBuilder(masterConnectionString) { InitialCatalog = database, Pooling = false }.ConnectionString;

    public void Dispose() => _startLock.Dispose();

    private async Task<string> StartAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(_options.ConnectionString))
        {
            return new SqlConnectionStringBuilder(_options.ConnectionString) { InitialCatalog = "master" }.ConnectionString;
        }

        if (UnavailableReason is { } reason)
        {
            throw new SqlServerUnavailableException(reason);
        }

        var tool = _toolPath.Value!;
        var instance = _options.Instance;
        if (string.IsNullOrWhiteSpace(instance) || instance.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-')))
        {
            throw new SqlServerUnavailableException($"The LocalDB instance name '{instance}' isn't usable: use letters, digits, '_' and '-'.");
        }

        var connectionString = new SqlConnectionStringBuilder
        {
            DataSource = $@"(localdb)\{instance}",
            InitialCatalog = "master",
            IntegratedSecurity = true,
            Encrypt = SqlConnectionEncryptOption.Optional,
            ConnectTimeout = 30,
            ApplicationName = "LeetCoach judge",
        }.ConnectionString;

        // "start" fails for an instance that doesn't exist yet; then "create -s" creates and starts it. SqlLocalDB.exe exits
        // with 0 even when it fails, and prints its result in the user's language, so a connection decides what worked.
        var started = await RunToolAsync(tool, ["start", instance], cancellationToken);
        if (await TryConnectAsync(connectionString, cancellationToken) is null)
        {
            return connectionString;
        }

        var created = await RunToolAsync(tool, ["create", instance, "-s"], cancellationToken);
        if (await TryConnectAsync(connectionString, cancellationToken) is { } failure)
        {
            throw new SqlServerUnavailableException(
                $"LocalDB couldn't start the '{instance}' instance: {LastLine(created.Output) ?? LastLine(started.Output) ?? failure.Message}",
                failure);
        }

        LogCreated(instance);
        return connectionString;
    }

    /// <summary>Null if the server answers; otherwise why not.</summary>
    private static async Task<SqlException?> TryConnectAsync(string connectionString, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            return null;
        }
        catch (SqlException ex)
        {
            // A refused connection is pooled as a failure for a few seconds; clear it so the retry really tries.
            SqlConnection.ClearAllPools();
            return ex;
        }
    }

    private async Task DropLeftoversAsync(string masterConnectionString, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new SqlConnection(masterConnectionString);
            await connection.OpenAsync(cancellationToken);
            var names = new List<string>();
            await using (var list = connection.CreateCommand())
            {
                // Another process may share the instance (a second app, or a test run beside the app), and one of its Runs
                // may be in flight: only a database that is old enough and that nobody is connected to is a leftover.
                // Between two cases a Run holds no connection, so the age matters too.
                list.CommandText = """
                    SELECT d.name FROM sys.databases d
                    WHERE d.name LIKE @prefix
                      AND d.create_date < DATEADD(MINUTE, -10, GETDATE())
                      AND NOT EXISTS (SELECT 1 FROM sys.dm_exec_sessions s WHERE s.database_id = d.database_id)
                    """;
                list.Parameters.AddWithValue("@prefix", DatabasePrefix.Replace("_", "[_]", StringComparison.Ordinal) + "%");
                await using var reader = await list.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    names.Add(reader.GetString(0));
                }
            }

            foreach (var name in names)
            {
                await SqlDatabase.DropAsync(connection, name, cancellationToken);
            }

            if (names.Count > 0)
            {
                LogDroppedLeftovers(names.Count);
            }
        }
        catch (SqlException ex)
        {
            // Leftovers only cost disk space; never fail a run over them.
            LogLeftoversFailed(ex);
        }
    }

    private sealed record ToolResult(int ExitCode, string Output);

    private static async Task<ToolResult> RunToolAsync(string tool, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(tool)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            throw new SqlServerUnavailableException($"Couldn't run SqlLocalDB.exe: {ex.Message}", ex);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ToolTimeout);
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return new ToolResult(process.ExitCode, (await output) + (await error));
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
            }

            cancellationToken.ThrowIfCancellationRequested();
            throw new SqlServerUnavailableException($"SqlLocalDB.exe didn't finish within {ToolTimeout.TotalSeconds:0} seconds.");
        }
    }

    /// <summary>The tool's last line: the reason, when it failed ("The specified LocalDB instance does not exist.").</summary>
    private static string? LastLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();

    /// <summary><c>SqlLocalDB.exe</c>: as configured, else on the PATH, else in the newest SQL Server tools folder.</summary>
    private static string? FindTool(string? configured)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(configured))
        {
            return File.Exists(configured) ? configured : null;
        }

        const string name = "SqlLocalDB.exe";
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory.Trim('"'), name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
                // A malformed PATH entry.
            }
        }

        try
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft SQL Server");
            return Directory.Exists(root)
                ? Directory.EnumerateDirectories(root)
                    .Select(d => (Version: int.TryParse(Path.GetFileName(d), out var v) ? v : -1, Path: Path.Combine(d, "Tools", "Binn", name)))
                    .Where(c => c.Version >= 0 && File.Exists(c.Path))
                    .OrderByDescending(c => c.Version)
                    .Select(c => c.Path)
                    .FirstOrDefault()
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Created the LocalDB instance {Instance} for the SQL judge")]
    private partial void LogCreated(string instance);

    [LoggerMessage(Level = LogLevel.Information, Message = "Dropped {Count} database(s) a previous SQL run left behind")]
    private partial void LogDroppedLeftovers(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't drop the databases a previous SQL run left behind")]
    private partial void LogLeftoversFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Warming up the SQL judge failed; the next SQL run will try again")]
    private partial void LogWarmUpFailed(Exception exception);
}
