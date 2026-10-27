using System.Globalization;
using LeetCoach.Core.Problems;
using LeetCoach.Core.Scheduling;

namespace LeetCoach.Core.Planning;

/// <summary>The user's planning preferences (spec §4). There is one row, for the single user.</summary>
public sealed class Settings
{
    public const int MaxProblemsPerDay = 20;

    public const int MaxNewPatternsPerDay = 10;

    public const string DefaultAnthropicModel = "claude-sonnet-5-5";

    public int Id { get; set; } = 1;

    public int ProblemsPerDay { get; set; } = 3;

    public int NewPatternsPerDay { get; set; } = 1;

    /// <summary>The chance of recalling a Pattern that FSRS schedules each Review for.</summary>
    public double DesiredRetention { get; set; } = 0.9;

    /// <summary>The difficulties the Daily Plan offers Problems at (spec §5.6). At least one.</summary>
    public Difficulties PracticeDifficulties { get; set; } = Difficulties.All;

    /// <summary>The Claude model used to generate Problems.</summary>
    public string AnthropicModel { get; set; } = DefaultAnthropicModel;

    public Settings Copy() => (Settings)MemberwiseClone();

    /// <summary>Returns what is wrong with these settings, or an empty list when they are valid.</summary>
    public IReadOnlyList<string> Validate()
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

        if (!double.IsFinite(DesiredRetention) || DesiredRetention < Fsrs.MinDesiredRetention || DesiredRetention > Fsrs.MaxDesiredRetention)
        {
            errors.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"Desired retention must be between {Fsrs.MinDesiredRetention:P0} and {Fsrs.MaxDesiredRetention:P0}."));
        }

        if (!PracticeDifficulties.IsValid())
        {
            errors.Add("Choose at least one difficulty to practise.");
        }

        if (string.IsNullOrWhiteSpace(AnthropicModel) || AnthropicModel.Length > 100)
        {
            errors.Add("The model name is missing or too long.");
        }

        return errors;
    }
}
