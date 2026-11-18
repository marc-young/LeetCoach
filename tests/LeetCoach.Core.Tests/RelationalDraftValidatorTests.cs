using LeetCoach.Core.Generation;
using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Tests;

/// <summary>
/// Spec §13.7: a SQL draft is checked by the Relational profile's requirements. It has a schema in place of a signature,
/// Test Case inputs that are one array of rows per table, and an Alternative Solution and Plausible Mistakes in place of
/// a Brute Force. These checks need no SQL Server: running the queries is verification's job.
/// </summary>
public sealed class RelationalDraftValidatorTests
{
    private static readonly DateTime Now = new(2026, 11, 3, 9, 0, 0, DateTimeKind.Utc);

    private static readonly ProblemSet Sql = new()
    {
        Id = 3, Slug = "sql", Name = "SQL", Verification = VerificationProfile.Relational, EasyMinutes = 5, MediumMinutes = 12, HardMinutes = 25,
    };

    private static readonly Pattern Aggregation = new() { Id = 30, Slug = "sql-aggregation", Name = "Aggregation", ProblemSetId = 3 };
    private static readonly Pattern Joins = new() { Id = 31, Slug = "sql-joins", Name = "Joins", ProblemSetId = 3 };
    private static readonly Pattern[] Patterns = [Aggregation, Joins];

    private const string Schema = "CREATE TABLE Orders (id int PRIMARY KEY, customer nvarchar(40) NOT NULL, amount int NOT NULL);";
    private const string Reference = "SELECT customer FROM Orders GROUP BY customer HAVING COUNT(*) > 1;";
    private const string Alternative = "SELECT DISTINCT o.customer FROM Orders o WHERE EXISTS (SELECT 1 FROM Orders p WHERE p.customer = o.customer AND p.id <> o.id);";
    private const string Threshold = "SELECT customer FROM Orders GROUP BY customer HAVING COUNT(*) > 2;";
    private const string Distinctless = "SELECT o.customer FROM Orders o JOIN Orders p ON p.customer = o.customer AND p.id <> o.id;";

    private static string Rows(string customer, int count, int firstId = 1) =>
        "{\"Orders\": [" + string.Join(", ", Enumerable.Range(firstId, count).Select(i => $"{{\"id\": {i}, \"customer\": \"{customer}\", \"amount\": 10}}")) + "]}";

    private static ProblemDraft Good => new()
    {
        Title = "Repeat Customers",
        Slug = "repeat-customers",
        ExpectedMinutes = 6,
        StatementMarkdown = "Return each customer who placed more than one order.",
        Comparison = ComparisonMode.Unordered,
        Schema = "\r\n" + Schema + "\r\n",
        VisibleTestCases = [new(Rows("Ann", 3), """[{"customer": "Ann"}]"""), new(Rows("Bo", 1), "[]")],
        HiddenTestCases =
        [
            new("""{"Orders": []}""", "[]"),
            new(Rows("Cy", 1), "[]"),
            new(Rows("Di", 4), """[{"customer": "Di"}]"""),
            new(Rows("Eli", 3), """[{"customer": "Eli"}]"""),
            new(Rows("Fay", 5), """[{"customer": "Fay"}]"""),
            new(Rows("Gus", 2), """[{"customer": "Gus"}]"""),
        ],
        Hints = ["One.", "Two."],
        ReferenceSolution = Reference,
        AlternativeSolution = Alternative,
        PlausibleMistakes =
        [
            new PlausibleMistake(Threshold, "Needs three orders instead of two."),
            new PlausibleMistake(Distinctless, "Lists a customer once for every pair of their orders."),
        ],
        SimilarLeetCodeUrl = "https://leetcode.com/problems/customer-placing-the-largest-number-of-orders/?envType=x",
        PatternSlugs = ["sql-aggregation", "sql-joins", "two-pointers"],
    };

    private static GenerationRequest Request(Difficulty difficulty = Difficulty.Easy) => new(Aggregation, difficulty, null, [], [Joins], [], Sql);

