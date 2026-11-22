# LeetCoach: where the styling lives

The UI is MudBlazor:

- the `MudTheme` (light and dark palettes) is in
  `src/LeetCoach.Web/Components/Layout/MainLayout.razor`;
- global CSS is in `src/LeetCoach.Web/wwwroot/app.css`;
- the components are in `src/LeetCoach.Web/Components/`, by area (Planner,
  Workspace, Generation, Pages).

Prefer MudBlazor components and palette colours over new CSS. Check light and
dark mode.
