using System.Globalization;
using System.Text.Json;

namespace LeetCoach.Core.Problems;

/// <summary>
/// Sequence objects (spec §12.5): in a Test Case, an <c>IEnumerable&lt;T&gt;</c> parameter's value may be an object instead of
/// an array, which the harness passes as an instrumented sequence that checks how the solution consumed it:
/// <code>
/// { "items": [1, 2, 3], "maxPasses": 1, "maxRead": 2, "deferred": true }
/// { "cycle": [1, 2], "maxRead": 10 }
/// </code>
/// This checks a sequence object's shape when a Problem is stored, and describes one for test feedback. The harness
/// applies the same rules to custom inputs, and converts the elements against the parameter's item type.
/// </summary>
public static class SequenceInputs
{
    public const string Items = "items";
    public const string Cycle = "cycle";
    public const string MaxPasses = "maxPasses";
    public const string MaxRead = "maxRead";
    public const string Deferred = "deferred";

    private const string Separator = " · ";

    private static readonly HashSet<string> Known = new(StringComparer.Ordinal) { Items, Cycle, MaxPasses, MaxRead, Deferred };

    /// <summary>Whether a parameter of this signature type may be given a sequence object: a top-level <c>IEnumerable&lt;T&gt;</c>.</summary>
    public static bool IsSequenceType(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var compact = type.Replace(" ", "", StringComparison.Ordinal);
        return compact.StartsWith("IEnumerable<", StringComparison.Ordinal) && compact.EndsWith('>');
    }

    /// <summary>Whether this value, given for a parameter of this type, is a sequence object.</summary>
    public static bool IsSequenceObject(string parameterType, JsonElement value) =>
        value.ValueKind == JsonValueKind.Object && IsSequenceType(parameterType);

    /// <summary>
    /// What is wrong with a sequence object's shape, or an empty list. Element types are left to the harness, which knows
    /// the Provided Types' members; this checks what makes the case meaningless whatever the elements are.
    /// </summary>
    /// <param name="returnsSequence">Whether the method returns an <c>IEnumerable&lt;T&gt;</c>: <c>deferred</c> needs one,
    /// since only a lazy result can leave its input unread until it is enumerated.</param>
    public static IReadOnlyList<string> Validate(JsonElement value, bool returnsSequence)
    {
        var errors = new List<string>();
        if (value.ValueKind != JsonValueKind.Object)
        {
            errors.Add("a sequence object must be a JSON object.");
            return errors;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (!Known.Contains(property.Name))
            {
                errors.Add($"a sequence object has no property \"{property.Name}\" (it takes {Items} or {Cycle}, and {MaxPasses}, {MaxRead} and {Deferred}).");
            }
            else if (!seen.Add(property.Name))
            {
                errors.Add($"\"{property.Name}\" appears more than once.");
            }
        }

        var hasItems = value.TryGetProperty(Items, out var items);
        var hasCycle = value.TryGetProperty(Cycle, out var cycle);
        if (hasItems == hasCycle)
        {
            errors.Add($"a sequence object needs exactly one of {Items} and {Cycle}.");
        }
        else if (hasItems && items.ValueKind != JsonValueKind.Array)
        {
            errors.Add($"{Items} must be an array.");
        }
        else if (hasCycle && cycle.ValueKind != JsonValueKind.Array)
        {
            errors.Add($"{Cycle} must be an array.");
        }
        else if (hasCycle && cycle.GetArrayLength() == 0)
        {
            errors.Add($"{Cycle} needs at least one element.");
        }

        var hasMaxPasses = value.TryGetProperty(MaxPasses, out var maxPasses);
        if (hasMaxPasses && Count(maxPasses) is null)
        {
            errors.Add($"{MaxPasses} must be a whole number of at least 0.");
        }

        var hasMaxRead = value.TryGetProperty(MaxRead, out var maxRead);
        if (hasMaxRead && Count(maxRead) is null)
        {
            errors.Add($"{MaxRead} must be a whole number of at least 0.");
        }

        if (hasCycle && !hasMaxRead)
        {
            // Without it an eager solution would read forever and fail on the Time Limit, with no explanation.
            errors.Add($"a {Cycle} repeats forever, so it needs {MaxRead}.");
        }

        if (value.TryGetProperty(Deferred, out var deferred))
        {
            if (deferred.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                errors.Add($"{Deferred} must be true or false.");
            }
            else if (deferred.ValueKind == JsonValueKind.True && !returnsSequence)
            {
                errors.Add($"{Deferred} needs a method that returns an IEnumerable<T>: any other result is built before the method returns.");
            }
        }

        return errors;
    }

    /// <summary>
    /// A sequence object as test feedback shows it: its elements, then its limits (spec §12.5), e.g.
    /// <c>[1, 2, 3, …] repeating · read at most 10</c>. Anything else is shown as its JSON.
    /// </summary>
    public static string Describe(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return value.GetRawText();
        }

        var parts = new List<string>();
        if (value.TryGetProperty(Cycle, out var cycle) && cycle.ValueKind == JsonValueKind.Array)
        {
            parts.Add("[" + string.Join(", ", cycle.EnumerateArray().Select(e => e.GetRawText()).Append("…")) + "] repeating");
        }
        else if (value.TryGetProperty(Items, out var items) && items.ValueKind == JsonValueKind.Array)
        {
            parts.Add("[" + string.Join(", ", items.EnumerateArray().Select(e => e.GetRawText())) + "]");
        }
        else
        {
            return value.GetRawText();
        }

        if (value.TryGetProperty(MaxPasses, out var maxPasses) && Count(maxPasses) is { } passes)
        {
            parts.Add(passes switch
            {
                0 => "never enumerated",
                1 => "enumerated at most once",
                2 => "enumerated at most twice",
                _ => $"enumerated at most {passes.ToString(CultureInfo.InvariantCulture)} times",
            });
        }

        if (value.TryGetProperty(MaxRead, out var maxRead) && Count(maxRead) is { } read)
        {
            parts.Add($"read at most {read.ToString(CultureInfo.InvariantCulture)}");
        }

        if (value.TryGetProperty(Deferred, out var deferred) && deferred.ValueKind == JsonValueKind.True)
        {
            parts.Add("deferred");
        }

        return string.Join(Separator, parts);
    }

    /// <summary>One argument of a Test Case as feedback shows it: a sequence object described, anything else as its JSON.</summary>
    public static string DescribeArgument(ProblemSignature signature, int index, JsonElement value)
    {
        ArgumentNullException.ThrowIfNull(signature);
        return index >= 0 && index < signature.Parameters.Count && IsSequenceObject(signature.Parameters[index].Type, value)
            ? Describe(value)
            : value.GetRawText();
    }

    private static int? Count(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count >= 0 ? count : null;
}
