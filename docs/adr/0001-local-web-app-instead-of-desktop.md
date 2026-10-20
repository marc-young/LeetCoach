# Local web app instead of a Windows desktop app

LeetCoach was first scoped as a Windows desktop app that would later become a hosted website. We instead build it as an ASP.NET Core Blazor Web App (.NET 10) that runs on `localhost`, so the version used locally is the same codebase that will later be deployed, with no desktop-to-web port. Blazor was chosen over React and TypeScript to keep the whole stack in C#.

## Considered Options

- **WPF / WinUI 3**: native, but the UI would be rewritten for the web.
- **.NET MAUI / Avalonia**: cross-platform, but their web support is weak or immature.
- **Blazor Hybrid (WPF host)**: shares components with a later web app, but still carries a desktop shell nobody needs.
- **React + TypeScript front end**: briefly chosen, then dropped to keep a single language.

## Consequences

- No native Windows integration (tray icon, toast notifications). Acceptable because the user opens the app to practise rather than relying on push reminders.
