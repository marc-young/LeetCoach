using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Catalogue;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace LeetCoach.Infrastructure.Tests;

public sealed class MigrationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Problems_stored_before_expected_times_existed_get_their_difficultys_default()
    {
        await using var database = await TestDatabase.CreateAsync();
        await new CatalogueImporter(database.Contexts, new FixedClock(DateTime.UtcNow), NullLogger<CatalogueImporter>.Instance)
            .ImportAsync(Repo.CataloguePath, Token);

        await using (var db = await database.Contexts.CreateDbContextAsync(Token))
        {
            var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
            await migrator.MigrateAsync("20261020184143_InitialCreate", Token);
            await migrator.MigrateAsync(cancellationToken: Token);
        }

        await using var check = await database.Contexts.CreateDbContextAsync(Token);
        var problems = await check.Problems.ToListAsync(Token);
        Assert.NotEmpty(problems);
        Assert.All(problems, p => Assert.Equal(Problem.DefaultExpectedMinutes(p.Difficulty), p.ExpectedMinutes));
    }
}
