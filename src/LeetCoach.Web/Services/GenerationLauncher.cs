using LeetCoach.Core.Generation;
using LeetCoach.Core.Problems;
using LeetCoach.Infrastructure.Generation;
using LeetCoach.Web.Components.Generation;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LeetCoach.Web.Services;

/// <summary>Starts a background generation from any page, and tells the user where to follow it.</summary>
public sealed partial class GenerationLauncher(GenerationJobs jobs, IDialogService dialogs, ISnackbar snackbar, NavigationManager navigation, ILogger<GenerationLauncher> logger)
{
    public string? UnavailableReason => jobs.UnavailableReason;

    /// <summary>Asks what to generate, with the given choices filled in, then starts it.</summary>
    public async Task AskAndStartAsync(IReadOnlyList<Pattern> patterns, int? patternId, Difficulty difficulty, Difficulties practiceDifficulties)
    {
        var parameters = new DialogParameters<GenerateDialog>
        {
            { d => d.Patterns, patterns },
            { d => d.PatternId, patternId },
            { d => d.Difficulty, difficulty },
            { d => d.PracticeDifficulties, practiceDifficulties },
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
