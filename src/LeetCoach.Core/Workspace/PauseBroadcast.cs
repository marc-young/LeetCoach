namespace LeetCoach.Core.Workspace;

/// <summary>
/// Tells every open tab that an Attempt was paused, resumed, or ended while paused, so the lock appears and lifts
/// everywhere at once (spec §12, pausing). One instance per app; the database stays the source of truth, and this
/// only says when to look again.
/// </summary>
public sealed class PauseBroadcast
{
    public event Action? Changed;

    public void Notify()
    {
        if (Changed is not { } handlers)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<Action>())
        {
            try
            {
                handler();
            }
#pragma warning disable CA1031 // A tab that fails to react (e.g. its circuit just closed) must not stop the others hearing.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }
}
