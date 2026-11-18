using LeetCoach.Core.Judging;
using LeetCoach.Core.Planning;
using LeetCoach.Core.Problems;
using LeetCoach.Core.Workspace;

namespace LeetCoach.Core.Tests;

/// <summary>Spec §13.1: SQL needs a server; without one it can't be turned on, and nothing else is affected.</summary>
public sealed class SqlPlanningTests
{
    private const int SqlId = 3;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sql_cant_be_turned_on_without_a_server_but_can_always_be_turned_off()
    {
        var scenario = new PlannerScenario();
        scenario.Patterns.ProblemSets.Add(new ProblemSet { Id = SqlId, Slug = "sql", Name = "SQL", Order = 3, Verification = VerificationProfile.Relational, IsActive = false });
        var engine = new FakeSqlEngine { UnavailableReason = "LocalDB isn't installed." };
        var workspace = new WorkspaceService(scenario.Problems, scenario.Attempts, new UnusedRunner(), scenario.Clock, new PauseBroadcast());
        var planner = new PlannerService(scenario.Patterns, scenario.Problems, scenario.Attempts, scenario.Settings, workspace, scenario.Clock, engine);

        var refused = await SetActiveAsync(planner, true);
        engine.UnavailableReason = null;
        var allowed = await SetActiveAsync(planner, true);
        engine.UnavailableReason = "LocalDB isn't installed.";
        var keptOn = await SetActiveAsync(planner, true);
        var turnedOff = await SetActiveAsync(planner, false);

        Assert.False(refused.Succeeded);
        Assert.Equal("SQL can't be turned on: LocalDB isn't installed.", refused.Error);
        Assert.True(allowed.Succeeded, allowed.Error);
        Assert.True(keptOn.Succeeded, keptOn.Error);
        Assert.True(turnedOff.Succeeded, turnedOff.Error);
        Assert.False(scenario.Patterns.ProblemSets.Single(s => s.Id == SqlId).IsActive);
    }

    [Fact]
    public async Task A_missing_server_never_stops_another_problem_set_being_turned_on()
    {
        var scenario = new PlannerScenario();
        var engine = new FakeSqlEngine { UnavailableReason = "LocalDB isn't installed." };
        var workspace = new WorkspaceService(scenario.Problems, scenario.Attempts, new UnusedRunner(), scenario.Clock, new PauseBroadcast());
        var planner = new PlannerService(scenario.Patterns, scenario.Problems, scenario.Attempts, scenario.Settings, workspace, scenario.Clock, engine);
        var algorithms = (await planner.GetProblemSetsAsync(Token)).Single(s => s.Id == ProblemSet.AlgorithmsId);
        algorithms.IsActive = false;
        Assert.True((await planner.SaveProblemSetSettingsAsync(algorithms, Token)).Succeeded);

        algorithms.IsActive = true;
        var saved = await planner.SaveProblemSetSettingsAsync(algorithms, Token);

        Assert.True(saved.Succeeded, saved.Error);
    }

    private static async Task<Common.OperationResult<ProblemSet>> SetActiveAsync(PlannerService planner, bool active)
    {
        var sql = (await planner.GetProblemSetsAsync(Token)).Single(s => s.Id == SqlId);
        sql.IsActive = active;
        return await planner.SaveProblemSetSettingsAsync(sql, Token);
    }

    private sealed class UnusedRunner : ICodeRunner
    {
        public Task<RunResult> RunAsync(RunRequest request, CancellationToken cancellationToken) => throw new InvalidOperationException("Planning never runs code.");
    }

    private sealed class FakeSqlEngine : ISqlEngine
    {
        public string? UnavailableReason { get; set; }

        public Task WarmUpAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
