using System.Text.Json;
using LeetCoach.Core.Common;
using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LeetCoach.Infrastructure.Catalogue;

public sealed record CatalogueImportReport(int PatternsAdded, int ProblemsAdded, IReadOnlyList<string> Errors, int ProblemSetsAdded = 0)
{
    public static CatalogueImportReport Failed(string error) => new(0, 0, [error]);
}

/// <summary>
/// Loads the seed Catalogue on startup (spec §8.4). The import is idempotent: it inserts Patterns and Problems
/// whose slugs are missing and never touches existing ones, so the user's own edits survive. Invalid entries
/// are skipped and reported rather than stopping the app.
/// </summary>
public sealed partial class CatalogueImporter(
    IDbContextFactory<LeetCoachDbContext> contexts,
    IClock clock,
    ILogger<CatalogueImporter> logger)
{
    public async Task<CatalogueImportReport> ImportAsync(string path, CancellationToken cancellationToken)
    {
        CatalogueFile? file;
        try
        {
            await using var stream = File.OpenRead(path);
            file = await JsonSerializer.DeserializeAsync<CatalogueFile>(stream, CatalogueFile.JsonOptions, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            LogUnreadable(ex, path);
            return CatalogueImportReport.Failed($"Couldn't read the Catalogue at {path}: {ex.Message}");
        }

        return file is null
            ? CatalogueImportReport.Failed($"The Catalogue at {path} is empty.")
            : await ImportAsync(file, cancellationToken);
    }

    internal async Task<CatalogueImportReport> ImportAsync(CatalogueFile file, CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);

        var problemSets = await db.ProblemSets.ToDictionaryAsync(s => s.Slug, StringComparer.Ordinal, cancellationToken);
        var problemSetsAdded = 0;
        foreach (var entry in file.ProblemSets ?? [])
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Slug) || string.IsNullOrWhiteSpace(entry.Name))
            {
                errors.Add("A Problem Set is missing its slug or name.");
                continue;
            }

            if (problemSets.ContainsKey(entry.Slug))
            {
                continue;
            }

            if (!Enum.IsDefined(entry.Verification))
            {
                errors.Add($"Problem Set '{entry.Slug}': unknown Verification Profile {entry.Verification}.");
                continue;
            }

            // New to this database, so off until the user turns it on, with one Problem a day (spec §12.2).
            var problemSet = new ProblemSet
            {
                Slug = entry.Slug.Trim(),
                Name = Truncate(entry.Name.Trim(), ProblemSet.MaxNameLength),
                Description = entry.Description?.Trim() ?? "",
                Order = entry.Order,
                Verification = entry.Verification,
                IsActive = false,
                ProblemsPerDay = 1,
                NewPatternsPerDay = 1,
                EasyMinutes = entry.EasyMinutes,
                MediumMinutes = entry.MediumMinutes,
                HardMinutes = entry.HardMinutes,
            };
            db.ProblemSets.Add(problemSet);
            problemSets[problemSet.Slug] = problemSet;
            problemSetsAdded++;
        }

        await db.SaveChangesAsync(cancellationToken);
        var problemSetsById = problemSets.Values.ToDictionary(s => s.Id);

        var patterns = await db.Patterns.ToDictionaryAsync(p => p.Slug, StringComparer.Ordinal, cancellationToken);
        var patternsAdded = 0;
        foreach (var entry in file.Patterns ?? [])
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Slug) || string.IsNullOrWhiteSpace(entry.Name))
            {
                errors.Add("A Pattern is missing its slug or name.");
                continue;
            }

            if (patterns.ContainsKey(entry.Slug))
            {
                continue;
            }

            var setSlug = string.IsNullOrWhiteSpace(entry.ProblemSet) ? ProblemSet.AlgorithmsSlug : entry.ProblemSet.Trim();
            if (!problemSets.TryGetValue(setSlug, out var inSet))
            {
                errors.Add($"Pattern '{entry.Slug}': unknown Problem Set '{setSlug}'.");
                continue;
            }

            // The user may have added this Pattern by hand under another slug; use theirs rather than a duplicate. Only
            // within the same Problem Set: "Grouping" in LINQ isn't a hand-made Algorithms Pattern of that name.
            if (patterns.Values.FirstOrDefault(p => p.MergedIntoId is null && p.ProblemSetId == inSet.Id && string.Equals(p.Name.Trim(), entry.Name.Trim(), StringComparison.OrdinalIgnoreCase)) is { } sameName)
            {
                patterns[entry.Slug] = sameName;
                continue;
            }

            var pattern = new Pattern { Slug = entry.Slug, Name = entry.Name, Description = entry.Description ?? "", TeachingOrder = entry.TeachingOrder, ProblemSetId = inSet.Id };
            db.Patterns.Add(pattern);
            patterns[entry.Slug] = pattern;
            patternsAdded++;
        }

        await db.SaveChangesAsync(cancellationToken);
        patterns = ResolveMerged(patterns);

        var existing = (await db.Problems.Select(p => p.Slug).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);

        // Problems imported before brute forces existed gain the Catalogue's one. Filling a missing field can't undo an edit.
        var withoutBruteForce = await db.Problems.Where(p => p.BruteForceSolution == null).ToDictionaryAsync(p => p.Slug, StringComparer.Ordinal, cancellationToken);
        var problemsAdded = 0;
        foreach (var entry in file.Problems ?? [])
        {
            if (entry is null)
            {
                errors.Add("A Problem entry is empty.");
                continue;
            }

            if (existing.Contains(entry.Slug))
            {
                if (entry.BruteForceSolution is { } bruteForce && !string.IsNullOrWhiteSpace(bruteForce.Value) && withoutBruteForce.TryGetValue(entry.Slug, out var stored))
                {
                    stored.BruteForceSolution = bruteForce.Value;
                }

                continue;
            }

            var (problem, problemErrors) = ToProblem(entry, patterns, problemSetsById);
            if (problem is null)
            {
                errors.AddRange(problemErrors.Select(e => $"Problem '{entry.Slug}': {e}"));
                continue;
            }

            db.Problems.Add(problem);
            existing.Add(entry.Slug);
            problemsAdded++;
        }

        await db.SaveChangesAsync(cancellationToken);

        foreach (var error in errors)
        {
            LogInvalidEntry(error);
        }

        return new CatalogueImportReport(patternsAdded, problemsAdded, errors, problemSetsAdded);
    }

    private (Problem? Problem, IReadOnlyList<string> Errors) ToProblem(
        CatalogueProblem entry, Dictionary<string, Pattern> patterns, Dictionary<int, ProblemSet> problemSets)
    {
        // A SQL Problem has a schema in place of a signature (spec §13.8).
        var schema = string.IsNullOrWhiteSpace(entry.Schema?.Value) ? null : entry.Schema.Value;
        if (schema is not null && entry.Signature is not null)
        {
            return (null, ["A SQL problem has a schema, not a signature."]);
        }

        if (schema is null && entry.Signature is null)
        {
            return (null, ["The signature is missing."]);
        }

        var slugs = (entry.Patterns ?? []).ToList();
        var unknown = slugs.Where(slug => slug is null || !patterns.ContainsKey(slug)).ToList();
        if (unknown.Count > 0)
        {
            return (null, [$"Unknown Pattern(s): {string.Join(", ", unknown)}."]);
        }

        // A Problem's Patterns are all in one Problem Set (spec §12.1); its Verification Profile comes from it.
        var inSets = slugs.Select(slug => patterns[slug].ProblemSetId).Distinct().ToList();
        if (inSets.Count > 1)
        {
            return (null, ["Its Patterns are in more than one Problem Set."]);
        }

        var problemSet = inSets.Count == 1 && problemSets.TryGetValue(inSets[0], out var found) ? found : ProblemSet.CreateAlgorithms();

        var rules = AnswerRules.None;
        foreach (var name in entry.AnswerRules ?? [])
        {
            var rule = AnswerRuleCatalog.All.FirstOrDefault(r => string.Equals(r.Rule.ToString(), name?.Trim(), StringComparison.Ordinal));
            if (rule is null)
            {
                return (null, [$"Unknown Answer Rule '{name}'. Known rules: {string.Join(", ", AnswerRuleCatalog.All.Select(r => r.Rule))}."]);
            }

            rules |= rule.Rule;
        }

        var problem = new Problem
        {
            Slug = entry.Slug,
            Title = entry.Title,
            Difficulty = entry.Difficulty,
            ExpectedMinutes = entry.ExpectedMinutes ?? problemSet.DefaultExpectedMinutes(entry.Difficulty),
            StatementMarkdown = entry.Statement?.Value ?? "",
            ProvidedTypes = string.IsNullOrWhiteSpace(entry.ProvidedTypes?.Value) ? null : entry.ProvidedTypes.Value,
            Signature = entry.Signature ?? ProblemSignature.SqlQuery,
            Schema = schema,
            AlternativeSolution = string.IsNullOrWhiteSpace(entry.AlternativeSolution?.Value) ? null : entry.AlternativeSolution.Value,
            PlausibleMistakes = (entry.PlausibleMistakes ?? [])
                .Select(m => new PlausibleMistake(m?.Query?.Value ?? "", m?.Description?.Trim() ?? ""))
                .ToList(),
            Comparison = entry.Comparison,
            CheckerCode = entry.CheckerCode?.Value,
            ReferenceSolution = entry.ReferenceSolution?.Value ?? "",
            BruteForceSolution = entry.BruteForceSolution?.Value,
            AnswerRules = rules,
            PlainSolution = entry.PlainSolution?.Value,
            TimeLimitMs = entry.TimeLimitMs,
            SimilarLeetCodeUrl = entry.SimilarLeetCodeUrl,
            Status = ProblemStatus.Accepted,
            Source = ProblemSource.Seed,
            CreatedAt = clock.UtcNow,
            Patterns = slugs
                .Select(slug => patterns[slug])
                .DistinctBy(p => p.Id)
                .Select((pattern, i) => new ProblemPattern { Pattern = pattern, Position = i })
                .ToList(),
            Hints = (entry.Hints ?? []).Select((text, i) => new Hint { Order = i + 1, Text = text ?? "" }).ToList(),
            TestCases = (entry.TestCases ?? []).Where(t => t is not null).Select((t, i) => new TestCase
            {
                Order = i + 1,
                InputJson = t.Input is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } input ? Compact(input) : null,
                ExpectedJson = t.Expected.ValueKind == JsonValueKind.Undefined ? "" : Compact(t.Expected),
                IsHidden = t.Hidden,
                IsLarge = t.Large,
                GeneratorCode = t.Generator?.Value,
            }).ToList(),
        };

        var errors = ProblemValidator.Validate(problem, problemSet.Verification);
        return errors.Count == 0 ? (problem, []) : (null, errors);
    }

    private static string Truncate(string text, int length) => text.Length <= length ? text : text[..length];

    /// <summary>
    /// Maps each slug to the Pattern it stands for now: a Pattern the user merged away is replaced by the one it was
    /// merged into, so the Catalogue's Problems link to live Patterns.
    /// </summary>
    private static Dictionary<string, Pattern> ResolveMerged(Dictionary<string, Pattern> bySlug)
    {
        var byId = bySlug.Values.DistinctBy(p => p.Id).ToDictionary(p => p.Id);
        return bySlug.ToDictionary(
            entry => entry.Key,
            entry =>
            {
                var pattern = entry.Value;
                for (var hops = 0; hops <= byId.Count && pattern.MergedIntoId is { } next && byId.TryGetValue(next, out var into); hops++)
                {
                    pattern = into;
                }

                return pattern;
            },
            StringComparer.Ordinal);
    }

    /// <summary>The Catalogue file is formatted for people; stored JSON is compact, as it's shown in the UI.</summary>
    private static string Compact(JsonElement element) => JsonSerializer.Serialize(element);

    [LoggerMessage(Level = LogLevel.Error, Message = "Couldn't read the Catalogue at {Path}")]
    private partial void LogUnreadable(Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipped a Catalogue entry: {Error}")]
    private partial void LogInvalidEntry(string error);
}
