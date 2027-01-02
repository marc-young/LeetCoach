using LeetCoach.Core.Judging;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>How <see cref="CatalogueHeadroom"/> judges repeated runs, on made-up times: no judge runs here.</summary>
public sealed class CatalogueHeadroomTests
{
    private const int TimeLimitMs = 2_000;

    [Fact]
    public async Task One_slow_run_followed_by_a_fast_one_passes()
    {
        var (failure, runs) = await JudgeAsync(Passing(900, 10), Passing(20, 30));

        Assert.Null(failure);
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task A_case_over_the_ceiling_in_every_run_fails_after_five_runs()
    {
        var (failure, runs) = await JudgeAsync(
            Passing(10, 300), Passing(10, 250), Passing(10, 400), Passing(10, 260), Passing(10, 270), Passing(10, 10));

        Assert.Equal("slowest case took 250 ms of a 2000 ms limit, at its fastest over 5 runs.", failure);
        Assert.Equal(5, runs);
    }

    [Fact]
    public async Task A_first_run_within_the_ceiling_passes_after_one_run()
    {
        var (failure, runs) = await JudgeAsync(Passing(200, 5));

        Assert.Null(failure);
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task A_run_with_a_failed_case_fails_without_a_retry()
    {
        var wrong = Completed(Case(0, CaseVerdict.Passed, 10), Case(1, CaseVerdict.WrongAnswer, 10));

        var (failure, runs) = await JudgeAsync(wrong, Passing(10, 10));

        Assert.Contains("Case 2 WrongAnswer", failure, StringComparison.Ordinal);
        Assert.Equal(1, runs);
    }

    /// <summary>Judges the made-up results in order, and counts how many were asked for.</summary>
    private static async Task<(string? Failure, int Runs)> JudgeAsync(params RunResult[] results)
    {
        var runs = 0;
        var failure = await CatalogueHeadroom.FailureAsync(TimeLimitMs, () => Task.FromResult(results[runs++]));
        return (failure, runs);
    }

    private static RunResult Passing(params double[] caseMs) =>
        Completed([.. caseMs.Select((ms, i) => Case(i, CaseVerdict.Passed, ms))]);

    private static RunResult Completed(params CaseResult[] cases) =>
        new(RunStatus.Completed, [], cases, cases.Length, null, TimeSpan.Zero);

    private static CaseResult Case(int index, CaseVerdict verdict, double elapsedMs) =>
        new(index, $"Case {index + 1}", IsHidden: false, IsCustom: false, verdict, null, null, null, "", false, elapsedMs, null, null);
}
