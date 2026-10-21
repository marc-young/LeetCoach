using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Judging;
using LeetCoach.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

// Runs are timed, so tests that spawn solution processes must not compete for the CPU.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace LeetCoach.Infrastructure.Tests;

internal static class Repo
{
    public static string Root { get; } = FindRoot();

    public static string CataloguePath => Path.Combine(Root, "data", "catalogue.json");

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "LeetCoach.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Couldn't find the repository root.");
    }
}

/// <summary>A migrated in-memory SQLite database that lives as long as this object.</summary>
internal sealed class TestDatabase : IAsyncDisposable
{
    private readonly SqliteConnection _connection;

    private TestDatabase(SqliteConnection connection, IDbContextFactory<LeetCoachDbContext> contexts)
    {
        _connection = connection;
        Contexts = contexts;
    }

    public IDbContextFactory<LeetCoachDbContext> Contexts { get; }

    public static async Task<TestDatabase> CreateAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<LeetCoachDbContext>().UseSqlite(connection).Options;
        var contexts = new Factory(options);
        await using (var db = contexts.CreateDbContext())
        {
            await db.Database.MigrateAsync();
        }

        return new TestDatabase(connection, contexts);
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();

    private sealed class Factory(DbContextOptions<LeetCoachDbContext> options) : IDbContextFactory<LeetCoachDbContext>
    {
        public LeetCoachDbContext CreateDbContext() => new(options);
    }
}

internal sealed class FixedClock(DateTime now) : Core.Common.IClock
{
    public DateTime UtcNow { get; set; } = now;

    public TimeZoneInfo TimeZone { get; set; } = TimeZoneInfo.Utc;
}

internal static class Runner
{
    public static string WorkingDirectory { get; } = Path.Combine(Path.GetTempPath(), "LeetCoach.Tests", "runs");

    public static ChildProcessCodeRunner Create(RunnerOptions? options = null)
    {
        options ??= new RunnerOptions();
        options.WorkingDirectory ??= WorkingDirectory;
        return new ChildProcessCodeRunner(new SolutionCompiler(), Options.Create(options), NullLogger<ChildProcessCodeRunner>.Instance);
    }

    public static ProblemSignature IntToInt { get; } = new()
    {
        MethodName = "Solve",
        ReturnType = "int",
        Parameters = [new SignatureParameter("x", "int")],
    };

    /// <summary>A request for <c>int Solve(int x)</c>, where each case expects x + 1.</summary>
    public static RunRequest PlusOne(string code, RunMode mode = RunMode.Run, int timeLimitMs = 1000, params int[] inputs)
    {
        if (inputs.Length == 0)
        {
            inputs = [1];
        }

        var cases = inputs.Select((x, i) => new RunCase($"Case {i + 1}", $"[{x}]", null, $"{x + 1}", IsHidden: false, IsCustom: false)).ToList();
        return new RunRequest(IntToInt, ComparisonMode.Exact, null, timeLimitMs, code, cases, mode);
    }
}
