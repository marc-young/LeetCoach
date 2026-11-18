namespace LeetCoach.Core.Problems;

/// <summary>What verification checks for a Problem Set's Problems (spec §12.3, ADR 0008).</summary>
public enum VerificationProfile
{
    /// <summary>v1's rules: large Test Cases and a Brute Force that exceeds the Time Limit on one (spec §7.3, §8.2).</summary>
    Algorithmic,

    /// <summary>No large cases and no Brute Force; at least one Answer Rule, and a Plain Solution that breaks one.</summary>
    Fluency,

    /// <summary>
    /// SQL (spec §13.2, ADR 0010): an Alternative Solution that agrees on every Test Case, and Plausible Mistakes that each
    /// fail a hidden one. No large cases, Brute Force, Answer Rules or Plain Solution.
    /// </summary>
    Relational,
}

/// <summary>
/// A separate collection of Patterns and Problems testing one kind of knowledge (spec §12.1), with its own teaching
/// order, its own section of the Daily Plan and its own Verification Profile.
/// </summary>
public sealed class ProblemSet
{
    /// <summary>Algorithms is created by the migration that introduced Problem Sets, so it always has this id.</summary>
    public const int AlgorithmsId = 1;

    public const string AlgorithmsSlug = "algorithms";

    public const int MaxProblemsPerDay = 20;

    public const int MaxNewPatternsPerDay = 10;

    public const int MaxNameLength = 60;

    public int Id { get; set; }

    /// <summary>Stable key used by the Catalogue file.</summary>
    public required string Slug { get; set; }

    public required string Name { get; set; }

    public string Description { get; set; } = "";

    /// <summary>Where the Problem Set's section appears in the Daily Plan and elsewhere.</summary>
    public int Order { get; set; }

    /// <summary>An inactive Problem Set has no section in the Daily Plan, but its schedules carry on (spec §12.2).</summary>
    public bool IsActive { get; set; } = true;

    public VerificationProfile Verification { get; set; }

    public int ProblemsPerDay { get; set; } = 3;

    public int NewPatternsPerDay { get; set; } = 1;

    /// <summary>The difficulties this Problem Set's section of the Daily Plan offers Problems at (spec §5.6). At least one.</summary>
    public Difficulties PracticeDifficulties { get; set; } = Difficulties.All;

    /// <summary>The Expected Time, in minutes, of an Easy Problem that doesn't set its own.</summary>
    public int EasyMinutes { get; set; } = 15;

    public int MediumMinutes { get; set; } = 25;

    public int HardMinutes { get; set; } = 40;

    /// <summary>v1's only Problem Set, with v1's defaults. Used when nothing is stored, so the planner always has one.</summary>
    public static ProblemSet CreateAlgorithms() => new()
    {
        Id = AlgorithmsId,
        Slug = AlgorithmsSlug,
        Name = "Algorithms",
        Description = "Data structures and algorithms: recognising which technique solves an unseen problem.",
        Order = 1,
        Verification = VerificationProfile.Algorithmic,
    };

    /// <summary>The Expected Time for a Problem in this Problem Set that doesn't set its own (spec §6.1, §12.3).</summary>
    public int DefaultExpectedMinutes(Difficulty difficulty)
    {
        var minutes = difficulty switch
        {
            Difficulty.Easy => EasyMinutes,
            Difficulty.Medium => MediumMinutes,
            _ => HardMinutes,
        };

        // A bad stored value falls back to v1's default rather than producing a Problem that fails validation.
        return minutes is >= 1 and <= ProblemValidator.MaxExpectedMinutes ? minutes : Problem.DefaultExpectedMinutes(difficulty);
    }

    /// <summary>Returns what is wrong with the planning settings, or an empty list when they are valid.</summary>
    public IReadOnlyList<string> ValidateSettings()
    {
        var errors = new List<string>();
        if (ProblemsPerDay is < 1 or > MaxProblemsPerDay)
        {
            errors.Add($"Problems per day must be between 1 and {MaxProblemsPerDay}.");
        }

        if (NewPatternsPerDay is < 0 or > MaxNewPatternsPerDay)
        {
            errors.Add($"New patterns per day must be between 0 and {MaxNewPatternsPerDay}.");
        }

        if (!PracticeDifficulties.IsValid())
        {
            errors.Add("Choose at least one difficulty to practise.");
        }

        return errors;
    }

    public ProblemSet Copy() => (ProblemSet)MemberwiseClone();
}
