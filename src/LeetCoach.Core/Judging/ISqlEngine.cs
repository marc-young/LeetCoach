namespace LeetCoach.Core.Judging;

/// <summary>
/// The SQL Server that runs SQL Problems' queries (spec §13.3): SQL Server Express LocalDB, unless configuration names
/// another server. Like a missing API key for generation (spec §8.5), a missing server switches only SQL off.
/// </summary>
public interface ISqlEngine
{
    /// <summary>Null when SQL Problems can be run; otherwise why not, in words for the user.</summary>
    string? UnavailableReason { get; }

    /// <summary>
    /// Starts the server in the background, so the first Run doesn't wait several seconds for it (spec §13.3). Safe to
    /// call often and never throws: a failure is reported by the Run that needs the server.
    /// </summary>
    Task WarmUpAsync(CancellationToken cancellationToken);
}
