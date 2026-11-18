using LeetCoach.Core.Generation;
using LeetCoach.Core.Problems;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>
/// The Relational profile (spec §13.2, ADR 0010) against the real SQL judge: it accepts a sound Problem, and refuses each
/// kind of weak evidence with a message the author (or the model) can act on.
/// </summary>
public sealed class RelationalVerificationTests
{
    private const string Schema = """
        CREATE TABLE Customers (id int PRIMARY KEY, name nvarchar(40) NOT NULL);
        CREATE TABLE Orders (id int PRIMARY KEY, customer_id int NOT NULL REFERENCES Customers(id), amount int NOT NULL);
        """;

    private const string Reference = "SELECT c.name, COALESCE(SUM(o.amount), 0) AS total FROM Customers c LEFT JOIN Orders o ON o.customer_id = c.id GROUP BY c.id, c.name";
    private const string Alternative = "SELECT c.name, (SELECT COALESCE(SUM(o.amount), 0) FROM Orders o WHERE o.customer_id = c.id) AS total FROM Customers c";
    private const string InnerJoin = "SELECT c.name, SUM(o.amount) AS total FROM Customers c JOIN Orders o ON o.customer_id = c.id GROUP BY c.id, c.name";
    private const string NoCoalesce = "SELECT c.name, SUM(o.amount) AS total FROM Customers c LEFT JOIN Orders o ON o.customer_id = c.id GROUP BY c.id, c.name";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_sound_problem_is_verified_with_the_flat_time_limit()
    {
        SqlJudge.SkipUnlessAvailable();

        var verification = await VerifyAsync(Spend());

        Assert.True(verification.Problem is not null, string.Join(" ", verification.Errors));
        Assert.Equal(ProblemVerifier.MinTimeLimitMs, verification.Problem.TimeLimitMs);
    }