    private static DraftValidator.Conversion Convert(ProblemDraft draft) =>
        DraftValidator.ToProblem(draft, Request(), Patterns, new HashSet<string>(), Now);

    [Fact]
    public void A_good_sql_draft_becomes_a_relational_draft_problem()
    {
        var result = Convert(Good);

        var problem = Assert.IsType<Problem>(result.Problem, exactMatch: true);
        Assert.Empty(result.Errors);
        Assert.Equal(ProblemSignature.SqlQuery, problem.Signature);
        Assert.Equal(Schema, problem.Schema);
        Assert.Equal(Alternative, problem.AlternativeSolution);
        Assert.Equal([Threshold, Distinctless], problem.PlausibleMistakes.Select(m => m.Query));
        Assert.Equal("Needs three orders instead of two.", problem.PlausibleMistakes[0].Description);
        Assert.Equal("https://leetcode.com/problems/customer-placing-the-largest-number-of-orders/", problem.SimilarLeetCodeUrl);
        Assert.Equal(ComparisonMode.Unordered, problem.Comparison);
        Assert.Equal(ProblemStatus.Draft, problem.Status);
        Assert.Null(problem.BruteForceSolution);
        Assert.Null(problem.PlainSolution);
        Assert.DoesNotContain(problem.TestCases, t => t.IsLarge);
        Assert.Equal(2, problem.TestCases.Count(t => !t.IsHidden));
        Assert.Equal(6, problem.TestCases.Count(t => t.IsHidden));
        Assert.Equal([Aggregation.Id, Joins.Id], problem.Patterns.OrderBy(p => p.Position).Select(p => p.PatternId));
        Assert.Empty(ProblemValidator.Validate(problem, VerificationProfile.Relational));
    }

    [Theory]
    [InlineData(ComparisonMode.Exact, ComparisonMode.Exact)]
    [InlineData(ComparisonMode.Unordered, ComparisonMode.Unordered)]
    [InlineData(ComparisonMode.Checker, ComparisonMode.Unordered)]
    public void Rows_match_in_any_order_unless_the_draft_asks_for_an_order_and_a_checker_has_no_place(ComparisonMode asked, ComparisonMode expected) =>
        Assert.Equal(expected, Convert(Good with { Comparison = asked }).Problem!.Comparison);

    [Fact]
    public void A_missing_schema_is_explained()
    {
        var result = Convert(Good with { Schema = null });

        Assert.Null(result.Problem);
        Assert.Contains(result.Errors, e => e.Contains("`schema` is empty", StringComparison.Ordinal));
    }

