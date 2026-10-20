namespace LeetCoach.Core.Common;

/// <summary>Source of the current time, so time-dependent rules can be tested.</summary>
public interface IClock
{
    /// <summary>The current time in UTC.</summary>
    DateTime UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public DateTime UtcNow => DateTime.UtcNow;
}
