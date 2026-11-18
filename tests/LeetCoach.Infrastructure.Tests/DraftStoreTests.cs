using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Persistence;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>Replacing a Draft Problem in the store (spec §8.3, §13.7).</summary>
public sealed class DraftStoreTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Replacing_a_sql_draft_keeps_its_schema_and_saves_the_edited_queries()
    {
        await using var database = await TestDatabase.CreateAsync();
        var store = new EfDraftStore(database.Contexts);
        var added = await store.AddDraftAsync(new Problem
        {
            Slug = "idle-customers",
            Title = "Idle Customers",
            StatementMarkdown = "Find them.",
            Signature = ProblemSignature.SqlQuery,
            ReferenceSolution = "SELECT 1 AS n;",
            AlternativeSolution = "SELECT 1 AS n;",
            Schema = "CREATE TABLE T (Id INT PRIMARY KEY);",
            PlausibleMistakes = [new PlausibleMistake("SELECT 2 AS n;", "Wrong number.")],
            TestCases = [new TestCase { Order = 1, InputJson = "{\"T\": []}", ExpectedJson = "[{\"n\": 1}]" }],
        }, Token);

        var edited = added.Clone();
        edited.AlternativeSolution = "SELECT 1 AS n WHERE 1 = 1;";
        edited.PlausibleMistakes = [new PlausibleMistake("SELECT 3 AS n;", "Off by two."), new PlausibleMistake("SELECT 4 AS n;", "Off by three.")];
        edited.Schema = "CREATE TABLE Other (Id INT PRIMARY KEY);";

        Assert.True(await store.ReplaceDraftAsync(edited, Token));

        await using var db = await database.Contexts.CreateDbContextAsync(Token);
        var saved = db.Problems.Single(p => p.Id == added.Id);
        Assert.Equal("SELECT 1 AS n WHERE 1 = 1;", saved.AlternativeSolution);
        Assert.Equal([new PlausibleMistake("SELECT 3 AS n;", "Off by two."), new PlausibleMistake("SELECT 4 AS n;", "Off by three.")], saved.PlausibleMistakes);
        Assert.Equal("CREATE TABLE T (Id INT PRIMARY KEY);", saved.Schema);
    }
}
