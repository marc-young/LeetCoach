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
        modelBuilder.Entity<Pattern>(pattern =>
        {
            pattern.HasIndex(p => p.Slug).IsUnique();
            pattern.HasOne<Pattern>().WithMany().HasForeignKey(p => p.MergedIntoId).OnDelete(DeleteBehavior.Restrict);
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
            attempt.Ignore(a => a.CanChangeTarget);
        });

        modelBuilder.Entity<Settings>(settings =>
        {
            settings.Property(s => s.Id).ValueGeneratedNever();
            settings.Property(s => s.AnthropicModel).HasMaxLength(100);
        });
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        value => value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime(),
        value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
