namespace LeetCoach.Core.Common;

/// <summary>Source of the current time, so time-dependent rules can be tested.</summary>
public interface IClock
{
    /// <summary>The current time in UTC.</summary>
    DateTime UtcNow { get; }

    /// <summary>The user's time zone, which decides where one day ends and the next begins.</summary>
    TimeZoneInfo TimeZone { get; }
}

public sealed class SystemClock : IClock
{
    public DateTime UtcNow => DateTime.UtcNow;

    public TimeZoneInfo TimeZone => TimeZoneInfo.Local;
}

public static class ClockExtensions
{
    /// <summary>The user's current local date.</summary>
    public static DateOnly Today(this IClock clock) => LocalDay(clock.UtcNow, clock.TimeZone);

    /// <summary>The local date of a UTC time in a time zone.</summary>
    public static DateOnly LocalDay(DateTime utc, TimeZoneInfo timeZone)
    {
        var asUtc = utc.Kind switch
        {
            DateTimeKind.Utc => utc,
            DateTimeKind.Local => utc.ToUniversalTime(),
            _ => DateTime.SpecifyKind(utc, DateTimeKind.Utc),
        };
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(asUtc, timeZone));
    }
}
