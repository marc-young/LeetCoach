using System.Text.Json;

namespace LeetCoach.Harness;

/// <summary>
/// What the runner sends the harness on stdin. The harness answers with one <see cref="HarnessMessage"/>
/// per line on stdout, each line prefixed with <see cref="Nonce"/> so that anything the solution writes
/// to the real stdout can't be mistaken for a result.
/// </summary>
public sealed class HarnessJob
{
    public string Nonce { get; set; } = "";

    public string MethodName { get; set; } = "";

    public int ParameterCount { get; set; }

    /// <summary>The Problem's parameter names, for describing generated inputs.</summary>
    public List<string> ParameterNames { get; set; } = [];

    public int? OutputParameterIndex { get; set; }

    public bool UseChecker { get; set; }

    public List<HarnessCase> Cases { get; set; } = [];
}

public sealed class HarnessCase
{
    /// <summary>The case's index in the runner's list.</summary>
    public int Index { get; set; }

    public string? InputJson { get; set; }

    /// <summary>The name of a method on <see cref="HarnessHost.GeneratorsTypeName"/> that builds the arguments.</summary>
    public string? GeneratorName { get; set; }

    /// <summary>Only sent when the Problem's checker needs it.</summary>
    public string? ExpectedJson { get; set; }

    public int TimeLimitMs { get; set; }
}

public sealed class HarnessMessage
{
    public string Kind { get; set; } = "";

    public int Index { get; set; }

    public string? Status { get; set; }

    public double ElapsedMs { get; set; }

    public string? ActualJson { get; set; }

    /// <summary>For generated inputs: a truncated JSON view of the arguments.</summary>
    public string? InputDisplay { get; set; }

    public string? Console { get; set; }

    public bool ConsoleTruncated { get; set; }

    public string? ErrorType { get; set; }

    public string? ErrorMessage { get; set; }

    public int? ErrorLine { get; set; }

    public bool? CheckerPassed { get; set; }
}

public static class MessageKinds
{
    public const string Start = "start";
    public const string Result = "result";
    public const string Fatal = "fatal";
}

public static class CaseStatuses
{
    public const string Ok = "ok";
    public const string Exception = "exception";
    public const string TimeLimitExceeded = "tle";
    public const string MemoryLimitExceeded = "mle";
    public const string InvalidInput = "invalid-input";

    /// <summary>The solution broke a sequence object's limits (spec §12.5); the message explains which.</summary>
    public const string SequenceMisuse = "sequence-misuse";
}

public static class HarnessExitCodes
{
    public const int Success = 0;
    public const int Fatal = 2;
    public const int TimeLimitExceeded = 3;
}

public static class HarnessJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}
