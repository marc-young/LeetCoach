using System.Globalization;
using System.Text.Json;
using LeetCoach.Core.Attempts;
using LeetCoach.Core.Judging;
using LeetCoach.Core.Planning;
using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Generation;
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
        CaseVerdict.SequenceMisuse => "Sequence Misuse",
        _ => verdict.ToString(),
    };

    /// <summary>An error as one line: a Sequence Misuse explains itself, anything else is prefixed by its type.</summary>
    public static string ErrorText(RuntimeErrorInfo error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Type == SequenceMisuseType ? error.Message : $"{error.Type}: {error.Message}";
    }

    /// <summary>The error type the judge gives a Sequence Misuse (spec §12.5).</summary>
    public const string SequenceMisuseType = "SequenceMisuse";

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

    /// <summary>Practice Difficulties as words, e.g. "Medium and Hard", or "every difficulty".</summary>
    public static string DifficultyList(Difficulties set)
    {
        var levels = set.OrAll().Levels().Select(d => d.ToString()).ToList();
        return levels.Count == Enum.GetValues<Difficulty>().Length ? "every difficulty"
            : levels.Count == 1 ? levels[0]
            : string.Join(", ", levels[..^1]) + " and " + levels[^1];
    }

    /// <summary>"an Easy", "a Medium": the article for a difficulty in a sentence.</summary>
    public static string WithArticle(Difficulty difficulty) => (difficulty == Difficulty.Easy ? "an " : "a ") + difficulty;

    /// <summary>The predicted chance of recalling a Pattern, e.g. "87%".</summary>
    public static string Recall(double? retrievability) =>
        retrievability is { } r && double.IsFinite(r) ? Math.Round(r * 100).ToString("0", CultureInfo.InvariantCulture) + "%" : "—";

    public static Color RecallColor(double? retrievability) => retrievability switch
    {
        null => Color.Default,
        >= 0.85 => Color.Success,
        >= 0.7 => Color.Warning,
        _ => Color.Error,
    };

    /// <summary>How long a Pattern is remembered, from its FSRS stability: "~12 days".</summary>
    public static string Stability(double? days) => days switch
    {
        null => "—",
        < 1 => "under a day",
        < 1.5 => "~1 day",
        < 60 => string.Create(CultureInfo.InvariantCulture, $"~{Math.Round(days.Value):0} days"),
        < 730 => string.Create(CultureInfo.InvariantCulture, $"~{days.Value / 30.4:0} months"),
        _ => string.Create(CultureInfo.InvariantCulture, $"~{days.Value / 365.25:0.#} years"),
    };

    /// <summary>When a Pattern is next due, relative to today: "due today", "due in 3 days", "2 days overdue".</summary>
    public static string Due(DateOnly? due, DateOnly today)
    {
        if (due is not { } day)
        {
            return "Not started";
        }

        var days = day.DayNumber - today.DayNumber;
        return days switch
        {
            0 => "Due today",
            1 => "Due tomorrow",
            -1 => "1 day overdue",
            < 0 => $"{-days} days overdue",
            < 14 => $"Due in {days} days",
            _ => "Due " + day.ToString("d MMM yyyy", CultureInfo.CurrentCulture),
        };
    }

    public static Color DueColor(DateOnly? due, DateOnly today) => due switch
    {
        null => Color.Default,
        { } day when day < today => Color.Error,
        { } day when day == today => Color.Warning,
        _ => Color.Default,
    };

    public static string LocalDate(DateOnly day) => day.ToString("ddd d MMM", CultureInfo.CurrentCulture);

    public static string PlanState(PlanItemState state) => state switch
    {
        PlanItemState.ToDo => "To do",
        PlanItemState.InProgress => "In progress",
        PlanItemState.AwaitingOutcome => "Passed · choose how it went",
        PlanItemState.Done => "Done",
        _ => state.ToString(),
    };

    public static string JobIcon(GenerationJobState state) => state switch
    {
        GenerationJobState.Succeeded => Icons.Material.Filled.CheckCircle,
        GenerationJobState.Failed => Icons.Material.Filled.Error,
        GenerationJobState.Cancelled => Icons.Material.Filled.Cancel,
        _ => Icons.Material.Filled.HourglassTop,
    };

    public static Color JobColor(GenerationJobState state) => state switch
    {
        GenerationJobState.Succeeded => Color.Success,
        GenerationJobState.Failed => Color.Error,
        _ => Color.Default,
    };

    public static string Comparison(ComparisonMode mode) => mode switch
    {
        ComparisonMode.Exact => "Exact match",
        ComparisonMode.Unordered => "Any order",
        ComparisonMode.UnorderedDeep => "Any order, inside and out",
        ComparisonMode.Tolerance => "Numbers within 1e-5",
        ComparisonMode.Checker => "Checked by the problem's checker",
        _ => mode.ToString(),
    };

    public static string ProblemStatus(ProblemStatus status) => status switch
    {
        Core.Problems.ProblemStatus.Draft => "Draft",
        Core.Problems.ProblemStatus.Accepted => "In the Catalogue",
        Core.Problems.ProblemStatus.Rejected => "Rejected",
        _ => status.ToString(),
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
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return inputJson;
            }

            return string.Join(", ", document.RootElement.EnumerateArray().Select((value, i) =>
                $"{(i < signature.Parameters.Count ? signature.Parameters[i].Name : $"arg{i}")} = {SequenceInputs.DescribeArgument(signature, i, value)}"));
        }
        catch (JsonException)
        {
            return inputJson;
        }
    }

    /// <summary>A visible Test Case's arguments as separate JSON values, to prefill custom inputs.</summary>
    /// <summary>JSON laid out over several lines, for a custom input to start from; the text as it is if it isn't JSON.</summary>
    public static string Indented(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return "";
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(document.RootElement, IndentedJson);
        }
        catch (JsonException)
        {
            return json;
        }
    }

    private static readonly JsonSerializerOptions IndentedJson = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static IReadOnlyList<string> ArgumentValues(string? inputJson, int count)
    {
        try
        {
            using var document = JsonDocument.Parse(inputJson ?? "[]");
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return Enumerable.Repeat("", count).ToList();
            }

            var values = document.RootElement.EnumerateArray().Select(v => v.GetRawText()).ToList();
            return values.Count == count ? values : Enumerable.Repeat("", count).ToList();
        }
        catch (JsonException)
        {
            return Enumerable.Repeat("", count).ToList();
        }
    }
}
