using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Tests;

/// <summary>
/// The types slice 2 adds to signatures (spec §12.4): <c>decimal</c>, <c>Dictionary&lt;K, V&gt;</c>, <c>IEnumerable&lt;T&gt;</c>
/// and Provided Types, which are positional records a Problem declares. Bad declarations are refused with a reason rather
/// than left for the compiler to fail on, and nothing here throws on malformed input.
/// </summary>
public sealed class ProvidedTypesTests
{
    private static readonly HashSet<string> Employee = new(StringComparer.Ordinal) { "Employee" };

    [Theory]
    [InlineData("decimal", true)]
    [InlineData("decimal[]", true)]
    [InlineData("int?", true)]
    [InlineData("IEnumerable<int>", true)]
    [InlineData("IEnumerable<int[]>", true)]
    [InlineData("IEnumerable<Employee>", true)]
    [InlineData("IEnumerable< Employee >", true)]
    [InlineData("Employee", true)]
    [InlineData("Employee?", true)]
    [InlineData("Employee[]", true)]
    [InlineData("IList<Employee>", true)]
    [InlineData("Dictionary<string, int>", true)]
    [InlineData("Dictionary<char,decimal>", true)]
    [InlineData("Dictionary<long, Employee>", true)]
    [InlineData("Dictionary<string, int[]>", true)]
    [InlineData("Dictionary<int, IEnumerable<string>>", true)]
    [InlineData("Dictionary<double, int>", false)]
    [InlineData("Dictionary<Employee, int>", false)]
    [InlineData("Dictionary<string>", false)]
    [InlineData("Dictionary<string, int, int>", false)]
    [InlineData("Dictionary<string, Dictionary<string, int[]>>", false)]
    [InlineData("IEnumerable<ListNode>", false)]
    [InlineData("ListNode[]", false)]
    [InlineData("int[]?", false)]
    [InlineData("int??", false)]
    [InlineData("Manager", false)]
    [InlineData("IEnumerable<int", false)]
    [InlineData("IEnumerable<int>>", false)]
    [InlineData("IEnumerable<>", false)]
    [InlineData("IList<int>,int>", false)]
    [InlineData("?", false)]
    [InlineData("[]", false)]
    public void Signature_types_with_provided_types(string type, bool supported) =>
        Assert.Equal(supported, SignatureTypes.IsSupported(type, Employee));

