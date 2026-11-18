using System.Text.Json;
using LeetCoach.Core.Attempts;
using LeetCoach.Core.Planning;
using LeetCoach.Core.Problems;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace LeetCoach.Infrastructure.Persistence;

public sealed class LeetCoachDbContext(DbContextOptions<LeetCoachDbContext> options) : DbContext(options)
{
    private static readonly JsonSerializerOptions SignatureJson = new(JsonSerializerDefaults.Web);

    public DbSet<ProblemSet> ProblemSets => Set<ProblemSet>();

    public DbSet<Pattern> Patterns => Set<Pattern>();

    public DbSet<Problem> Problems => Set<Problem>();

    public DbSet<Attempt> Attempts => Set<Attempt>();

    public DbSet<Settings> Settings => Set<Settings>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite has no time zones; every DateTime is stored and read back as UTC.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<UtcDateTimeConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProblemSet>(problemSet =>
        {
            problemSet.HasIndex(s => s.Slug).IsUnique();
            problemSet.Property(s => s.Slug).HasMaxLength(60);
            problemSet.Property(s => s.Name).HasMaxLength(ProblemSet.MaxNameLength);
            problemSet.Property(s => s.Verification).HasConversion<string>();
        });

        modelBuilder.Entity<Pattern>(pattern =>
        {
            pattern.HasIndex(p => p.Slug).IsUnique();
            pattern.HasOne<Pattern>().WithMany().HasForeignKey(p => p.MergedIntoId).OnDelete(DeleteBehavior.Restrict);

            // Existing rows belong to Algorithms, which the migration creates with this id (spec §12.1).
            pattern.Property(p => p.ProblemSetId).HasDefaultValue(ProblemSet.AlgorithmsId);
            pattern.HasOne<ProblemSet>().WithMany().HasForeignKey(p => p.ProblemSetId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Problem>(problem =>
        {
            problem.HasIndex(p => p.Slug).IsUnique();
            problem.Property(p => p.Difficulty).HasConversion<string>();
            problem.Property(p => p.Comparison).HasConversion<string>();
            problem.Property(p => p.Status).HasConversion<string>();
            problem.Property(p => p.Source).HasConversion<string>();
            problem.Property(p => p.Signature).HasConversion(
                new ValueConverter<ProblemSignature, string>(
                    signature => JsonSerializer.Serialize(signature, SignatureJson),
                    json => JsonSerializer.Deserialize<ProblemSignature>(json, SignatureJson)!),
                new ValueComparer<ProblemSignature>(
                    (a, b) => a == b,
                    signature => signature.GetHashCode(),
                    signature => signature));

            problem.HasMany(p => p.Patterns).WithOne().HasForeignKey(p => p.ProblemId).OnDelete(DeleteBehavior.Cascade);
            problem.HasMany(p => p.TestCases).WithOne().HasForeignKey(t => t.ProblemId).OnDelete(DeleteBehavior.Cascade);
            problem.HasMany(p => p.Hints).WithOne().HasForeignKey(h => h.ProblemId).OnDelete(DeleteBehavior.Cascade);
            problem.Ignore(p => p.DefaultTargetPatternId);
            problem.Ignore(p => p.IsSql);

            // A JSON column, like Signature: a SQL Problem's Plausible Mistakes (spec §13.2) are only read and written with it.
            problem.Property(p => p.PlausibleMistakes)
                .HasConversion(
                    new ValueConverter<List<PlausibleMistake>, string>(
                        mistakes => MistakesJson.Write(mistakes),
                        json => MistakesJson.Read(json)),
                    new ValueComparer<List<PlausibleMistake>>(
                        (a, b) => a!.SequenceEqual(b!),
                        mistakes => mistakes.Aggregate(0, (hash, mistake) => HashCode.Combine(hash, mistake)),
                        mistakes => mistakes.ToList()))
                .HasDefaultValue(new List<PlausibleMistake>());
        });

        modelBuilder.Entity<ProblemPattern>(link =>
        {
            link.HasKey(p => new { p.ProblemId, p.PatternId });
            link.HasOne(p => p.Pattern).WithMany().HasForeignKey(p => p.PatternId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TestCase>(testCase => testCase.HasIndex(t => new { t.ProblemId, t.Order }).IsUnique());

        modelBuilder.Entity<Hint>(hint => hint.HasIndex(h => new { h.ProblemId, h.Order }).IsUnique());

        modelBuilder.Entity<Attempt>(attempt =>
        {
            attempt.Property(a => a.EndReason).HasConversion<string>();
            attempt.Property(a => a.Outcome).HasConversion<string>();
            attempt.Property(a => a.Version).IsConcurrencyToken();
            attempt.HasOne<Problem>().WithMany().HasForeignKey(a => a.ProblemId).OnDelete(DeleteBehavior.Restrict);
            attempt.HasOne<Pattern>().WithMany().HasForeignKey(a => a.TargetPatternId).OnDelete(DeleteBehavior.Restrict);
            attempt.HasIndex(a => new { a.ProblemId, a.StartedAt });

            // At most one open Attempt per Problem, even with two tabs racing to start one.
            attempt.HasIndex(a => a.ProblemId, "IX_Attempts_OneOpenPerProblem").IsUnique().HasFilter("\"EndedAt\" IS NULL");

            attempt.Ignore(a => a.IsOpen);
            attempt.Ignore(a => a.IsAwaitingOutcome);
            attempt.Ignore(a => a.TimeSpent);
            attempt.Ignore(a => a.IsPaused);
            attempt.Ignore(a => a.PausedAt);

            // A JSON column, like Signature: pauses are only ever read and written with their Attempt.
            attempt.Property(a => a.Pauses).HasConversion(
                new ValueConverter<IReadOnlyList<AttemptPause>, string>(
                    pauses => PausesJson.Write(pauses),
                    json => PausesJson.Read(json)),
                new ValueComparer<IReadOnlyList<AttemptPause>>(
                    (a, b) => a!.SequenceEqual(b!),
                    pauses => pauses.Aggregate(0, (hash, pause) => HashCode.Combine(hash, pause)),
                    pauses => pauses.ToList()));
            attempt.Ignore(a => a.CanChangeTarget);
        });

        modelBuilder.Entity<Settings>(settings =>
        {
            settings.Property(s => s.Id).ValueGeneratedNever();
            settings.Property(s => s.AnthropicModel).HasMaxLength(100);
        });
    }

    /// <summary>Reads and writes <see cref="Problem.PlausibleMistakes"/>.</summary>
    internal static class MistakesJson
    {
        public static string Write(List<PlausibleMistake> mistakes) => JsonSerializer.Serialize(mistakes, SignatureJson);

        /// <summary>A missing or unreadable value reads as no mistakes, so one bad row can't stop the app loading Problems.</summary>
        public static List<PlausibleMistake> Read(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return [];
            }

            try
            {
                return JsonSerializer.Deserialize<List<PlausibleMistake?>>(json, SignatureJson)?
                    .Where(m => m is not null)
                    .Select(m => new PlausibleMistake(m!.Query ?? "", m.Description ?? ""))
                    .ToList() ?? [];
            }
            catch (JsonException)
            {
                return [];
            }
        }
    }

    /// <summary>Reads and writes <see cref="Attempt.Pauses"/>, in UTC like every other time.</summary>
    internal static class PausesJson
    {
        public static string Write(IReadOnlyList<AttemptPause> pauses) =>
            JsonSerializer.Serialize(pauses.Select(p => new StoredPause(AsUtc(p.StartedAt), p.EndedAt is { } end ? AsUtc(end) : null)), SignatureJson);

        /// <summary>A missing or unreadable value reads as no pauses, so one bad row can't stop the app loading Attempts.</summary>
        public static IReadOnlyList<AttemptPause> Read(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return [];
            }

            try
            {
                return JsonSerializer.Deserialize<List<StoredPause>>(json, SignatureJson)?
                    .Select(p => new AttemptPause(AsUtc(p.StartedAt), p.EndedAt is { } end ? AsUtc(end) : null))
                    .ToList() ?? [];
            }
            catch (JsonException)
            {
                return [];
            }
        }

        private static DateTime AsUtc(DateTime value) => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };

        private sealed record StoredPause(DateTime StartedAt, DateTime? EndedAt);
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        value => value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime(),
        value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
