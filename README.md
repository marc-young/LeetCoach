# LeetCoach

A coding-interview practice planner with a built-in workspace: solve original problems in C# in a LeetCode-style editor, with Run, Submit and detailed test feedback. Practice is scheduled by **Pattern** (sliding window, two pointers, …) rather than by problem.

- What it is and why: [`docs/spec.md`](docs/spec.md)
- The domain's vocabulary: [`CONTEXT.md`](CONTEXT.md)
- Decisions and their reasons: [`docs/adr/`](docs/adr/)

**Status:** slice 1 (the workspace) is built. The planner (slice 2) and problem generation (slice 3) are next.

## Run it

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) (pinned in `global.json`).

```sh
dotnet run --project src/LeetCoach.Web
```

Then open the URL it prints. Your data lives in `%LOCALAPPDATA%\LeetCoach\leetcoach.db`; set `ConnectionStrings__LeetCoach` to use another database.

> **Windows Smart App Control** blocks unsigned DLLs that a machine has just built, so with it on, the app and its tests won't start. Development needs it off (see [ADR 0007](docs/adr/0007-solutions-run-unoptimised-from-memory.md)).

## Test it

```sh
dotnet test
```

- `LeetCoach.Core.Tests`: the Attempt lifecycle, answer comparison, signatures and the workspace service.
- `LeetCoach.Infrastructure.Tests`: the real judge against solutions written to break it (infinite loops, stack overflows, memory bombs, forged output, process spawning, …), plus every Catalogue problem's Reference Solution against every Test Case.

## Layout

| Project | Role |
| --- | --- |
| `src/LeetCoach.Core` | Domain model and rules; no framework dependencies |
| `src/LeetCoach.Harness` | The judge's child process that runs a solution |
| `src/LeetCoach.Infrastructure` | SQLite (EF Core), the Roslyn compiler and the out-of-process runner, Catalogue import |
| `src/LeetCoach.Web` | Blazor Server UI (MudBlazor, Monaco) |
| `data/catalogue.json` | The seed Catalogue of Patterns and Problems |

The code runner is **not a security sandbox** ([ADR 0006](docs/adr/0006-local-code-runner-is-not-a-sandbox.md)): it's fine for running your own code locally, but must be replaced before LeetCoach is hosted for others.
