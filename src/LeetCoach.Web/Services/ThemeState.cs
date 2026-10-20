namespace LeetCoach.Web.Services;

/// <summary>Whether the page is in dark mode, shared by the layout and the code editor's theme.</summary>
public sealed class ThemeState
{
    public bool IsDark { get; private set; }

    public event Func<Task>? Changed;

    public async Task SetAsync(bool isDark)
    {
        if (IsDark == isDark)
        {
            return;
        }

        IsDark = isDark;
        if (Changed is { } handlers)
        {
            foreach (var handler in handlers.GetInvocationList().Cast<Func<Task>>())
            {
                await handler();
            }
        }
    }
}
