using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LeetCoach.Core.Common;
using LeetCoach.Core.Planning;
using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LeetCoach.Infrastructure.Catalogue;

/// <summary>Where the Catalogue is read from on startup, and where "Export Catalogue" writes it.</summary>
public sealed record CatalogueLocations(string ImportPath, string ExportPath);

public sealed record CatalogueExportReport(string Path, int Patterns, int Problems, int Added);

/// <summary>
/// "Export Catalogue" (spec §8.4): writes every Accepted Problem and every live Pattern to <c>data/catalogue.json</c>,
/// so improvements show up in git diffs. Problems already in the file keep their place and new ones are appended,
/// and the file is replaced atomically, so a failure part-way leaves the old one intact.
/// </summary>
public sealed partial class CatalogueExporter(
    IDbContextFactory<LeetCoachDbContext> contexts,
    CatalogueLocations locations,
    ILogger<CatalogueExporter> logger)
{
    public string ExportPath => locations.ExportPath;

    public async Task<OperationResult<CatalogueExportReport>> ExportAsync(CancellationToken cancellationToken)
    {
        var path = locations.ExportPath;
        List<ProblemSet> problemSets;
        List<Pattern> patterns;
        List<Problem> problems;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken))
        {
            problemSets = await db.ProblemSets.AsNoTracking().ToListAsync(cancellationToken);
            patterns = await db.Patterns.AsNoTracking().ToListAsync(cancellationToken);
            problems = await db.Problems
                .AsNoTracking()
                .Where(p => p.Status == ProblemStatus.Accepted)
                .Include(p => p.Patterns)
                .Include(p => p.TestCases)
                .Include(p => p.Hints)
                .AsSplitQuery()
                .ToListAsync(cancellationToken);
        }

        var existingOrder = await ReadSlugOrderAsync(path, cancellationToken);
        var text = Render(problemSets, patterns, problems, existingOrder);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temporary = path + ".tmp";
            await File.WriteAllTextAsync(temporary, text, new UTF8Encoding(false), cancellationToken);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            LogFailed(ex, path);
            return OperationResult<CatalogueExportReport>.Failure($"Couldn't write the Catalogue to {path}: {ex.Message}");
        }

        var added = problems.Count(p => !existingOrder.Contains(p.Slug, StringComparer.Ordinal));
        LogExported(problems.Count, path);
        return OperationResult<CatalogueExportReport>.Success(
            new CatalogueExportReport(path, patterns.Count(p => p.MergedIntoId is null), problems.Count, added));
    }

    /// <summary>
    /// The Catalogue file's text: the Problem Sets in order, live Patterns grouped by Problem Set and in teaching order,
    /// then Problems in <paramref name="existingOrder"/> with new ones after. Planning settings are the user's and stay out.
    /// </summary>
    internal static string Render(
        IReadOnlyList<ProblemSet> problemSets, IReadOnlyList<Pattern> patterns, IReadOnlyList<Problem> problems, IReadOnlyList<string> existingOrder)
    {
        var resolve = Planner.PatternResolver(patterns);
        var slugs = patterns.ToDictionary(p => p.Id, p => p.Slug);
        var position = existingOrder.Select((slug, i) => (slug, i)).DistinctBy(x => x.slug).ToDictionary(x => x.slug, x => x.i, StringComparer.Ordinal);
        var sets = problemSets.Count > 0 ? problemSets.OrderBy(s => s.Order).ThenBy(s => s.Id).ToList() : [ProblemSet.CreateAlgorithms()];
        var setsById = sets.DistinctBy(s => s.Id).ToDictionary(s => s.Id);
        var setOrder = sets.Select((s, i) => (s.Id, i)).DistinctBy(x => x.Id).ToDictionary(x => x.Id, x => x.i);
        var patternsById = patterns.ToDictionary(p => p.Id);

        // A Problem's Problem Set is its first Pattern's; its Expected Time is left out when it is that set's default.
        ProblemSet ProblemSetOf(Problem problem) =>
            problem.Patterns.OrderBy(l => l.Position).Select(l => patternsById.GetValueOrDefault(resolve(l.PatternId))).FirstOrDefault(p => p is not null) is { } first
                && setsById.TryGetValue(first.ProblemSetId, out var set)
                ? set
                : ProblemSet.CreateAlgorithms();

        var root = new JsonObject
        {
            ["problemSets"] = new JsonArray([.. sets.Select(s => (JsonNode)new JsonObject
            {
                ["slug"] = s.Slug,
                ["name"] = s.Name,
                ["order"] = s.Order,
                ["verification"] = s.Verification.ToString(),
                ["easyMinutes"] = s.EasyMinutes,
                ["mediumMinutes"] = s.MediumMinutes,
                ["hardMinutes"] = s.HardMinutes,
                ["description"] = s.Description,
            })]),
            ["patterns"] = new JsonArray([.. patterns
                .Where(p => p.MergedIntoId is null)
                .OrderBy(p => setOrder.TryGetValue(p.ProblemSetId, out var i) ? i : int.MaxValue)
                .ThenBy(p => p.TeachingOrder)
                .ThenBy(p => p.Id)
                .Select(p => (JsonNode)ToJson(p, setsById.GetValueOrDefault(p.ProblemSetId)))]),
            ["problems"] = new JsonArray([.. problems
                .OrderBy(p => position.TryGetValue(p.Slug, out var i) ? i : int.MaxValue)
                .ThenBy(p => p.CreatedAt)
                .ThenBy(p => p.Id)
                .Select(p => (JsonNode)ToJson(p, ProblemSetOf(p), id => slugs.GetValueOrDefault(resolve(id)) ?? slugs.GetValueOrDefault(id) ?? ""))]),
        };
        return CatalogueWriter.Write(root);
    }

    private static JsonObject ToJson(Pattern pattern, ProblemSet? problemSet)
    {
        var json = new JsonObject
        {
            ["slug"] = pattern.Slug,
            ["name"] = pattern.Name,
        };

        // Left out for Algorithms, so files from before Problem Sets read the same (spec §12.8).
        if (problemSet is { Slug: not ProblemSet.AlgorithmsSlug })
        {
            json["problemSet"] = problemSet.Slug;
        }

        json["teachingOrder"] = pattern.TeachingOrder;
        json["description"] = pattern.Description;
        return json;
    }

    private static JsonObject ToJson(Problem problem, ProblemSet problemSet, Func<int, string> patternSlug)
    {
        var json = new JsonObject
        {
            ["slug"] = problem.Slug,
            ["title"] = problem.Title,
            ["difficulty"] = problem.Difficulty.ToString(),
        };

        // Left out when it's the difficulty's default, as hand-written entries do.
        if (problem.ExpectedMinutes != problemSet.DefaultExpectedMinutes(problem.Difficulty))
        {
            json["expectedMinutes"] = problem.ExpectedMinutes;
        }

        json["patterns"] = new JsonArray([.. problem.Patterns
            .OrderBy(l => l.Position)
            .Select(l => patternSlug(l.PatternId))
            .Where(s => s.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Select(s => (JsonNode)JsonValue.Create(s)!)]);
        json["statement"] = CatalogueWriter.Multiline(problem.StatementMarkdown);
        if (!string.IsNullOrWhiteSpace(problem.ProvidedTypes))
        {
            json["providedTypes"] = CatalogueWriter.Multiline(problem.ProvidedTypes);
        }

        if (problem.Schema is { } schema)
        {
            // A SQL Problem's tables take the signature's place (spec §13.8).
            json["schema"] = CatalogueWriter.Multiline(schema);
        }
        else
        {
            var signature = new JsonObject
            {
                ["methodName"] = problem.Signature.MethodName,
                ["returnType"] = problem.Signature.ReturnType,
                ["parameters"] = new JsonArray([.. problem.Signature.Parameters.Select(p => (JsonNode)new JsonObject { ["name"] = p.Name, ["type"] = p.Type })]),
            };
            if (problem.Signature.OutputParameterIndex is { } output)
            {
                signature["outputParameterIndex"] = output;
            }

            json["signature"] = signature;
        }

        json["comparison"] = problem.Comparison.ToString();
        if (problem.CheckerCode is { } checker)
        {
            json["checkerCode"] = CatalogueWriter.Multiline(checker);
        }

        json["referenceSolution"] = CatalogueWriter.Multiline(problem.ReferenceSolution);
        if (!string.IsNullOrWhiteSpace(problem.BruteForceSolution))
        {
            json["bruteForceSolution"] = CatalogueWriter.Multiline(problem.BruteForceSolution);
        }

        if (AnswerRuleCatalog.In(problem.AnswerRules) is { Count: > 0 } rules)
        {
            json["answerRules"] = new JsonArray([.. rules.Select(r => (JsonNode)JsonValue.Create(r.Rule.ToString())!)]);
        }

        if (!string.IsNullOrWhiteSpace(problem.PlainSolution))
        {
            json["plainSolution"] = CatalogueWriter.Multiline(problem.PlainSolution);
        }

        if (!string.IsNullOrWhiteSpace(problem.AlternativeSolution))
        {
            json["alternativeSolution"] = CatalogueWriter.Multiline(problem.AlternativeSolution);
        }

        if (problem.PlausibleMistakes.Count > 0)
        {
            json["plausibleMistakes"] = new JsonArray([.. problem.PlausibleMistakes.Select(m => (JsonNode)new JsonObject
            {
                ["description"] = m.Description,
                ["query"] = CatalogueWriter.Multiline(m.Query),
            })]);
        }

        json["timeLimitMs"] = problem.TimeLimitMs;
        if (problem.SimilarLeetCodeUrl is { } similar)
        {
            json["similarLeetCodeUrl"] = similar;
        }

        json["hints"] = new JsonArray([.. problem.Hints.OrderBy(h => h.Order).Select(h => (JsonNode)JsonValue.Create(h.Text)!)]);
        json["testCases"] = new JsonArray([.. problem.TestCases.OrderBy(t => t.Order).Select(t => (JsonNode)ToJson(t))]);
        return json;
    }

    private static JsonObject ToJson(TestCase testCase)
    {
        var json = new JsonObject();
        if (testCase.GeneratorCode is { } generator)
        {
            json["generator"] = CatalogueWriter.Multiline(generator);
        }
        else
        {
            json["input"] = Parse(testCase.InputJson);
        }

        json["expected"] = Parse(testCase.ExpectedJson);
        if (testCase.IsHidden)
        {
            json["hidden"] = true;
        }

        if (testCase.IsLarge)
        {
            json["large"] = true;
        }

        return json;
    }

    /// <summary>Stored JSON as a node; text that somehow isn't JSON is kept as a string rather than lost.</summary>
    private static JsonNode? Parse(string? json)
    {
        if (json is null)
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return JsonValue.Create(json);
        }
    }

    /// <summary>The Problem slugs in the current file, in order, so an export only appends; empty if there's no readable file.</summary>
    private static async Task<IReadOnlyList<string>> ReadSlugOrderAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(path))
            {
                return [];
            }

            await using var stream = File.OpenRead(path);
            using var document = await JsonDocument.ParseAsync(
                stream, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }, cancellationToken);
            return document.RootElement.TryGetProperty("problems", out var problems) && problems.ValueKind == JsonValueKind.Array
                ? problems.EnumerateArray()
                    .Where(p => p.ValueKind == JsonValueKind.Object && p.TryGetProperty("slug", out var slug) && slug.ValueKind == JsonValueKind.String)
                    .Select(p => p.GetProperty("slug").GetString()!)
                    .ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Exported {Count} problem(s) to {Path}")]
    private partial void LogExported(int count, string path);

    [LoggerMessage(Level = LogLevel.Error, Message = "Couldn't export the Catalogue to {Path}")]
    private partial void LogFailed(Exception exception, string path);
}
