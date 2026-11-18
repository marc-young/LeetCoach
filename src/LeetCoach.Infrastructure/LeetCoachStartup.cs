using LeetCoach.Core.Generation;
using LeetCoach.Core.Workspace;
using LeetCoach.Infrastructure.Catalogue;
using LeetCoach.Infrastructure.Generation;
using LeetCoach.Infrastructure.Judging;
using LeetCoach.Infrastructure.Judging.Sql;
using LeetCoach.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LeetCoach.Infrastructure;

/// <summary>What startup found, for the UI to show (e.g. a Catalogue entry that was skipped).</summary>
public sealed class StartupStatus
{
    public CatalogueImportReport? Catalogue { get; set; }
}

public static partial class LeetCoachStartup
{
    /// <summary>Prepares the database, loads the Catalogue and tidies up after a previous run.</summary>
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("LeetCoach.Startup");
        var contexts = services.GetRequiredService<IDbContextFactory<LeetCoachDbContext>>();
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken))
        {
            await db.Database.MigrateAsync(cancellationToken);

            // Write-ahead logging lets the background sweep and the UI use the database at the same time.
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken);
        }

        var cataloguePath = services.GetRequiredService<CatalogueLocations>().ImportPath;
        var report = await services.GetRequiredService<CatalogueImporter>().ImportAsync(cataloguePath, cancellationToken);
        services.GetRequiredService<StartupStatus>().Catalogue = report;
        LogCatalogue(logger, report.PatternsAdded, report.ProblemsAdded, report.Errors.Count);

        var runner = services.GetRequiredService<IOptions<RunnerOptions>>().Value;
        RunDirectory.DeleteStale(runner, TimeSpan.FromHours(1), logger);
    }

    public static string DefaultDatabasePath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LeetCoach", "leetcoach.db");

    /// <summary>
    /// The app reads the copy of the Catalogue in its build output, but an export should land in the repository's
    /// <c>data/catalogue.json</c>, where git sees it. Configuration can name either path.
    /// </summary>
    public static CatalogueLocations ResolveCatalogueLocations(IConfiguration configuration)
    {
        var import = configuration["Catalogue:Path"] ?? Path.Combine(AppContext.BaseDirectory, "data", "catalogue.json");
        var export = configuration["Catalogue:ExportPath"] ?? RepositoryCatalogue() ?? import;
        return new CatalogueLocations(import, export);
    }

    private static string? RepositoryCatalogue()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "data", "catalogue.json");
            if (File.Exists(Path.Combine(directory.FullName, "LeetCoach.slnx")) && File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Catalogue loaded: {Patterns} new Pattern(s), {Problems} new Problem(s), {Errors} skipped")]
    private static partial void LogCatalogue(ILogger logger, int patterns, int problems, int errors);
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddLeetCoach(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("LeetCoach");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            var path = LeetCoachStartup.DefaultDatabasePath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            connectionString = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
        }

        services.AddDbContextFactory<LeetCoachDbContext>(options => options.UseSqlite(connectionString));
        services.AddSingleton<Core.Common.IClock, Core.Common.SystemClock>();
        services.AddSingleton<IProblemStore, EfProblemStore>();
        services.AddSingleton<IAttemptStore, EfAttemptStore>();
        services.AddSingleton<Core.Planning.IPatternStore, EfPatternStore>();
        services.AddSingleton<Core.Planning.ISettingsStore, EfSettingsStore>();
        services.AddSingleton<IDraftStore, EfDraftStore>();
        services.AddSingleton(LeetCoachStartup.ResolveCatalogueLocations(configuration));
        services.AddSingleton<CatalogueImporter>();
        services.AddSingleton<CatalogueExporter>();
        services.AddSingleton<StartupStatus>();

        services.Configure<RunnerOptions>(configuration.GetSection(RunnerOptions.Section));
        services.AddSingleton<SolutionCompiler>();
        services.AddSingleton<JudgeGate>();
        services.AddSingleton<ChildProcessCodeRunner>();

        // SQL Problems run on SQL Server LocalDB (spec §13.3); the router sends each request to its judge.
        services.Configure<SqlJudgeOptions>(configuration.GetSection(SqlJudgeOptions.Section));
        services.AddSingleton<SqlServerHost>();
        services.AddSingleton<Core.Judging.ISqlEngine>(provider => provider.GetRequiredService<SqlServerHost>());
        services.AddSingleton<SqlQueryRunner>();
        services.AddSingleton<Core.Judging.ICodeRunner, JudgeRouter>();

        services.Configure<GenerationOptions>(configuration.GetSection(GenerationOptions.Section));
        services.PostConfigure<GenerationOptions>(options =>
        {
            // User Secrets (Anthropic:ApiKey) win; a published build uses the conventional environment variable.
            if (string.IsNullOrWhiteSpace(options.ApiKey))
            {
                options.ApiKey = configuration["ANTHROPIC_API_KEY"];
            }
        });
        services.AddSingleton<IProblemGenerator, ClaudeProblemGenerator>();
        services.AddSingleton<ProblemVerifier>();
        services.AddSingleton<GenerationService>();
        services.AddSingleton<GenerationJobs>();
        services.AddSingleton<DraftReviewService>();

        services.AddSingleton<PauseBroadcast>();
        services.AddScoped<WorkspaceService>();
        services.AddScoped<Core.Planning.PlannerService>();
        services.AddHostedService<AbandonedAttemptSweeper>();
        services.AddHostedService<JudgeWarmup>();
        return services;
    }
}
