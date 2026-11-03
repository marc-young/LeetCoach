using System.Collections;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace LeetCoach.Harness;

/// <summary>
/// Thrown into the solution when it breaks a sequence object's limits (spec §12.5), so an eager read of an endless
/// sequence stops at once instead of running to the Time Limit. The harness doesn't rely on it reaching the top: the
/// probe remembers the first violation, so a solution that catches this still gets the Sequence Misuse verdict.
/// </summary>
public sealed class SequenceMisuseException(string message) : InvalidOperationException(message);

/// <summary>
/// The bookkeeping behind an instrumented <c>IEnumerable&lt;T&gt;</c> argument (spec §12.5): how often it was enumerated,
/// how many elements were read, and whether any were read before the solution's method returned. Its members are
/// thread-safe, since a solution may enumerate on other threads (PLINQ, tasks).
/// </summary>
public abstract class SequenceProbe
{
    private static long _violations;

    private readonly Lock _gate = new();
    private int _passes;
    private long _reads;
    private bool _returned;

    private protected SequenceProbe(SequenceLimits limits) => Limits = limits;

    /// <summary>The parameter's name in the Problem, for the explanation.</summary>
    public string Name { get; set; } = "sequence";

    public SequenceLimits Limits { get; }

    /// <summary>The first broken limit, or null.</summary>
    public string? Violation { get; private set; }

    /// <summary>The line in the solution's own file that broke it, if known.</summary>
    public int? ViolationLine { get; private set; }

    /// <summary>When the violation happened, relative to other probes' (lower is earlier).</summary>
    public long ViolationOrder { get; private set; }

    /// <summary>Called once the solution's method has returned: reading from now on is the result being enumerated.</summary>
    public void MethodReturned()
    {
        lock (_gate)
        {
            _returned = true;
        }
    }

    private protected void BeginPass()
    {
        lock (_gate)
        {
            _passes++;
            if (Limits.MaxPasses is { } max && _passes > max)
            {
                Fail(max == 0
                    ? $"'{Name}' was enumerated, but this case doesn't allow it to be enumerated at all."
                    : $"'{Name}' was enumerated {Times(_passes)}; at most {Times(max)} {(max == 1 ? "is" : "are")} allowed. Enumerate it once, and keep what you need from that pass.");
            }
        }
    }

    /// <summary>Called before each attempt to pull an element, including the one that finds the end.</summary>
    private protected void BeforeRead()
    {
        lock (_gate)
        {
            if (Limits.Deferred && !_returned)
            {
                Fail($"'{Name}' was read before the result was enumerated, so the query isn't deferred. Build the result lazily, and leave the reading to whoever enumerates it.");
            }
        }
    }

    /// <summary>Called when an element has been found and is about to be handed over.</summary>
    private protected void Read()
    {
        lock (_gate)
        {
            _reads++;
            if (Limits.MaxRead is { } max && _reads > max)
            {
                Fail(max == 0
                    ? $"An element of '{Name}' was read, but this case doesn't allow any to be read."
                    : $"'{Name}' was read past its first {Elements(max)}; at most {max.ToString(CultureInfo.InvariantCulture)} may be read. Stop reading as soon as the answer is known.");
            }
        }
    }

    [DoesNotReturn]
    private void Fail(string message)
    {
        if (Violation is null)
        {
            Violation = message;
            ViolationLine = HarnessHost.SolutionLine(new StackTrace(fNeedFileInfo: true));
            ViolationOrder = Interlocked.Increment(ref _violations);
        }

        throw new SequenceMisuseException(Violation);
    }

    private static string Times(int count) => count switch
    {
        1 => "once",
        2 => "twice",
        _ => count.ToString(CultureInfo.InvariantCulture) + " times",
    };

    private static string Elements(int count) => count == 1 ? "element" : count.ToString(CultureInfo.InvariantCulture) + " elements";
}

/// <param name="MaxPasses">How many times the sequence may be enumerated (calls to <c>GetEnumerator</c>).</param>
/// <param name="MaxRead">How many elements may be pulled in total, across every pass.</param>
/// <param name="Deferred">Whether reading before the method returns is refused.</param>
public sealed record SequenceLimits(int? MaxPasses, int? MaxRead, bool Deferred);

/// <summary>
/// An instrumented sequence (spec §12.5): the Test Case's <c>items</c>, or its <c>cycle</c> repeated forever. It
/// deliberately implements nothing but <see cref="IEnumerable{T}"/>, so LINQ can't take a shortcut through
/// <c>ICollection&lt;T&gt;.Count</c> or an indexer: <c>Count()</c>, <c>Last()</c> and <c>ElementAt</c> really enumerate it.
/// </summary>
public sealed class TrackedSequence<T> : SequenceProbe, IEnumerable<T>
{
    private readonly T[] _items;
    private readonly bool _cycle;

