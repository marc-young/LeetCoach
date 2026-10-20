namespace LeetCoach.Core.Common;

/// <summary>
/// The result of a user-triggered operation that can fail for expected reasons
/// (a stale tab, an Attempt that already ended), so the UI can show a message instead of crashing.
/// </summary>
public sealed class OperationResult<T>
{
    private readonly T? _value;

    private OperationResult(T? value, string? error)
    {
        _value = value;
        Error = error;
    }

    public string? Error { get; }

    public bool Succeeded => Error is null;

    public T Value => Succeeded ? _value! : throw new InvalidOperationException($"Operation failed: {Error}");

#pragma warning disable CA1000 // Factory methods on a generic result type are the clearest API here.
    public static OperationResult<T> Success(T value) => new(value, null);

    public static OperationResult<T> Failure(string error) => new(default, error);
#pragma warning restore CA1000
}
