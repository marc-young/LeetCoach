using LeetCoach.Core.Judging;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>
/// Spec §7.3: a Problem's Time Limit is at least 10x its Reference Solution's slowest case. Other load on the machine
/// can add time to a run but never remove it, so a Problem that looks too slow is timed again and each case keeps its
/// fastest time: a one-off slow run doesn't fail it, and a solution that really is too slow is slow in every run.
/// </summary>
internal static class CatalogueHeadroom
{
    private const int Factor = 10;
    private const int MaxRuns = 5;

    /// <summary>
    /// Runs the Reference Solution, through <paramref name="run"/>, until it is fast enough or out of runs. Returns why
    /// the Problem fails, or null when it passes. A run that fails a case is never retried: that isn't noise.
    /// </summary>
    public static async Task<string?> FailureAsync(int timeLimitMs, Func<Task<RunResult>> run)
    {
        double[] fastest = [];
        for (var runs = 1; runs <= MaxRuns; runs++)
        {
            var result = await run();
            if (!result.AllPassed)
            {
                var failed = result.Cases.Where(c => c.IsFailure).Select(c => $"{c.Label} {c.Verdict} expected={c.ExpectedDisplay} actual={c.ActualDisplay}");
                return $"{result.Status}: {string.Join("; ", failed)}{result.InternalError}";
            }

            var times = result.Cases.Select(c => c.ElapsedMs);
            fastest = runs == 1 ? [.. times] : [.. fastest.Zip(times, Math.Min)];
            if (fastest.Max() * Factor <= timeLimitMs)
            {
                return null;
            }
        }

        return $"slowest case took {fastest.Max():F0} ms of a {timeLimitMs} ms limit, at its fastest over {MaxRuns} runs.";
    }
}
