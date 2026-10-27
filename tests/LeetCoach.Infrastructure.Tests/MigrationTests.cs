using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Catalogue;
using LeetCoach.Infrastructure.Persistence;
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

    [Fact]
    public async Task Settings_saved_before_practice_difficulties_existed_practise_every_difficulty()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using (var db = await database.Contexts.CreateDbContextAsync(Token))
        {
            var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
            await migrator.MigrateAsync("20261026151424_AttemptPauses", Token);
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO Settings (Id, ProblemsPerDay, NewPatternsPerDay, DesiredRetention, AnthropicModel) VALUES (1, 4, 2, 0.9, 'claude-sonnet-5-5')", Token);
            await migrator.MigrateAsync(cancellationToken: Token);
        }

        var settings = await new EfSettingsStore(database.Contexts).GetAsync(Token);

        Assert.Equal(4, settings.ProblemsPerDay);
        Assert.Equal(Difficulties.All, settings.PracticeDifficulties);
    }

    [Fact]
    public async Task A_hand_edited_practice_difficulties_value_loads_and_the_plan_uses_its_known_levels()
    {
        await using var database = await TestDatabase.CreateAsync();
        var store = new EfSettingsStore(database.Contexts);
        await store.SaveAsync(new Core.Planning.Settings(), Token);
        await using (var db = await database.Contexts.CreateDbContextAsync(Token))
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE Settings SET PracticeDifficulties = 99", Token);
        }

        var settings = await store.GetAsync(Token);

        Assert.False(settings.PracticeDifficulties.IsValid());
        Assert.Equal(Difficulties.Easy | Difficulties.Medium, settings.PracticeDifficulties.OrAll());
    }
}