    [Fact]
    public void A_csharp_style_array_input_is_refused_with_the_object_message()
    {
        var result = Convert(Good with { VisibleTestCases = [new("[[1, 2]]", "[]"), Good.VisibleTestCases[1]] });

        Assert.Null(result.Problem);
        Assert.Contains(
            result.Errors,
            e => e.Contains("Visible test case 1", StringComparison.Ordinal)
                && e.Contains("must be a JSON object with one property per table", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("reference")]
    [InlineData("alternative")]
    public void A_mistake_equal_to_a_correct_solution_is_refused_whatever_its_spacing_case_and_semicolons(string which)
    {
        var copy = which == "reference"
            ? "select customer\n  from Orders  group by customer\nhaving count(*) > 1"
            : "SELECT DISTINCT o.customer FROM Orders o WHERE EXISTS (SELECT 1 FROM Orders p WHERE p.customer = o.customer AND p.id <> o.id);;";

        var result = Convert(Good with { PlausibleMistakes = [Good.PlausibleMistakes[0], new PlausibleMistake(copy, "Actually correct.")] });

        Assert.Null(result.Problem);
        Assert.Contains(result.Errors, e => e.Contains("`plausibleMistakes[1].query` is one of the correct solutions", StringComparison.Ordinal));
    }

    [Fact]
    public void Duplicate_mistakes_are_refused()
    {
        var again = Good.PlausibleMistakes[0] with { Query = Threshold.ToUpperInvariant().Replace(";", " ;", StringComparison.Ordinal), Description = "The same, again." };

        var result = Convert(Good with { PlausibleMistakes = [Good.PlausibleMistakes[0], Good.PlausibleMistakes[1], again] });

        Assert.Null(result.Problem);
        Assert.Contains(result.Errors, e => e.Contains("`plausibleMistakes[2].query` repeats an earlier Plausible Mistake", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void Too_few_or_too_many_mistakes_are_refused(int count)
    {
        var mistakes = Enumerable.Range(1, count)
            .Select(i => new PlausibleMistake($"SELECT customer FROM Orders GROUP BY customer HAVING COUNT(*) > {i + 10}", $"Mistake {i}."))
            .ToList();

        var result = Convert(Good with { PlausibleMistakes = mistakes });

        Assert.Null(result.Problem);
        Assert.Contains(result.Errors, e => e.Contains($"`plausibleMistakes` has {count} item(s); it needs between 2 and 4.", StringComparison.Ordinal));
    }

    [Fact]
    public void An_empty_description_is_refused_for_the_statement_and_for_a_mistake()
    {
        var statement = Convert(Good with { StatementMarkdown = "  " });
        var mistake = Convert(Good with { PlausibleMistakes = [Good.PlausibleMistakes[0] with { Description = " " }, Good.PlausibleMistakes[1]] });

        Assert.Null(statement.Problem);
        Assert.Contains(statement.Errors, e => e.Contains("`statementMarkdown` is empty", StringComparison.Ordinal));
        Assert.Null(mistake.Problem);
        Assert.Contains(mistake.Errors, e => e.Contains("`plausibleMistakes[0].description` is empty", StringComparison.Ordinal));
    }

    [Fact]
    public void An_invalid_schema_type_is_reported_by_the_problem_validators_message()
    {
        var bad = Good with { Schema = "CREATE TABLE Orders (id int PRIMARY KEY, customer char(3) NOT NULL, amount int NOT NULL);" };

        var result = Convert(bad);

        Assert.Null(result.Problem);
        var error = Assert.Single(result.Errors);
        Assert.StartsWith("Schema: ", error, StringComparison.Ordinal);
        Assert.Contains("char", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_pinned_mistake_that_is_missing_or_rewritten_is_reported_and_a_reformatted_copy_is_accepted()
    {
        var problem = Convert(Good).Problem!;
        var pinned = new PlausibleMistake(Threshold, "Needs three orders instead of two.");

        var kept = DraftValidator.DroppedMistakes(problem, [pinned]);
        var reformatted = DraftValidator.DroppedMistakes(problem, [pinned with { Query = "select customer\nfrom Orders\ngroup by customer\nhaving count(*)>2" }]);
        var rewritten = DraftValidator.DroppedMistakes(problem, [pinned with { Query = "SELECT customer FROM Orders GROUP BY customer HAVING COUNT(*) > 3;" }]);
        var without = problem.Clone();
        without.PlausibleMistakes = [Good.PlausibleMistakes[1]];
        var missing = DraftValidator.DroppedMistakes(without, [pinned]);

        Assert.Empty(kept);
        Assert.Empty(reformatted);
        var message = Assert.Single(rewritten);
        Assert.Contains("“Needs three orders instead of two.” is missing or changed", message, StringComparison.Ordinal);
        Assert.Contains("HAVING COUNT(*) > 3", message, StringComparison.Ordinal);
        Assert.Single(missing);
    }

    [Fact]
    public void A_sql_draft_full_of_nulls_is_reported_not_thrown()
    {
        var empty = new ProblemDraft
        {
            Title = null!,
            StatementMarkdown = null!,
            ReferenceSolution = null!,
            AlternativeSolution = null!,
            Schema = null,
            PlausibleMistakes = [null!],
            VisibleTestCases = [null!],
            Hints = [null!],
            PatternSlugs = [null!],
        };

        var result = Convert(empty);

        Assert.Null(result.Problem);
        Assert.NotEmpty(result.Errors);
    }
}
