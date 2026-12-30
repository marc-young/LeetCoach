# LeetCoach

A coding-interview practice planner with a built-in workspace. It schedules practice by **Pattern** (sliding window, a left join, top-N per group, …) with a spaced-repetition algorithm, serves **original** Problems to solve in a LeetCode-style editor, judges them on the spot, and feeds each Attempt's Outcome back into the schedule.

It covers three kinds of interview knowledge, each a **Problem Set** with its own section of the daily plan:

| Problem Set | Language | Patterns | Problems in the Catalogue |
| --- | --- | --- | --- |
| Algorithms | C# | 17 (two pointers … 2-D dynamic programming) | 220 |
| LINQ | C# | 10 (filtering … deferred execution) | 300 |
| SQL | T-SQL | 12 (NULL logic … gaps and islands, pivoting) | 24 |

It is a single-user app that runs on `localhost`.

![The Today page: due Reviews and new Patterns in one section per Problem Set, with Weak Patterns and upcoming Reviews alongside](docs/images/today.png)

![The SQL workspace after a wrong Submit: the schema and statement on the left, the query on the right, and below it the failing case's input tables, the result the query returned and the expected result with the missing row highlighted](docs/images/sql-wrong-answer.png)

## What's interesting in it

- **FSRS-6 scheduling by Pattern, not by Problem** ([ADR 0003](docs/adr/0003-schedule-patterns-not-problems.md)). Interviews test recognising a technique in a Problem you haven't seen, so a due Review is satisfied by a fresh Problem. The scheduler is a pure function, checked against reference vectors from py-fsrs. Attempts are the only stored truth: every schedule is derived by replaying them, so merging two Patterns or fixing the scheduler is just a replay ([ADR 0004](docs/adr/0004-attempts-are-the-source-of-truth.md)).
- **An out-of-process C# judge.** Roslyn compiles the solution, and a child process runs it inside a Windows Job Object, with a time limit, a memory cap and no child processes. The solution is loaded from memory, never from a DLL on disk ([ADR 0007](docs/adr/0007-solutions-run-unoptimised-from-memory.md)). Results are tagged with a nonce, so a solution can't forge its own verdict by printing one. Every solution runs under the Turkish culture, so culture bugs (`"i".ToUpper()`, default string sorting) fail instead of passing by luck ([ADR 0009](docs/adr/0009-solutions-run-under-a-fixed-non-english-culture.md)). The tests attack it with infinite loops, stack overflows, memory bombs, forged output and process spawning.
- **LINQ checks behaviour as well as answers.** Answer Rules (no loops, a single expression, query syntax) are Roslyn syntax checks reported as compile errors. An `IEnumerable<T>` input can be an instrumented sequence that fails a solution which enumerates it twice, reads too far or isn't deferred.
- **A SQL judge on SQL Server LocalDB.** The answer is parsed with ScriptDom and must be a single query. Each Run gets a scratch database, each Test Case runs in a rolled-back transaction, and results are compared as multisets of rows, with a diff of missing and unexpected rows.
- **LLM-generated Problems that a machine verifies before a person reviews them** ([ADR 0005](docs/adr/0005-original-problem-content.md)). Claude drafts a Problem as structured JSON. LeetCoach compiles and runs it, and sends any failure back to Claude to repair (twice at most). What "verified" means depends on the Problem Set ([ADR 0008](docs/adr/0008-verification-depends-on-the-problem-set.md), [ADR 0010](docs/adr/0010-sql-has-its-own-verification-profile.md)):
  - **Algorithms**: a deliberately slow Brute Force must agree on every small Test Case and exceed the Time Limit on a large one, which proves the large cases need the intended technique.
  - **LINQ**: a Plain Solution written with loops must pass every Test Case and break an Answer Rule.
  - **SQL**: an Alternative Solution must agree, and each Plausible Mistake (an inner join where an outer one is needed, `RANK` for `DENSE_RANK`, `NOT IN` against a NULL) must fail a hidden Test Case.
- **Tested end to end**: 438 xUnit tests. Every Problem in the Catalogue runs through the real judge and its Problem Set's verification.

## How it was built

LeetCoach was designed spec-first: [`docs/spec.md`](docs/spec.md) was written before each slice, the decisions made while building were recorded back into it, and decisions that look like mistakes but aren't are ADRs. The code was written with [Claude Code](https://claude.com/claude-code). Two tools shaped how:

- **A software factory.** Once the main slices were built, later features, fixes and refactorings were filed as GitHub issues labelled `factory`. `/factory run` takes each one through intake → spec → build → gate → review → approve with a team of Claude Code agents, each working in its own git worktree and opening its own pull request. Reviewers check code, security, UI and UX, and an approver decides whether the PR merges or goes to a person. The factory lives in [`factory/`](factory/) and [`.claude/agents/`](.claude/agents/), with LeetCoach's own tailoring in `factory/local/` and `factory/checks.sh`. It comes from [marc-young/software-factory-v2](https://github.com/marc-young/software-factory-v2), a rebuild of [marc-young/software-factory](https://github.com/marc-young/software-factory), which is built on the **software factory v2 by [ZazenCodes](https://github.com/zazencodes) (Alexander Galea)**, from [zazencodes-season-3](https://github.com/zazencodes/zazencodes-season-3/tree/main/src/software-factory-claude-code-v2). The pipeline's design is theirs.
- **Habit Hooks.** [Habit Hooks](https://github.com/habit-hooks/habit-hooks), created by **[Ivett Ördög](https://github.com/devill)**, turns best-practice coding advice into habits for AI agents: it reports structural code smells to the coding agent with a coaching guide for each, and the agent fixes them as the guide says. LeetCoach runs it on every factory branch, after the build. It adds a C# sensor of its own ([`.habit-hooks/csharp/`](.habit-hooks/csharp/)) that reads Sonar's and the .NET analyzers' findings from SARIF logs.

## Run it

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) (pinned in `global.json`). LeetCoach is developed and tested on Windows: the judge's Job Object and LocalDB are Windows-only.

```sh
dotnet run --project src/LeetCoach.Web
```

Then open the URL it prints. Your data lives in `%LOCALAPPDATA%\LeetCoach\leetcoach.db`. Set `ConnectionStrings__LeetCoach` to use another database. The Catalogue in [`data/catalogue.json`](data/catalogue.json) is imported at startup. Only Algorithms is on at first: turn LINQ and SQL on in **Settings**.

- **SQL** needs [SQL Server Express LocalDB](https://learn.microsoft.com/en-us/sql/database-engine/configure-windows/sql-server-express-localdb). LeetCoach creates its own LocalDB instance, `LeetCoach`, and never touches `MSSQLLocalDB`. Without LocalDB, SQL can't be turned on, its tests are skipped, and everything else works.
- **Windows Smart App Control** blocks unsigned DLLs that a machine has just built, so with it on, the app and its tests won't start. Development needs it off (see [ADR 0007](docs/adr/0007-solutions-run-unoptimised-from-memory.md)).

### Generating Problems

Generation calls Claude, so it needs an [Anthropic API key](https://console.anthropic.com/). Without one, generation is switched off and everything else works.

```sh
cd src/LeetCoach.Web
dotnet user-secrets set Anthropic:ApiKey <your key>
```

A published build reads `ANTHROPIC_API_KEY` instead. The model is chosen in Settings (default `claude-sonnet-5-5`).

Start a generation from **Drafts**, from a Pattern's page, or from a Daily Plan item that has run out of unseen Problems. Generations run in the background. A verified draft waits in Drafts until you accept, edit or reject it. **Export Catalogue** writes every accepted Problem back to `data/catalogue.json`.

## Test it

```sh
dotnet test
```

- `LeetCoach.Core.Tests` (pure, with in-memory test doubles): FSRS-6 against py-fsrs reference vectors; scheduling and the Daily Plan over simulated days with a faked clock; Pattern editing and merging; the Attempt lifecycle; answer comparison; the validators for each kind of draft; the parsers for Provided Types, sequence inputs and SQL schemas.
- `LeetCoach.Infrastructure.Tests` (the real judge and migrated SQLite): the C# judge against hostile solutions, culture bugs, Answer Rules and sequence checks; the SQL judge; every Catalogue Problem through its Problem Set's verification; the generation pipeline with fixed drafts in place of Claude, and the Claude client against a fake HTTP endpoint. The real API is never called.

The full suite takes about 25 minutes, mostly in the Catalogue-wide tests. To run one project or class:

```sh
dotnet test --project tests/LeetCoach.Core.Tests
dotnet test --project tests/LeetCoach.Infrastructure.Tests --filter-class "*SqlJudgeTests"
```

## Layout

| Project | Role |
| --- | --- |
| `src/LeetCoach.Core` | Domain model, rules and services: FSRS, the Daily Plan, the Problem Sets, the generation pipeline. No framework dependencies. |
| `src/LeetCoach.Harness` | The executable the C# judge spawns to run a solution. |
| `src/LeetCoach.Infrastructure` | EF Core and SQLite, the Roslyn compiler and out-of-process runner, the SQL judge, the Claude generator, Catalogue import and export. |
| `src/LeetCoach.Web` | Blazor Interactive Server UI (MudBlazor, Monaco). No HTTP API ([ADR 0002](docs/adr/0002-blazor-server-without-http-api.md)). |
| `data/catalogue.json` | The Catalogue of Problem Sets, Patterns and Problems. |

More:

- What it is and why, and every decision made while building it: [`docs/spec.md`](docs/spec.md)
- The domain's vocabulary: [`CONTEXT.md`](CONTEXT.md)
- Decisions and their reasons: [`docs/adr/`](docs/adr/)
- Ideas not yet scheduled: [`docs/future-features.md`](docs/future-features.md)
- Guidance for coding agents: [`CLAUDE.md`](CLAUDE.md)

The judges are **not a security sandbox** ([ADR 0006](docs/adr/0006-local-code-runner-is-not-a-sandbox.md)). They are fine for running your own code locally, but must be replaced before LeetCoach is hosted for others.

Problem content is original. A Problem may link a similar LeetCode problem, but never copies its text.

## License

Copyright (C) 2026 Marc Young

This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version.

This program is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public License for more details.

You should have received a copy of the GNU General Public License along with this program. If not, see <https://www.gnu.org/licenses/>. The full text is in [`LICENSE`](LICENSE).

The factory's shipped files come from software-factory-v2, which is also GPLv3. Habit Hooks is installed separately and is MIT-licensed.
