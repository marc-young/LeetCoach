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

        var algorithms = Assert.Single(await new EfPatternStore(database.Contexts).ListProblemSetsAsync(Token));

        Assert.Equal(4, algorithms.ProblemsPerDay);
        Assert.Equal(Difficulties.All, algorithms.PracticeDifficulties);
    }

    [Fact]
    public async Task Upgrading_to_problem_sets_keeps_the_plan_settings_and_every_pattern_problem_and_attempt()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using (var db = await database.Contexts.CreateDbContextAsync(Token))
        {
            var migrator = db.GetInfrastructure().GetRequiredService<IMigrator>();
            await migrator.MigrateAsync("20261027170307_PracticeDifficulties", Token);
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO Settings (Id, ProblemsPerDay, NewPatternsPerDay, PracticeDifficulties, DesiredRetention, AnthropicModel) VALUES (1, 5, 0, 6, 0.85, 'm');
                INSERT INTO Patterns (Id, Slug, Name, Description, TeachingOrder) VALUES (1, 'a', 'A', '', 1), (2, 'b', 'B', '', 2);
                UPDATE Patterns SET MergedIntoId = 1 WHERE Id = 2;
                INSERT INTO Problems (Id, Slug, Title, Difficulty, ExpectedMinutes, StatementMarkdown, Signature, Comparison, ReferenceSolution, TimeLimitMs, Status, Source, CreatedAt)
                    VALUES (7, 'p', 'P', 'Easy', 15, 's', '{{"methodName":"F","returnType":"int","parameters":[]}}', 'Exact', 'r', 2000, 'Accepted', 'Seed', '2026-10-01 00:00:00');
                INSERT INTO ProblemPattern (ProblemId, PatternId, Position) VALUES (7, 1, 0);
                INSERT INTO Attempts (Id, ProblemId, TargetPatternId, StartedAt, LastActivityAt, HintsRevealed, RunCount, SubmitCount, CurrentCode, Version, Pauses)
                    VALUES (3, 7, 1, '2026-10-01 00:00:00', '2026-10-01 00:00:00', 0, 0, 0, 'code', 0, '[]');
                """,
                Token);
            await migrator.MigrateAsync(cancellationToken: Token);
        }

        var store = new EfPatternStore(database.Contexts);
        var algorithms = Assert.Single(await store.ListProblemSetsAsync(Token));
        Assert.Equal((ProblemSet.AlgorithmsId, ProblemSet.AlgorithmsSlug, VerificationProfile.Algorithmic, true), (algorithms.Id, algorithms.Slug, algorithms.Verification, algorithms.IsActive));
        Assert.Equal((5, 0, Difficulties.Medium | Difficulties.Hard), (algorithms.ProblemsPerDay, algorithms.NewPatternsPerDay, algorithms.PracticeDifficulties));
        Assert.Equal(0.85, (await new EfSettingsStore(database.Contexts).GetAsync(Token)).DesiredRetention);

        // The Patterns table is rebuilt to add its foreign key; nothing that points at it may be lost.
        var patterns = await store.ListAsync(Token);
        Assert.Equal([(1, (int?)null), (2, 1)], patterns.Select(p => (p.Id, p.MergedIntoId)));
        Assert.All(patterns, p => Assert.Equal(ProblemSet.AlgorithmsId, p.ProblemSetId));
        await using var check = await database.Contexts.CreateDbContextAsync(Token);
        var problem = await check.Problems.Include(p => p.Patterns).SingleAsync(Token);
        Assert.Equal((AnswerRules.None, (string?)null), (problem.AnswerRules, problem.PlainSolution));
        Assert.Equal(1, Assert.Single(problem.Patterns).PatternId);
        Assert.Equal(1, (await check.Attempts.SingleAsync(Token)).TargetPatternId);
    }

    [Fact]
    public async Task A_hand_edited_practice_difficulties_value_loads_and_the_plan_uses_its_known_levels()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using (var db = await database.Contexts.CreateDbContextAsync(Token))
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE ProblemSets SET PracticeDifficulties = 99", Token);
        }

        var algorithms = Assert.Single(await new EfPatternStore(database.Contexts).ListProblemSetsAsync(Token));

        Assert.False(algorithms.PracticeDifficulties.IsValid());
        Assert.Equal(Difficulties.Easy | Difficulties.Medium, algorithms.PracticeDifficulties.OrAll());
    }
}
