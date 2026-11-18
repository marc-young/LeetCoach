using LeetCoach.Core.Generation;
using LeetCoach.Core.Judging;
using LeetCoach.Core.Planning;
using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Generation;
using LeetCoach.Web.Components.Generation;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LeetCoach.Web.Services;

/// <summary>Starts a background generation from any page, and tells the user where to follow it.</summary>
public sealed partial class GenerationLauncher(GenerationJobs jobs, ISqlEngine sqlEngine, IDialogService dialogs, ISnackbar snackbar, NavigationManager navigation, ILogger<GenerationLauncher> logger)
{
    public string? UnavailableReason => jobs.UnavailableReason;

    /// <summary>Why this Problem Set's Problems can't be generated (spec §12.7), or null when they can.</summary>
    public string? UnavailableReasonFor(ProblemSet problemSet) => GenerationService.UnavailableFor(problemSet, sqlEngine);

    /// <summary>
    /// Asks what to generate, then starts it. Only Patterns whose Problem Set generation supports are offered, and the
    /// difficulty starts at the one the plan would prefer for this kind of item (spec §5.6).
    /// </summary>
    public async Task AskAndStartAsync(PlannerSnapshot snapshot, int? patternId, PlanItemKind kind)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var offered = snapshot.Patterns
            .Where(p => UnavailableReasonFor(p.ProblemSet) is null)
            .OrderBy(p => p.ProblemSet.Order)
            .ThenBy(p => p.ProblemSet.Id)
            .ToList();
        if (offered.Count == 0)
        {
            snackbar.Add("None of the patterns can have problems generated yet.", Severity.Info);
            return;
        }

        var chosen = offered.FirstOrDefault(p => p.Pattern.Id == patternId);
        var problemSet = (chosen ?? offered[0]).ProblemSet;
        var parameters = new DialogParameters<GenerateDialog>
        {
            { d => d.Patterns, offered.Select(p => p.Pattern).ToList() },
            { d => d.PatternId, chosen?.Pattern.Id },
            { d => d.Difficulty, PlannerSnapshot.PreferredDifficulty(kind, problemSet) },
            { d => d.PracticeDifficulties, problemSet.PracticeDifficulties.OrAll() },
            { d => d.ProblemSets, offered.DistinctBy(p => p.Pattern.Id).ToDictionary(p => p.Pattern.Id, p => p.ProblemSet) },
        };
        var dialog = await dialogs.ShowAsync<GenerateDialog>("Generate a problem", parameters, new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true });
        if (await dialog.Result is { Canceled: false, Data: GenerationOrder order })
        {
            await StartAsync(order);
        }
    }

    public async Task<bool> StartAsync(GenerationOrder order)
    {
        try
        {
            var started = await jobs.StartAsync(order, CancellationToken.None);
            if (!started.Succeeded)
            {
                snackbar.Add(started.Error!, Severity.Warning);
                return false;
            }

            snackbar.Add(
                $"Generating {(order.Difficulty == Difficulty.Easy ? "an" : "a")} {order.Difficulty} {started.Value.PatternName} problem. It takes a few minutes.",
                Severity.Info,
                options =>
                {
                    options.Action = "Follow it in Drafts";
                    options.OnClick = _ =>
                    {
                        navigation.NavigateTo("/drafts");
                        return Task.CompletedTask;
                    };
                });
            return true;
        }
        catch (Exception ex)
        {
            LogStartFailed(logger, ex);
            snackbar.Add("Couldn't start generating. Try again.", Severity.Error);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Couldn't start a generation")]
    private static partial void LogStartFailed(ILogger logger, Exception exception);
}
