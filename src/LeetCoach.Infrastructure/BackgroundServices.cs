using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;
using LeetCoach.Core.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LeetCoach.Infrastructure;

/// <summary>Closes Attempts with no activity for 24 hours as Failed (spec §6.6), every half hour.</summary>
internal sealed partial class AbandonedAttemptSweeper(IServiceScopeFactory scopes, ILogger<AbandonedAttemptSweeper> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var closed = await scope.ServiceProvider.GetRequiredService<WorkspaceService>().CloseAbandonedAttemptsAsync(stoppingToken);
                if (closed > 0)
                {
                    LogClosed(closed);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // A failed sweep is retried next time; it must never stop the app.
                LogFailed(ex);
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Closed {Count} abandoned attempt(s) as Failed")]
    private partial void LogClosed(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The abandoned-attempt sweep failed")]
    private partial void LogFailed(Exception exception);
}

/// <summary>Compiles and runs a trivial solution at startup, so the first real Run doesn't pay Roslyn's warm-up cost.</summary>
internal sealed partial class JudgeWarmup(ICodeRunner runner, ILogger<JudgeWarmup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var signature = new ProblemSignature
        {
            MethodName = "Identity",
            ReturnType = "int",
            Parameters = [new SignatureParameter("x", "int")],
        };
        var request = new RunRequest(
            signature,
            ComparisonMode.Exact,
            null,
            5_000,
            "public class Solution { public int Identity(int x) => x; }",
            [new RunCase("Warm-up", "[1]", null, "1", IsHidden: false, IsCustom: false)],
            RunMode.Run);

        try
        {
            var result = await runner.RunAsync(request, stoppingToken);
            if (!result.AllPassed)
            {
                LogUnhealthy(result.Status.ToString(), result.InternalError ?? result.FirstFailure?.Error?.Message ?? "");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogUnhealthy("Exception", ex.Message);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The judge's warm-up run didn't pass ({Status}): {Detail}")]
    private partial void LogUnhealthy(string status, string detail);
}
