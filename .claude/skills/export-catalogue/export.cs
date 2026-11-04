#:project ../../../src/LeetCoach.Infrastructure/LeetCoach.Infrastructure.csproj
#:property PublishAot=false
// File-based apps default to NativeAOT, and EF Core can't build its model under it.

// Does what the Drafts page's "Export Catalogue" button does (spec §8.4), without starting the app.
// Run from the repository root: dotnet run .claude/skills/export-catalogue/export.cs
using LeetCoach.Infrastructure;
using LeetCoach.Infrastructure.Catalogue;
using LeetCoach.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

var root = Directory.GetCurrentDirectory();
var catalogue = Path.Combine(root, "data", "catalogue.json");
if (!File.Exists(Path.Combine(root, "LeetCoach.slnx")) || !File.Exists(catalogue))
{
    await Console.Error.WriteLineAsync($"Run this from the LeetCoach repository root (no data/catalogue.json under {root}).");
    return 1;
}

var database = LeetCoachStartup.DefaultDatabasePath();
if (!File.Exists(database))
{
    await Console.Error.WriteLineAsync($"No database at {database}: run the app once first.");
    return 1;
}

var connection = new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly }.ToString();
await using var services = new ServiceCollection()
    .AddDbContextFactory<LeetCoachDbContext>(options => options.UseSqlite(connection))
    .BuildServiceProvider();
var exporter = new CatalogueExporter(
    services.GetRequiredService<IDbContextFactory<LeetCoachDbContext>>(),
    new CatalogueLocations(catalogue, catalogue),
    NullLogger<CatalogueExporter>.Instance);

var result = await exporter.ExportAsync(CancellationToken.None);
if (!result.Succeeded)
{
    await Console.Error.WriteLineAsync(result.Error);
    return 1;
}

var report = result.Value;
Console.WriteLine($"Exported {report.Problems} problems ({report.Added} new) and {report.Patterns} patterns to {report.Path}.");
return 0;
