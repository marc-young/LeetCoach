using System.Diagnostics;
using LeetCoach.Core.Judging;
using LeetCoach.Infrastructure.Judging;
using LeetCoach.Infrastructure.Judging.Sql;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>
/// The SQL judge for tests, on its own LocalDB instance so a test run never drops a database the app is using. The
/// server-restart test stops its instance, so it has one of its own, <see cref="RestartInstance"/>, and the other tests'
/// runs never lose their server under them. Tests that need SQL Server are skipped, with the reason, on a machine without
/// LocalDB (spec §13.8).
/// </summary>
internal static class SqlJudge
{
    public const string TestInstance = "LeetCoachTests";

    public const string RestartInstance = "LeetCoachTestsRestart";

    private static readonly TimeSpan RestartLockWait = TimeSpan.FromMinutes(2);

    public static SqlServerHost Host { get; } = CreateHost(TestInstance);

    public static SqlServerHost CreateHost(string instance) => new(
        Options.Create(new SqlJudgeOptions { Instance = instance }),
        NullLogger<SqlServerHost>.Instance);

    public static SqlQueryRunner Create() => Create(Host);

    public static SqlQueryRunner Create(SqlServerHost host) => new(host, new JudgeGate(), NullLogger<SqlQueryRunner>.Instance);

    /// <summary>
    /// Takes the machine-wide lock on <see cref="RestartInstance"/>. Test runs from other worktrees or processes overlap,
    /// and two restart tests would otherwise stop the instance under each other's queries. The lock is a file held open
    /// with <see cref="FileShare.None"/>, which the OS closes when its process dies, so a crashed run can't block later ones.
    /// </summary>
    public static async Task<FileStream> TakeRestartLockAsync(CancellationToken cancellationToken)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{RestartInstance}.lock");
        var waited = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (waited.Elapsed < RestartLockWait)
            {
                await Task.Delay(200, cancellationToken);
            }
            catch (IOException e)
            {
                Assert.Fail($"Another test run held the restart lock ({path}) for over {RestartLockWait.TotalMinutes} minutes: {e.Message}");
            }
        }
    }

    /// <summary>A router like the app's: SQL requests to SQL Server, the rest to the harness.</summary>
    public static JudgeRouter CreateRouter(ChildProcessCodeRunner csharp) => new(csharp, Create());

    public static void SkipUnlessAvailable() =>
        Assert.SkipWhen(Host.UnavailableReason is not null, $"SQL Server isn't available: {Host.UnavailableReason}");

    /// <summary>The judge's scratch databases that still exist.</summary>
    public static async Task<List<string>> JudgeDatabasesAsync()
    {
        var master = await Host.GetMasterConnectionStringAsync(TestContext.Current.CancellationToken);
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sys.databases WHERE name LIKE 'LeetCoach[_]Judge[_]%'";
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    public static RunRequest Request(string schema, string query, IReadOnlyList<RunCase> cases, RunMode mode = RunMode.Run, bool ordered = false, int timeLimitMs = 2_000) =>
        new(Core.Problems.ProblemSignature.SqlQuery, ordered ? Core.Problems.ComparisonMode.Exact : Core.Problems.ComparisonMode.Unordered,
            null, timeLimitMs, query, cases, mode, Schema: schema);

    public static RunCase Case(string input, string? expected, bool hidden = false, string label = "Case") =>
        new(label, input, null, expected, hidden, IsCustom: expected is null);
}
