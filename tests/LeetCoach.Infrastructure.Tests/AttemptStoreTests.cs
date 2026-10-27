using LeetCoach.Core.Attempts;
using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LeetCoach.Infrastructure.Tests;

public sealed class AttemptStoreTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_stale_copy_cannot_overwrite_a_newer_save()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (problemId, patternId) = await SeedAsync(database);
        var store = new EfAttemptStore(database.Contexts);
        var started = await store.AddOrGetOpenAsync(Attempt.Start(problemId, patternId, "code", DateTime.UtcNow), Token);

        var tabA = (await store.GetAsync(started.Id, Token))!;
        var tabB = (await store.GetAsync(started.Id, Token))!;
        tabA.GiveUp(DateTime.UtcNow);
        tabB.SaveCode("newer code", DateTime.UtcNow);

        Assert.True(await store.TryUpdateAsync(tabA, Token));
        Assert.False(await store.TryUpdateAsync(tabB, Token));
        var stored = (await store.GetAsync(started.Id, Token))!;
        Assert.Equal(Outcome.Failed, stored.Outcome);
        Assert.Equal("code", stored.CurrentCode);
    }

    [Fact]
    public async Task Starting_twice_returns_the_same_open_attempt()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (problemId, patternId) = await SeedAsync(database);
        var store = new EfAttemptStore(database.Contexts);

        var first = await store.AddOrGetOpenAsync(Attempt.Start(problemId, patternId, "a", DateTime.UtcNow), Token);
        var second = await store.AddOrGetOpenAsync(Attempt.Start(problemId, patternId, "b", DateTime.UtcNow), Token);

        Assert.Equal(first.Id, second.Id);
        Assert.Single(await store.ListOpenAsync(Token));
    }

    [Fact]
    public async Task Times_are_read_back_as_utc()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (problemId, patternId) = await SeedAsync(database);
        var store = new EfAttemptStore(database.Contexts);
        var now = new DateTime(2026, 10, 20, 12, 0, 0, DateTimeKind.Utc);

        var started = await store.AddOrGetOpenAsync(Attempt.Start(problemId, patternId, "", now), Token);
        var stored = (await store.GetAsync(started.Id, Token))!;

        Assert.Equal(DateTimeKind.Utc, stored.StartedAt.Kind);
        Assert.Equal(now, stored.StartedAt);
    }

    [Fact]
    public async Task Pauses_round_trip_in_utc()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (problemId, patternId) = await SeedAsync(database);
        var store = new EfAttemptStore(database.Contexts);
        var now = new DateTime(2026, 10, 20, 12, 0, 0, DateTimeKind.Utc);
        var started = await store.AddOrGetOpenAsync(Attempt.Start(problemId, patternId, "", now), Token);

        var attempt = (await store.GetAsync(started.Id, Token))!;
        Assert.Empty(attempt.Pauses);
        attempt.Pause(now.AddMinutes(5));
        attempt.Resume(now.AddMinutes(15));
        attempt.Pause(now.AddMinutes(20));
        Assert.True(await store.TryUpdateAsync(attempt, Token));

        var stored = (await store.GetAsync(started.Id, Token))!;
        Assert.Equal(attempt.Pauses, stored.Pauses);
        Assert.True(stored.IsPaused);
        Assert.Equal(DateTimeKind.Utc, stored.PausedAt!.Value.Kind);
        Assert.Equal(TimeSpan.FromMinutes(10), stored.ActiveTime(now.AddHours(1)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    public async Task An_unreadable_pauses_value_reads_as_no_pauses(string value)
    {
        await using var database = await TestDatabase.CreateAsync();
        var (problemId, patternId) = await SeedAsync(database);
        var store = new EfAttemptStore(database.Contexts);
        var started = await store.AddOrGetOpenAsync(Attempt.Start(problemId, patternId, "", DateTime.UtcNow), Token);
        await using (var db = await database.Contexts.CreateDbContextAsync(Token))
        {
            await db.Database.ExecuteSqlAsync($"UPDATE Attempts SET Pauses = {value} WHERE Id = {started.Id}", Token);
        }

        var stored = (await store.GetAsync(started.Id, Token))!;

        Assert.Empty(stored.Pauses);
        Assert.False(stored.IsPaused);
    }

    private static async Task<(int ProblemId, int PatternId)> SeedAsync(TestDatabase database)
    {
        await using var db = await database.Contexts.CreateDbContextAsync(Token);
        var pattern = new Pattern { Slug = "p", Name = "P" };
        var problem = new Problem
        {
            Slug = "s",
            Title = "T",
            StatementMarkdown = "x",
            ReferenceSolution = "x",
            ExpectedMinutes = 20,
            TimeLimitMs = 1000,
            Signature = new ProblemSignature { MethodName = "Solve", ReturnType = "int", Parameters = [] },
            Patterns = [new ProblemPattern { Pattern = pattern }],
        };
        db.Add(problem);
        await db.SaveChangesAsync(Token);
        return (problem.Id, pattern.Id);
    }
}
