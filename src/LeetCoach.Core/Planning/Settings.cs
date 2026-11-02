using System.Globalization;
using LeetCoach.Core.Scheduling;

namespace LeetCoach.Core.Planning;

/// <summary>
/// The user's global preferences (spec §4). There is one row, for the single user. How many Problems a day, how many new
/// Patterns and which difficulties belong to each Problem Set instead (spec §12.1).
/// </summary>
public sealed class Settings
{
    public const string DefaultAnthropicModel = "claude-sonnet-5-5";

    public int Id { get; set; } = 1;

    /// <summary>The chance of recalling a Pattern that FSRS schedules each Review for.</summary>
    public double DesiredRetention { get; set; } = 0.9;

    /// <summary>The Claude model used to generate Problems.</summary>
    public string AnthropicModel { get; set; } = DefaultAnthropicModel;

    public Settings Copy() => (Settings)MemberwiseClone();

    /// <summary>Returns what is wrong with these settings, or an empty list when they are valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (!double.IsFinite(DesiredRetention) || DesiredRetention < Fsrs.MinDesiredRetention || DesiredRetention > Fsrs.MaxDesiredRetention)
        {
            errors.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"Desired retention must be between {Fsrs.MinDesiredRetention:P0} and {Fsrs.MaxDesiredRetention:P0}."));
        }

        if (string.IsNullOrWhiteSpace(AnthropicModel) || AnthropicModel.Length > 100)
        {
            errors.Add("The model name is missing or too long.");
        }

        return errors;
    }
}
