namespace LeetCoach.Infrastructure.Judging;

/// <summary>
/// One run at a time, across every judge (spec §7.2, §13.3): timings stay meaningful, and a burst of clicks queues instead
/// of piling up processes or databases. The C# runner and the SQL runner share the one instance the app registers.
/// </summary>
internal sealed class JudgeGate : IDisposable
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    /// <summary>Waits for the gate. Returns false, rather than throwing, if the wait is cancelled.</summary>
    public async Task<bool> EnterAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _semaphore.WaitAsync(cancellationToken);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    public void Exit() => _semaphore.Release();

    public void Dispose() => _semaphore.Dispose();
}
