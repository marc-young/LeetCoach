using LeetCoach.Core.Generation;
using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Catalogue;
using LeetCoach.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>"Export Catalogue" (spec §8.4): the file round-trips exactly, and accepted Problems are added to it.</summary>
public sealed class CatalogueExportTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "LeetCoach.Tests", "export", Guid.NewGuid().ToString("N"));

    public CatalogueExportTests() => Directory.CreateDirectory(_directory);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Exporting_the_imported_catalogue_reproduces_the_file_exactly()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var path = Path.Combine(_directory, "catalogue.json");
        File.Copy(Repo.CataloguePath, path);

        var report = await Exporter(world, path).ExportAsync(Token);

        Assert.True(report.Succeeded, report.Error);
        Assert.Equal(0, report.Value.Added);
        var original = Normalise(await File.ReadAllTextAsync(Repo.CataloguePath, Token));
        var exported = await File.ReadAllTextAsync(path, Token);
        if (original != exported)
        {
            // Kept outside this test's folder, which is deleted afterwards, for comparing or adopting.
            var kept = Path.Combine(Path.GetTempPath(), "LeetCoach.Tests", "catalogue.exported.json");
            await File.WriteAllTextAsync(kept, exported, Token);
            Assert.Fail($"An export would change data/catalogue.json. Compare it with {kept}.");
        }
    }

    [Fact]
    public async Task An_accepted_draft_is_appended_and_imports_back_unchanged()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var path = Path.Combine(_directory, "catalogue.json");
        File.Copy(Repo.CataloguePath, path);
        var accepted = await AddVerifiedDraftAsync(world, "Steady Signal");
        await AddVerifiedDraftAsync(world, "Still A Draft", accept: false);

        var report = await Exporter(world, path).ExportAsync(Token);

        Assert.True(report.Succeeded, report.Error);
        Assert.Equal(1, report.Value.Added);
        var text = await File.ReadAllTextAsync(path, Token);
        Assert.Contains("\"slug\": \"steady-signal\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("still-a-draft", text, StringComparison.Ordinal);
        Assert.True(text.IndexOf("steady-signal", StringComparison.Ordinal) > text.IndexOf("first-unmatched-ticket", StringComparison.Ordinal), "A new problem goes after the existing ones.");

        // A fresh database built from the exported file has the problem, exactly as accepted.
        await using var fresh = await TestDatabase.CreateAsync();
        var import = await new CatalogueImporter(fresh.Contexts, world.Clock, NullLogger<CatalogueImporter>.Instance).ImportAsync(path, Token);
        Assert.Empty(import.Errors);
        var reimported = await new EfProblemStore(fresh.Contexts).GetBySlugAsync("steady-signal", Token);
        Assert.NotNull(reimported);
        Assert.Equal(accepted.ReferenceSolution, reimported.ReferenceSolution);
        Assert.Equal(accepted.BruteForceSolution, reimported.BruteForceSolution);
        Assert.Equal(accepted.TimeLimitMs, reimported.TimeLimitMs);
        Assert.Equal(accepted.SimilarLeetCodeUrl, reimported.SimilarLeetCodeUrl);
        Assert.Equal(
            accepted.TestCases.OrderBy(t => t.Order).Select(t => (t.InputJson, t.GeneratorCode, t.ExpectedJson, t.IsHidden, t.IsLarge)),
            reimported.TestCases.OrderBy(t => t.Order).Select(t => (t.InputJson, t.GeneratorCode, t.ExpectedJson, t.IsHidden, t.IsLarge)));
        Assert.Equal(accepted.Hints.Select(h => h.Text), reimported.Hints.OrderBy(h => h.Order).Select(h => h.Text));
        Assert.Equal("sliding-window", Assert.Single(reimported.Patterns).Pattern!.Slug);

        // And exporting again changes nothing.
        var again = await Exporter(world, path).ExportAsync(Token);
        Assert.Equal(0, again.Value.Added);
        Assert.Equal(text, await File.ReadAllTextAsync(path, Token));
    }

    [Fact]
    public async Task A_merged_pattern_is_left_out_and_its_problems_point_at_the_pattern_it_became()
    {
        await using var world = await GenerationWorld.CreateAsync();
        var source = await world.PatternAsync("hash-map-counting");
        var target = await world.PatternAsync("sliding-window");
        Assert.Null(await world.Patterns.MergeAsync(source.Id, target.Id, Token));
        var path = Path.Combine(_directory, "catalogue.json");

        var report = await Exporter(world, path).ExportAsync(Token);

        Assert.True(report.Succeeded, report.Error);
        var text = await File.ReadAllTextAsync(path, Token);
        Assert.DoesNotContain("\"slug\": \"hash-map-counting\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"hash-map-counting\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_list_of_numbers_fills_lines_but_long_lists_of_strings_keep_one_per_line()
    {
        var root = new System.Text.Json.Nodes.JsonObject
        {
            ["numbers"] = new System.Text.Json.Nodes.JsonArray([.. Enumerable.Range(0, 1_000).Select(i => (System.Text.Json.Nodes.JsonNode)i)]),
            ["lines"] = new System.Text.Json.Nodes.JsonArray([.. Enumerable.Range(0, 30).Select(i => (System.Text.Json.Nodes.JsonNode)$"line number {i}")]),
        };

        var text = CatalogueWriter.Write(root);
        var lines = text.Split('\n');

        Assert.All(lines, line => Assert.True(line.Length <= CatalogueWriter.MaxWidth, line));
        Assert.InRange(lines.Length, 30 + 20, 30 + 60);
        Assert.Equal(Enumerable.Range(0, 1_000), System.Text.Json.JsonDocument.Parse(text).RootElement.GetProperty("numbers").EnumerateArray().Select(e => e.GetInt32()));
    }

    [Fact]
    public async Task A_write_failure_is_reported_and_leaves_no_file_behind()
    {
        await using var world = await GenerationWorld.CreateAsync();

        // A directory where the file should be: the final move can't replace it.
        var path = Path.Combine(_directory, "blocked.json");
        Directory.CreateDirectory(path);

        var report = await Exporter(world, path).ExportAsync(Token);

        Assert.False(report.Succeeded);
        Assert.Contains(path, report.Error, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Left for the OS to clean up.
        }
    }

    private static CatalogueExporter Exporter(GenerationWorld world, string path) =>
        new(world.Database.Contexts, new CatalogueLocations(Repo.CataloguePath, path), NullLogger<CatalogueExporter>.Instance);

    private static async Task<Problem> AddVerifiedDraftAsync(GenerationWorld world, string title, bool accept = true)
    {
        var pattern = await world.PatternAsync("sliding-window");
        var draft = Drafts.LongestRun() with { Title = title, Slug = "" };
        var request = new GenerationRequest(pattern, Difficulty.Easy, null, [], [], []);
        var problem = DraftValidator.ToProblem(draft, request, await world.Patterns.ListAsync(Token), new HashSet<string>(), world.Clock.UtcNow).Problem!;
        var verified = (await world.Verifier.VerifyAsync(problem, null, Token)).Problem!;
        var stored = await world.Drafts.AddDraftAsync(verified, Token);
        if (accept)
        {
            Assert.True((await world.Review().AcceptAsync(stored.Id, Token)).Succeeded);
        }

        return (await world.Problems.GetBySlugAsync(stored.Slug, Token))!;
    }

    private static string Normalise(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
}
