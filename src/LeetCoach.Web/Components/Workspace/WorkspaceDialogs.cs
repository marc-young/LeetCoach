using LeetCoach.Core.Attempts;
using LeetCoach.Core.Problems;
using LeetCoach.Web.Services;
using MudBlazor;

namespace LeetCoach.Web.Components.Workspace;

/// <summary>The dialogs the Workspace shows: confirming an action that ends or replaces work, the Outcome, and code to read.</summary>
public sealed class WorkspaceDialogs(IDialogService dialogs)
{
    public async Task<bool> ConfirmGiveUpAsync() =>
        await dialogs.ShowMessageBoxAsync(
            "Give up?",
            "This attempt will be recorded as Failed, and the problem will come back for review sooner. You can see the solution afterwards.",
            yesText: "Give up",
            cancelText: "Keep going") == true;

    public async Task<bool> ConfirmRevealSolutionAsync() =>
        await dialogs.ShowMessageBoxAsync(
            "Reveal the solution?",
            "Seeing the solution ends this attempt as Failed.",
            yesText: "Reveal",
            cancelText: "Keep going") == true;

    public async Task<bool> ConfirmResetAsync() =>
        await dialogs.ShowMessageBoxAsync("Reset your code?", "This replaces the editor's contents with the starting code.", yesText: "Reset", cancelText: "Cancel") == true;

    /// <summary>Asks how a passed Attempt went; null when the dialog was cancelled.</summary>
    public async Task<OutcomeDialog.Choice?> AskOutcomeAsync(Attempt attempt, int? expectedMinutes)
    {
        var parameters = new DialogParameters<OutcomeDialog>
        {
            { d => d.HintUsed, attempt.HintsRevealed > 0 },
            { d => d.TimeSpent, attempt.TimeSpent },
            { d => d.ExpectedMinutes, expectedMinutes },
            { d => d.PauseCount, attempt.Pauses.Count },
        };
        var dialog = await dialogs.ShowAsync<OutcomeDialog>("", parameters, new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, BackdropClick = false });
        return await dialog.Result is { Canceled: false, Data: OutcomeDialog.Choice choice } ? choice : null;
    }

    public async Task ShowSolutionAsync(Problem problem)
    {
        var parameters = new DialogParameters<CodeDialog>
        {
            { d => d.Code, problem.ReferenceSolution },
            { d => d.Caption, "One correct approach. Yours may differ and still be right." },
        };
        await dialogs.ShowAsync<CodeDialog>("Reference solution", parameters, new DialogOptions { MaxWidth = MaxWidth.Medium, FullWidth = true });
    }

    public async Task ShowCodeAsync(Attempt attempt)
    {
        var parameters = new DialogParameters<CodeDialog>
        {
            { d => d.Code, attempt.FinalCode ?? attempt.CurrentCode },
            { d => d.Caption, $"{attempt.Outcome?.ToString() ?? "Unfinished"} · {Display.EndReason(attempt.EndReason)} · {Display.LocalTime(attempt.StartedAt)}" },
        };
        await dialogs.ShowAsync<CodeDialog>("Your earlier code", parameters, new DialogOptions { MaxWidth = MaxWidth.Medium, FullWidth = true });
    }
}
