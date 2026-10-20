using System.Globalization;
using System.Text.Json;
using LeetCoach.Core.Attempts;
using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;
using MudBlazor;

namespace LeetCoach.Web.Services;

/// <summary>Words and colours for domain values, so every page describes them the same way.</summary>
public static class Display
{
    public static string Verdict(CaseVerdict verdict) => verdict switch
    {
        CaseVerdict.Passed => "Passed",
        CaseVerdict.WrongAnswer => "Wrong Answer",
        CaseVerdict.RuntimeError => "Runtime Error",
        CaseVerdict.TimeLimitExceeded => "Time Limit Exceeded",
        CaseVerdict.MemoryLimitExceeded => "Memory Limit Exceeded",
        CaseVerdict.InvalidInput => "Invalid Input",
        CaseVerdict.Executed => "Ran",
        _ => verdict.ToString(),
    };

    public static Color VerdictColor(CaseVerdict verdict) => verdict switch
    {
        CaseVerdict.Passed => Color.Success,
        CaseVerdict.Executed => Color.Info,
        CaseVerdict.InvalidInput => Color.Warning,
        _ => Color.Error,
    };

    public static string Outcome(Outcome outcome) => outcome.ToString();

    public static string OutcomeDescription(Outcome outcome) => outcome switch
    {
        Core.Attempts.Outcome.Failed => "Couldn't solve it, or read the solution.",
        Core.Attempts.Outcome.Hinted => "Solved it with help: a hint here, or a look elsewhere.",
        Core.Attempts.Outcome.Struggled => "Solved it alone, but slowly or with false starts.",
        Core.Attempts.Outcome.Clean => "Recognised the pattern quickly and solved it.",
        _ => "",
    };

    public static Color OutcomeColor(Outcome? outcome) => outcome switch
    {
        Core.Attempts.Outcome.Clean => Color.Success,
        Core.Attempts.Outcome.Struggled => Color.Info,
        Core.Attempts.Outcome.Hinted => Color.Warning,
        Core.Attempts.Outcome.Failed => Color.Error,
        _ => Color.Default,
    };

    public static string EndReason(AttemptEndReason? reason) => reason switch
    {
        AttemptEndReason.Passed => "Passed",
        AttemptEndReason.GaveUp => "Gave up",
        AttemptEndReason.RevealedSolution => "Revealed solution",
        AttemptEndReason.Abandoned => "Abandoned",
        _ => "In progress",
    };

    public static Color DifficultyColor(Difficulty difficulty) => difficulty switch
    {
        Difficulty.Easy => Color.Success,
        Difficulty.Medium => Color.Warning,
        _ => Color.Error,
    };

    /// <summary>A Problem's Expected Time, e.g. "~25 min".</summary>
    public static string ExpectedTime(int minutes) => $"~{minutes} min";

    public static string Duration(TimeSpan? span)
    {
        if (span is not { } value)
        {
            return "—";
        }

        return value.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)value.TotalHours}h {value.Minutes:00}m")
            : string.Create(CultureInfo.InvariantCulture, $"{value.Minutes}m {value.Seconds:00}s");
    }

    public static string Milliseconds(double ms) =>
        ms < 10 ? ms.ToString("0.0", CultureInfo.InvariantCulture) + " ms" : ms.ToString("0", CultureInfo.InvariantCulture) + " ms";

    public static string LocalTime(DateTime utc) =>
        utc.ToLocalTime().ToString("ddd d MMM, HH:mm", CultureInfo.CurrentCulture);

    /// <summary>A visible Test Case's input as <c>name = value, …</c>, for the statement's examples.</summary>
    public static string ExampleInput(ProblemSignature signature, string? inputJson)
    {
        if (inputJson is null)
        {
            return "";
        }

        try
        {
            using var document = JsonDocument.Parse(inputJson);
            return string.Join(", ", document.RootElement.EnumerateArray().Select((value, i) =>
                $"{(i < signature.Parameters.Count ? signature.Parameters[i].Name : $"arg{i}")} = {value.GetRawText()}"));
        }
        catch (JsonException)
        {
            return inputJson;
        }
    }

    /// <summary>A visible Test Case's arguments as separate JSON values, to prefill custom inputs.</summary>
    public static IReadOnlyList<string> ArgumentValues(string? inputJson, int count)
    {
        try
        {
            using var document = JsonDocument.Parse(inputJson ?? "[]");
            var values = document.RootElement.EnumerateArray().Select(v => v.GetRawText()).ToList();
            return values.Count == count ? values : Enumerable.Repeat("", count).ToList();
        }
        catch (JsonException)
        {
            return Enumerable.Repeat("", count).ToList();
        }
    }
}
