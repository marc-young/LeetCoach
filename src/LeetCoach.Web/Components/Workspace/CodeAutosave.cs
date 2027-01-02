using LeetCoach.Core.Problems;

namespace LeetCoach.Web.Components.Workspace;

/// <summary>
/// Keeps the Attempt's saved code in step with the editor: an edit starts the Attempt if there's none and is saved a
/// moment later, and an edit stays dirty until a save of it has succeeded (spec §6.2).
/// </summary>
public sealed partial class CodeAutosave(AttemptSession session, Func<Task<string?>> readCode, Func<string, Task> onRefused, ILogger logger)
    : IAsyncDisposable
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(1.5);
    private CancellationTokenSource? _pendingSave;

    // Counted rather than flagged, so an edit made while a save is in progress isn't marked saved by it.
    private int _edits;
    private int _savedEdits;

    /// <summary>The editor holds edits that aren't saved yet. Setting it false discards them.</summary>
    public bool IsDirty
    {
        get => _edits != _savedEdits;
        set
        {
            if (value)
            {
                _edits++;
            }
            else
            {
                _savedEdits = _edits;
            }
        }
    }

    /// <summary>The edits made so far. Read it before reading the code, to give <see cref="MarkSaved" /> once that code is saved.</summary>
    public int Edits => _edits;

    /// <summary>The code read after <paramref name="edits" /> edits is saved. Later edits stay unsaved.</summary>
    public void MarkSaved(int edits) => _savedEdits = Math.Max(_savedEdits, edits);

    /// <summary>The user changed the code: the first change starts the Attempt.</summary>
    public async Task EditedAsync(Problem problem)
    {
        IsDirty = true;
        if (session.Attempt is null && await readCode() is { } code)
        {
            await session.EnsureAttemptAsync(problem, code);
        }

        Schedule();
    }

    /// <summary>Saves after <see cref="SaveDelay" />, unless another edit comes first.</summary>
    public void Schedule()
    {
        _pendingSave?.Cancel();
        _pendingSave?.Dispose();
        _pendingSave = new CancellationTokenSource();
        _ = SaveAfterDelayAsync(_pendingSave.Token);
    }

    public void Cancel() => _pendingSave?.Cancel();

    /// <summary>Saves the latest edits now instead of after the delay.</summary>
    public async Task FlushAsync()
    {
        Cancel();
        await SaveNowAsync();
    }

    private async Task SaveAfterDelayAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(SaveDelay, cancellationToken);
            await SaveNowAsync();
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer edit, or the page closed.
        }
        catch (Exception ex)
        {
            AutosaveFailed(logger, ex);
        }
    }

    private async Task SaveNowAsync()
    {
        if (!IsDirty || session.Attempt is not { IsOpen: true } attempt)
        {
            return;
        }

        var edits = _edits;
        var code = await readCode();
        if (code is null)
        {
            return;
        }

        if (await session.SaveCodeAsync(attempt, code) is { } refused)
        {
            // Unsaved, not lost: e.g. another tab paused the Attempt, and the edit is saved once it resumes.
            await onRefused(refused);
            return;
        }

        // Only now: a save that threw or was cancelled leaves the edit for the next one.
        MarkSaved(edits);
    }

    /// <summary>Drops the pending save, then saves the last edits when leaving the page, if the browser is still there to ask.</summary>
    public async ValueTask DisposeAsync()
    {
        _pendingSave?.Cancel();
        _pendingSave?.Dispose();
        try
        {
            if (IsDirty && session.Attempt is { IsOpen: true } attempt && await readCode() is { } code)
            {
                await session.SaveOnLeavingAsync(attempt, code);
            }
        }
        catch (Exception ex)
        {
            LeavingSaveFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Autosave failed")]
    private static partial void AutosaveFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't save code when leaving the workspace")]
    private static partial void LeavingSaveFailed(ILogger logger, Exception exception);
}