    [Fact]
    public void Records_with_members_of_supported_types_parse()
    {
        var parse = ProvidedTypes.Parse("""
            // Staff and their departments.
            public record Employee(string Name, string Department, decimal Salary, int? Grade);
            public sealed record Team(string Name, IList<Employee> Members, Dictionary<string, int> Rota);
            """);

        Assert.Empty(parse.Errors);
        Assert.Equal(["Employee", "Team"], parse.Records.Select(r => r.Name));
        Assert.Equal(
            [("string", "Name"), ("IList<Employee>", "Members"), ("Dictionary<string, int>", "Rota")],
            parse.Records[1].Members.Select(m => (m.Type, m.Name)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n ")]
    public void No_source_means_no_provided_types(string? source)
    {
        var parse = ProvidedTypes.Parse(source);

        Assert.Empty(parse.Errors);
        Assert.Empty(parse.Records);
    }

    [Theory]
    [InlineData("public class Employee(string Name);", "Only positional records")]
    [InlineData("record Employee(string Name);", "public record")]
    [InlineData("public record struct Employee(string Name);", "record name")]
    [InlineData("public record class Employee(string Name);", "record name")]
    [InlineData("public record Employee { public string Name { get; init; } }", "must be positional")]
    [InlineData("public record Employee(string Name) { }", "bodies aren't allowed")]
    [InlineData("public record Employee(string Name)", "must end with `;`")]
    [InlineData("public record Employee(string Name = \"x\");", "`=` isn't expected")]
    [InlineData("public record Employee([property: X] string Name);", "`:` isn't expected")]
    [InlineData("public record Pair<T>(T Left);", "must be positional")]
    [InlineData("public record Employee(string);", "isn't `Type Name`")]
    [InlineData("public record Employee(string Name, );", "isn't `Type Name`")]
    [InlineData("public record Employee(string class);", "isn't `Type Name`")]
    [InlineData("public record Employee(Dictionary<string, int Name);", "isn't `Type Name`")]
    [InlineData("public record Employee(string Name) ; garbage", "`public record Name(...)`")]
    [InlineData("/* block */ public record Employee(string Name);", "`/` isn't expected")]
    public void Anything_but_a_positional_record_is_refused(string source, string error)
    {
        var parse = ProvidedTypes.Parse(source);

        Assert.Contains(parse.Errors, e => e.Contains(error, StringComparison.Ordinal));
        Assert.Empty(parse.Records);
    }

    [Theory]
    [InlineData("public record Solution(int Id);", "clashes with a type the judge provides")]
    [InlineData("public record ListNode(int Id);", "clashes with a type the judge provides")]
    [InlineData("public record Version(int Major);", "would hide .NET's own `Version`")]
    [InlineData("public record Enumerable(int Count);", "would hide .NET's own `Enumerable`")]
    [InlineData("public record List(int Count);", "would hide .NET's own `List`")]
    [InlineData("public record Empty();", "needs at least one member")]
    [InlineData("public record A(int X); public record A(int Y);", "declared more than once")]
    [InlineData("public record Row(int Name, string name);", "more than one member called")]
    [InlineData("public record Row(int Row);", "can't be used as a member name")]
    [InlineData("public record Row(string ToString);", "can't be used as a member name")]
    [InlineData("public record Row(float Weight);", "`Row.Weight` has type `float`")]
    [InlineData("public record Row(ListNode Head);", "`Row.Head` has type `ListNode`")]
    [InlineData("public record Row(Missing Other);", "`Row.Other` has type `Missing`")]
    public void Records_that_would_confuse_the_judge_or_the_solution_are_refused(string source, string error)
    {
        var parse = ProvidedTypes.Parse(source);

        Assert.Contains(parse.Errors, e => e.Contains(error, StringComparison.Ordinal));
    }

    [Fact]
    public void Too_much_source_or_too_many_records_is_refused()
    {
        var many = string.Concat(Enumerable.Range(0, ProvidedTypes.MaxRecords + 1).Select(i => $"public record R{i}(int X);\n"));
        var wide = "public record Wide(" + string.Join(", ", Enumerable.Range(0, ProvidedTypes.MaxMembers + 1).Select(i => $"int M{i}")) + ");";

        Assert.Contains(ProvidedTypes.Parse(many).Errors, e => e.Contains("at most", StringComparison.Ordinal));
        Assert.Contains(ProvidedTypes.Parse(wide).Errors, e => e.Contains("more than", StringComparison.Ordinal));
        Assert.Contains(ProvidedTypes.Parse(new string(' ', ProvidedTypes.MaxSourceLength) + "x").Errors, e => e.Contains("limited", StringComparison.Ordinal));
    }

    [Fact]
    public void Records_may_refer_to_each_other_in_any_order()
    {
        var parse = ProvidedTypes.Parse("""
            public record Order(Customer Buyer, IList<Line> Lines);
            public record Customer(string Name);
            public record Line(string Item, decimal Price);
            """);

        Assert.Empty(parse.Errors);
    }

    [Fact]
    public void A_problem_whose_signature_uses_its_provided_types_is_valid()
    {
        var problem = Fluency(ProblemTests.ValidProblem());
        problem.ProvidedTypes = "public record Employee(string Name, decimal Salary);";
        problem.Signature = Signature("decimal", ("staff", "IEnumerable<Employee>"));

        Assert.Empty(ProblemValidator.Validate(problem, VerificationProfile.Fluency));
    }

    [Fact]
    public void A_signature_naming_an_undeclared_type_or_broken_provided_types_are_reported()
    {
        var missing = Fluency(ProblemTests.ValidProblem());
        missing.Signature = Signature("decimal", ("staff", "IEnumerable<Employee>"));
        var broken = Fluency(ProblemTests.ValidProblem());
        broken.ProvidedTypes = "public class Employee {}";

        Assert.Contains(ProblemValidator.Validate(missing, VerificationProfile.Fluency), e => e.Contains("IEnumerable<Employee>", StringComparison.Ordinal));
        Assert.Contains(ProblemValidator.Validate(broken, VerificationProfile.Fluency), e => e.Contains("positional records", StringComparison.Ordinal));
    }

    [Fact]
    public void Query_syntax_and_method_syntax_together_are_refused()
    {
        var problem = Fluency(ProblemTests.ValidProblem());
        problem.AnswerRules = AnswerRules.NoLoops | AnswerRules.QuerySyntax | AnswerRules.MethodSyntax;

        Assert.Contains(ProblemValidator.Validate(problem, VerificationProfile.Fluency), e => e.Contains("can't both be required", StringComparison.Ordinal));
        Assert.True(AnswerRuleCatalog.AreContradictory(problem.AnswerRules));
        Assert.False(AnswerRuleCatalog.AreContradictory(AnswerRules.QuerySyntax | AnswerRules.SingleExpression));
    }

    [Fact]
    public void Every_answer_rule_has_its_own_id_from_LC0101()
    {
        Assert.Equal(["LC0101", "LC0102", "LC0103", "LC0104"], AnswerRuleCatalog.All.Select(r => r.DiagnosticId));
        Assert.Equal(AnswerRules.NoLoops | AnswerRules.SingleExpression | AnswerRules.QuerySyntax | AnswerRules.MethodSyntax, AnswerRuleCatalog.Known);
    }

    [Fact]
    public void Starter_code_shows_the_provided_types_commented_out_above_the_stub()
    {
        var problem = ProblemTests.ValidProblem();
        problem.ProvidedTypes = "// People.\r\npublic record Employee(string Name, decimal Salary);\n\npublic record Team(string Name);\n";
        problem.Signature = Signature("decimal", ("staff", "IEnumerable<Employee>"));

        var code = StarterCode.For(problem);

        Assert.StartsWith(
            "// Provided for you:\n// People.\n// public record Employee(string Name, decimal Salary);\n//\n// public record Team(string Name);\n\npublic class Solution\n",
            code,
            StringComparison.Ordinal);
        Assert.Contains("public decimal Solve(IEnumerable<Employee> staff)", code, StringComparison.Ordinal);
    }

    [Fact]
    public void A_clone_keeps_the_provided_types()
    {
        var problem = ProblemTests.ValidProblem();
        problem.ProvidedTypes = "public record Employee(string Name);";

        Assert.Equal(problem.ProvidedTypes, problem.Clone().ProvidedTypes);
    }

    [Fact]
    public void Random_fragments_never_throw()
    {
        // Pieces of the grammar glued together at random: most are nonsense, and every one must give an answer, not an exception.
        string[] pieces = ["public", " ", "sealed", "record", "Employee", "Name", "int", "decimal?", "IList", "Dictionary", "(", ")", "<", ">", "[", "]", ",", ";", "?", "{", "}", "//", "\n", "/", "=", "class", "_x", "é"];
        var random = new Random(12);
        for (var i = 0; i < 20_000; i++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(0, 24)).Select(_ => pieces[random.Next(pieces.Length)]));

            var parse = ProvidedTypes.Parse(text);
            _ = SignatureTypes.IsSupported(text, parse.Names);
            _ = SignatureTypes.IsSupported(text, Employee);
            _ = SignatureTypes.Mentions(text, ["Employee"]);
            Assert.True(parse.Errors.Count > 0 || parse.Records.Count > 0 || string.IsNullOrWhiteSpace(text) || text.Replace(" ", "", StringComparison.Ordinal).Split('\n').All(l => l.Length == 0 || l.StartsWith("//", StringComparison.Ordinal)), text);
        }
    }

    private static Problem Fluency(Problem problem)
    {
        problem.AnswerRules = AnswerRules.NoLoops;
        problem.PlainSolution = "loops";
        return problem;
    }

    private static ProblemSignature Signature(string returnType, params (string Name, string Type)[] parameters) => new()
    {
        MethodName = "Solve",
        ReturnType = returnType,
        Parameters = parameters.Select(p => new SignatureParameter(p.Name, p.Type)).ToList(),
    };
}