    [Fact]
    public async Task An_alternative_solution_that_disagrees_is_reported_with_the_case()
    {
        SqlJudge.SkipUnlessAvailable();
        var problem = Spend();
        problem.AlternativeSolution = "SELECT c.name, (SELECT COALESCE(SUM(o.amount), 0) + 1 FROM Orders o WHERE o.customer_id = c.id) AS total FROM Customers c";

        var verification = await VerifyAsync(problem);

        Assert.Null(verification.Problem);
        Assert.StartsWith("The Alternative Solution disagrees on Visible test case 1", verification.Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_plausible_mistake_no_hidden_case_catches_is_named()
    {
        SqlJudge.SkipUnlessAvailable();
        var problem = Spend();

        // Without the case where a customer has no orders, neither mistake shows.
        problem.TestCases.RemoveAll(t => t.IsHidden && t.InputJson!.Contains("\"Orders\": []", StringComparison.Ordinal));

        var verification = await VerifyAsync(problem);

        Assert.Null(verification.Problem);
        Assert.Contains(verification.Errors, e => e.StartsWith("Plausible Mistake 1 (“An inner join drops customers with no orders.”) passes every hidden Test Case", StringComparison.Ordinal));
        Assert.Contains(verification.Errors, e => e.StartsWith("Plausible Mistake 2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_plausible_mistake_caught_only_by_a_visible_case_is_not_enough()
    {
        SqlJudge.SkipUnlessAvailable();
        var problem = Spend();
        problem.TestCases.RemoveAll(t => t.IsHidden && t.InputJson!.Contains("\"Orders\": []", StringComparison.Ordinal));
        problem.TestCases.Add(new TestCase { Order = 9, InputJson = NoOrders, ExpectedJson = """[{"name": "Ann", "total": 0}]""" });

        var verification = await VerifyAsync(problem);

        Assert.Contains(verification.Errors, e => e.Contains("(it only fails a visible one)", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("SELEC name FROM Customers")]
    [InlineData("DELETE FROM Orders")]
    public async Task A_plausible_mistake_must_run(string query)
    {
        SqlJudge.SkipUnlessAvailable();
        var problem = Spend();
        problem.PlausibleMistakes[1] = new PlausibleMistake(query, "Not a query at all.");

        var verification = await VerifyAsync(problem);

        Assert.Null(verification.Problem);
        Assert.Contains(verification.Errors, e => e.StartsWith("Plausible Mistake 2 (“Not a query at all.”) must be a query that runs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_alternative_solution_must_be_written_another_way()
    {
        SqlJudge.SkipUnlessAvailable();
        var problem = Spend();
        problem.AlternativeSolution = "  " + Reference.ToLowerInvariant().Replace(" ", "\n", StringComparison.Ordinal) + ";";

        var verification = await VerifyAsync(problem);

        Assert.Null(verification.Problem);
        Assert.Contains("is the Reference Solution again", verification.Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Test_data_that_breaks_a_key_is_reported_as_the_problems_fault()
    {
        SqlJudge.SkipUnlessAvailable();
        var problem = Spend();
        problem.TestCases[0].InputJson = """{"Customers": [{"id": 1, "name": "Ann"}], "Orders": [{"id": 1, "customer_id": 7, "amount": 5}]}""";

        var verification = await VerifyAsync(problem);

        Assert.Null(verification.Problem);
        Assert.Contains("break the tables' constraints", verification.Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_wrong_expected_output_is_caught_by_the_reference_solution()
    {
        SqlJudge.SkipUnlessAvailable();
        var problem = Spend();
        problem.TestCases[0].ExpectedJson = """[{"name": "Ann", "total": 31}, {"name": "Bo", "total": 0}]""";

        var verification = await VerifyAsync(problem);

        Assert.Null(verification.Problem);
        Assert.StartsWith("Visible test case 1: the Reference Solution returned", verification.Errors[0], StringComparison.Ordinal);
    }

    private const string NoOrders = """{"Customers": [{"id": 1, "name": "Ann"}], "Orders": []}""";

    private static Task<Verification> VerifyAsync(Problem problem) =>
        new ProblemVerifier(SqlJudge.Create()).VerifyAsync(problem, VerificationProfile.Relational, null, Token);

    private static Problem Spend() => new()
    {
        Slug = "spend",
        Title = "Spend",
        StatementMarkdown = "Each customer's total spend.",
        Signature = ProblemSignature.SqlQuery,
        Schema = Schema,
        Comparison = ComparisonMode.Unordered,
        ReferenceSolution = Reference,
        AlternativeSolution = Alternative,
        PlausibleMistakes =
        [
            new(InnerJoin, "An inner join drops customers with no orders."),
            new(NoCoalesce, "SUM over no rows is NULL, not 0."),
        ],
        ExpectedMinutes = 10,
        TimeLimitMs = 2000,
        Patterns = [new ProblemPattern { PatternId = 1, Position = 0 }],
        TestCases =
        [
            new TestCase
            {
                Order = 1,
                InputJson = """{"Customers": [{"id": 1, "name": "Ann"}, {"id": 2, "name": "Bo"}], "Orders": [{"id": 1, "customer_id": 1, "amount": 30}, {"id": 2, "customer_id": 2, "amount": 5}]}""",
                ExpectedJson = """[{"name": "Ann", "total": 30}, {"name": "Bo", "total": 5}]""",
            },
            new TestCase { Order = 2, InputJson = """{"Customers": [], "Orders": []}""", ExpectedJson = "[]", IsHidden = true },
            new TestCase { Order = 3, InputJson = NoOrders, ExpectedJson = """[{"name": "Ann", "total": 0}]""", IsHidden = true },
            new TestCase
            {
                Order = 4,
                InputJson = """{"Customers": [{"id": 1, "name": "Cy"}], "Orders": [{"id": 1, "customer_id": 1, "amount": 2}, {"id": 2, "customer_id": 1, "amount": 3}]}""",
                ExpectedJson = """[{"name": "Cy", "total": 5}]""",
                IsHidden = true,
            },
        ],
    };
}
