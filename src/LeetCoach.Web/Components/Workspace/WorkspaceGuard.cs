using Microsoft.JSInterop;
using MudBlazor;

namespace LeetCoach.Web.Components.Workspace;

/// <summary>Runs the Workspace's UI actions, turning any failure into a message instead of a broken page.</summary>
public sealed partial class WorkspaceGuard(ISnackbar snackbar, ILogger logger, CancellationToken lifetime)
{
    /// <summary>Cancelled when the page closes.</summary>
    public CancellationToken Lifetime => lifetime;

    public async Task RunAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (JSDisconnectedException)
        {
            // The browser is gone; nothing to show.
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            // The page closed.
        }
        catch (Exception ex)
        {
            ActionFailed(logger, ex);
            snackbar.Add("Something went wrong. Your code is saved; try again.", Severity.Error);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A workspace action failed")]
    private static partial void ActionFailed(ILogger logger, Exception exception);
}