    public TrackedSequence(T[] items, bool cycle, SequenceLimits limits)
        : base(limits)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (cycle && items.Length == 0)
        {
            throw new ArgumentException("A cycle needs at least one element.", nameof(items));
        }

        _items = items;
        _cycle = cycle;
    }

    public IEnumerator<T> GetEnumerator()
    {
        BeginPass();
        return new Enumerator(this);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public override string ToString() => $"TrackedSequence<{typeof(T).Name}>";

    private sealed class Enumerator(TrackedSequence<T> owner) : IEnumerator<T>
    {
        private long _position = -1;
        private T _current = default!;

        public T Current => _current;

        object? IEnumerator.Current => _current;

        public bool MoveNext()
        {
            owner.BeforeRead();
            var next = _position + 1;
            if (!owner._cycle && next >= owner._items.Length)
            {
                _position = owner._items.Length;
                return false;
            }

            owner.Read();
            _position = next;
            _current = owner._items[(int)(next % owner._items.Length)];
            return true;
        }

        public void Reset() => throw new NotSupportedException("This sequence can't be reset; call GetEnumerator again.");

        public void Dispose()
        {
        }
    }
}

/// <summary>
/// Reads a sequence object (spec §12.5) from a Test Case: <c>items</c> or <c>cycle</c>, with optional <c>maxPasses</c>,
/// <c>maxRead</c> and <c>deferred</c>. Its rules match Core's <c>SequenceInputs</c>, which checks Catalogue and draft
/// data; this copy also guards custom inputs, which reach the harness unchecked.
/// </summary>
internal static class SequenceObjects
{
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal) { "items", "cycle", "maxPasses", "maxRead", "deferred" };

    /// <summary>Whether a parameter of this type may be given a sequence object: an <c>IEnumerable&lt;T&gt;</c>.</summary>
    public static bool IsSequenceType(Type type, out Type itemType)
    {
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
        {
            itemType = type.GetGenericArguments()[0];
            return true;
        }

        itemType = typeof(object);
        return false;
    }

    public static SequenceProbe Build(JsonElement element, Type itemType)
    {
        JsonElement? items = null;
        JsonElement? cycle = null;
        int? maxPasses = null;
        int? maxRead = null;
        var deferred = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!Known.Contains(property.Name))
            {
                // Usually a typo ("maxReads"); ignoring it would silently check nothing.
                throw new HarnessInputException($"a sequence object has no property \"{Shorten(property.Name)}\" (it takes items or cycle, and maxPasses, maxRead and deferred).");
            }

            if (!seen.Add(property.Name))
            {
                throw new HarnessInputException($"the sequence object has \"{property.Name}\" more than once.");
            }

            var value = property.Value;
            switch (property.Name)
            {
                case "items":
                    items = value;
                    break;
                case "cycle":
                    cycle = value;
                    break;
                case "maxPasses":
                    maxPasses = Count(value, "maxPasses");
                    break;
                case "maxRead":
                    maxRead = Count(value, "maxRead");
                    break;
                default:
                    deferred = value.ValueKind switch
                    {
                        JsonValueKind.True => true,
                        JsonValueKind.False => false,
                        _ => throw new HarnessInputException($"deferred: {ValueConverter.Mismatch("true or false", value).Message}"),
                    };
                    break;
            }
        }

        if ((items is null) == (cycle is null))
        {
            throw new HarnessInputException("a sequence object needs exactly one of items and cycle.");
        }

        if (cycle is not null && maxRead is null)
        {
            // Without it an eager solution would read forever, and fail on the Time Limit with no explanation.
            throw new HarnessInputException("a cycle repeats forever, so it needs maxRead.");
        }

        var source = (items ?? cycle)!.Value;
        if (source.ValueKind != JsonValueKind.Array)
        {
            throw new HarnessInputException($"{(cycle is null ? "items" : "cycle")}: {ValueConverter.Mismatch("an array", source).Message}");
        }

        if (cycle is not null && source.GetArrayLength() == 0)
        {
            throw new HarnessInputException("cycle needs at least one element.");
        }

        var array = ValueConverter.FromJson(source, itemType.MakeArrayType());
        var sequenceType = typeof(TrackedSequence<>).MakeGenericType(itemType);
        return (SequenceProbe)Activator.CreateInstance(sequenceType, array, cycle is not null, new SequenceLimits(maxPasses, maxRead, deferred))!;
    }

    private static int Count(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count >= 0
            ? count
            : throw new HarnessInputException($"{name}: {ValueConverter.Mismatch("a whole number of at least 0", value).Message}");

    private static string Shorten(string text) => text.Length > 40 ? text[..40] + "…" : text;
}
