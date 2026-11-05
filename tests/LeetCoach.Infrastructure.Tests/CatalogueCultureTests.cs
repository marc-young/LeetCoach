using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;
using LeetCoach.Core.Workspace;
using LeetCoach.Infrastructure.Catalogue;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>
/// Culture bugs must fail in the LINQ Problem Set (ADR 0009). The judge runs under tr-TR, but that only catches a
/// bug when a Test Case exercises it. So every LINQ Problem's own solutions must be culture-safe, and every
/// culture-naive variant of its Reference Solution (what a solver who forgot about culture would write) must fail
/// at least one Test Case, unless no input the statement allows can tell the two apart.
/// </summary>
public sealed class CatalogueCultureTests
{
    /// <summary>
    /// Variants no allowed input can expose, keyed by slug and variant, with the reason. A Reference Solution edit
    /// that moves a line makes its entry stale, and <see cref="Every_exemption_names_a_real_variant"/> reports it.
    /// </summary>
    private static readonly Dictionary<(string Slug, string Variant), string> Indistinguishable = new()
    {
        [("box-office-seat-counts", "line 8: InvariantCulture → CurrentCulture")] =
            "int.TryParse with NumberStyles.Integer reads the same under tr-TR: the same signs, and no separators.",
        [("readings-for-a-key", "line 10: InvariantCulture → CurrentCulture")] =
            "int.TryParse with NumberStyles.Integer reads the same under tr-TR: the same signs, and no separators.",
        [("trail-log-tidy-up", "line 21: InvariantCulture → CurrentCulture")] =
            "Only ASCII digits reach int.TryParse with NumberStyles.None, which every culture reads alike.",
        [("fresh-circuit-rides", "line 18: drop StringComparer.Ordinal from OrderBy")] =
            "The sort only picks one rotation to stand for a circuit. Any total order picks the same one for equal circuits, and culture order never ties two different routes of letters, digits and hyphens.",
        [("catalogue-sheet-printer", "line 34: string.CompareOrdinal → string.Compare")] =
            "It compares digit runs of equal length, where culture and ordinal order agree.",
        [("hold-shelf-pull-rounds", "line 11: drop StringComparer.Ordinal from ThenBy")] =
            "Member only orders slips with the same Title, and only Titles are returned.",
        [("reserved-without-a-copy-out", "line 8: StringComparer.OrdinalIgnoreCase → CurrentCultureIgnoreCase")] =
            "ExceptBy deduplicates again with OrdinalIgnoreCase, and for titles of ASCII letters, digits and spaces a culture match is also an ordinal one.",
        [("upgrade-call-sheet", "line 5: StringComparer.OrdinalIgnoreCase → CurrentCultureIgnoreCase")] =
            "Except deduplicates again with OrdinalIgnoreCase, and for references of ASCII letters and digits a culture match is also an ordinal one.",
    };

    private static readonly Lazy<Task<Dictionary<string, Problem>>> Problems = new(LoadProblemsAsync);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Every LINQ Problem whose Reference Solution has a culture-safe call that a solver could get wrong.</summary>
    public static TheoryData<string> SlugsWithVariants()
    {
        var problems = Problems.Value.GetAwaiter().GetResult();
        return [.. CatalogueTests.FluencySlugs().Select(row => (string)row.Data).Where(slug => CultureSensitivity.Variants(problems[slug].ReferenceSolution).Count > 0)];
    }

    [Theory]
    [MemberData(nameof(CatalogueTests.FluencySlugs), MemberType = typeof(CatalogueTests))]
    public async Task A_linq_problems_own_solutions_make_no_culture_sensitive_calls(string slug)
    {
        var problem = (await Problems.Value)[slug];

        Assert.Empty(CultureSensitivity.Find(problem.ReferenceSolution, problem.ProvidedTypes));
        Assert.Empty(CultureSensitivity.Find(problem.PlainSolution!, problem.ProvidedTypes));
    }

    [Theory]
    [MemberData(nameof(SlugsWithVariants))]
    public async Task Every_culture_naive_variant_of_a_linq_reference_solution_fails_a_test_case(string slug)
    {
        var problem = (await Problems.Value)[slug];
        using var runner = Runner.Create();
        var survivors = new List<string>();

        foreach (var (variant, code) in CultureSensitivity.Variants(problem.ReferenceSolution))
        {
            var result = await runner.RunAsync(
                new RunRequest(problem.Signature, problem.Comparison, problem.CheckerCode, problem.TimeLimitMs, code, WorkspaceService.AllCases(problem), RunMode.Submit, problem.AnswerRules, problem.ProvidedTypes),
                Token);

            // A variant that doesn't compile proves nothing about the Test Cases.
            Assert.True(result.Status != RunStatus.CompileError, $"{slug}, {variant}: " + string.Join("; ", result.Diagnostics.Select(d => d.Message)));
            if (result.AllPassed && !Indistinguishable.ContainsKey((slug, variant)))
            {
                survivors.Add(variant);
            }
        }

        Assert.True(survivors.Count == 0, $"{slug}: no Test Case fails the culture-naive variant(s) {string.Join("; ", survivors)}. Add a case that tells them apart (ADR 0009), or list the variant as indistinguishable with the reason.");
    }

    [Fact]
    public async Task Every_exemption_names_a_real_variant()
    {
        var problems = await Problems.Value;
        Assert.All(Indistinguishable.Keys, key =>
            Assert.Contains(key.Variant, CultureSensitivity.Variants(problems[key.Slug].ReferenceSolution).Select(v => v.Description)));
    }

    private static async Task<Dictionary<string, Problem>> LoadProblemsAsync()
    {
        await using var database = await TestDatabase.CreateAsync();
        await new CatalogueImporter(database.Contexts, new FixedClock(DateTime.UtcNow), NullLogger<CatalogueImporter>.Instance).ImportAsync(Repo.CataloguePath, CancellationToken.None);
        await using var db = await database.Contexts.CreateDbContextAsync();
        var problems = await db.Problems.Include(p => p.TestCases).Include(p => p.Patterns).AsSplitQuery().ToListAsync();
        return problems.ToDictionary(p => p.Slug, StringComparer.Ordinal);
    }
}
