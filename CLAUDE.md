# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

LeetCoach is a single-user, localhost coding-interview planner and C# and T-SQL workspace. Read these before changing behaviour:

- `docs/spec.md`: the spec: v1 in §1–11, Problem Sets and LINQ in §12, SQL in §13, all built. Code comments cite it by section (e.g. "spec §8.2"). §11, §12.13–12.16 and §13.13–13.15 record decisions made while building each slice.
- `CONTEXT.md`: the domain vocabulary. Use its terms (Pattern, Problem, Attempt, Outcome, Review, Draft Problem, Catalogue, …) and avoid the listed synonyms in code, UI text and docs.
- `docs/adr/`: decisions that look like mistakes but are deliberate. Don't undo them without a new ADR.

## Commands

.NET 10 SDK (pinned in `global.json`). Tests use xUnit v3 on Microsoft.Testing.Platform.

```sh
dotnet build                                   # warnings are errors (Directory.Build.props)
dotnet run --project src/LeetCoach.Web         # the app; data in %LOCALAPPDATA%\LeetCoach\leetcoach.db
dotnet test                                    # all tests
dotnet test --project tests/LeetCoach.Core.Tests
dotnet test --project tests/LeetCoach.Infrastructure.Tests --filter-class "*CatalogueTests"
dotnet test --project tests/LeetCoach.Core.Tests --filter-method "*SomeTestName*"

dotnet tool restore                            # dotnet-ef, pinned in dotnet-tools.json
dotnet ef migrations add <Name> --project src/LeetCoach.Infrastructure
```

- A fresh checkout (or worktree) needs no setup beyond the SDK: `dotnet build` restores packages. No env files.
- To run the app on a given port with its own database, never the user's real one in `%LOCALAPPDATA%` (startup applies the branch's migrations to whatever database it opens):
  ```sh
  ConnectionStrings__LeetCoach="Data Source=$PWD/dev.db" dotnet run --project src/LeetCoach.Web --launch-profile http --urls http://localhost:<port>
  ```
  `*.db` is gitignored. A run started from a worktree still reads the user's secrets, so don't trigger generation: it calls the real Claude API.
- Validation is `dotnet build` then `dotnet test --no-build`. `factory/checks.sh` runs those and Habit Hooks (below). It runs every test when a branch touches anything the Catalogue-wide tests depend on (the Catalogue, the judge, the harness, the verifier, persistence, build settings); otherwise it skips those six tests and finishes in about 3 minutes instead of about 25. `FACTORY_CHECKS=full` forces the full suite. On an up-to-date main the script sees no branch changes and always skips those six tests, so after merging a PR whose conflicts were resolved by hand, run it on main with `FACTORY_CHECKS=full` if the PR's own run chose the full suite.
- Migrations live in `src/LeetCoach.Infrastructure/Persistence/Migrations` and are applied automatically at startup (`LeetCoachStartup.InitializeAsync`). `DesignTimeDbContextFactory` lets `dotnet ef` build the model without the web app. `MigrationTests` guards that the model and migrations agree.
- Windows Smart App Control blocks freshly built unsigned DLLs, so the app and tests fail to start with it on (ADR 0007).
- Generation needs `Anthropic:ApiKey` in user secrets for `src/LeetCoach.Web` (or `ANTHROPIC_API_KEY`). Without it, generation is switched off and everything else works. Tests never call the real API.
- Package versions are managed centrally in `Directory.Packages.props`; `PackageReference`s carry no version.

## Architecture

| Project | Role |
| --- | --- |
| `LeetCoach.Core` | Domain model, rules and services. No framework dependencies; defines the store interfaces (`*/Stores.cs`), `ICodeRunner`, `IProblemGenerator` and `IClock`. |
| `LeetCoach.Infrastructure` | EF Core/SQLite stores, the Roslyn compiler and out-of-process runner, the Claude generator, Catalogue import/export, DI wiring (`LeetCoachStartup.AddLeetCoach`). |
| `LeetCoach.Harness` | The executable the runner spawns to execute a solution. |
| `LeetCoach.Web` | Blazor Interactive Server UI (MudBlazor, Monaco). |

Cross-cutting ideas that need several files to see:

- **No HTTP API** (ADR 0002). Razor components call Core services (`WorkspaceService`, `PlannerService`, `GenerationService`, `DraftReviewService`) directly. User-triggered operations return `OperationResult<T>` instead of throwing.
- **Patterns are scheduled, not Problems** (ADR 0003). A due Review is satisfied by an Attempt at any Problem linked to the Pattern. Only the Target Pattern gets full credit.
- **Attempts are the only source of truth** (ADR 0004). FSRS-6 state (`Scheduling/Fsrs.cs`, `PatternSchedule`) is derived by replaying Attempts through a pure scheduler. Never store or edit scheduling state directly. Merging Patterns re-points Attempts and schedules follow by replay.
- **Time** goes through `IClock` (`Today()` uses the user's time zone). Planner tests simulate days with a faked clock (`PlannerScenario`, `TestDoubles`).
- **Judge pipeline**: `SolutionCompiler` (Roslyn, deliberately `OptimizationLevel.Debug` for exact error lines, ADR 0007) → `ChildProcessCodeRunner` spawns `dotnet exec LeetCoach.Harness.dll` inside a Windows Job Object. The harness loads the solution from memory with `Assembly.Load(bytes, pdb)`, never from a DLL on disk. It talks JSON over stdin/stdout (`Harness/Protocol.cs`), with every result line prefixed by a nonce so a solution's own output can't be mistaken for a result. Solutions run under the `tr-TR` culture so culture bugs fail instead of passing (ADR 0009). The harness's own value conversion must keep passing `CultureInfo.InvariantCulture`. Runs are serialised by a semaphore so timings stay meaningful. This is **not a security sandbox** (ADR 0006).
- **Generation pipeline** (`Core/Generation`, spec §8.2): `IProblemGenerator` (Claude in Infrastructure) drafts → `DraftValidator` → `ProblemVerifier` runs the Reference Solution on every Test Case, computes large-case outputs and the Time Limit, and checks the Brute Force fails only on a large case → failures go back to Claude for repair (at most twice) → stored as a Draft Problem until accepted in the Drafts UI. Background jobs run in `GenerationJobs`. The Pattern's Problem Set travels in `GenerationRequest`, and its Verification Profile picks the system prompt and draft schema (`GenerationPrompt`), the validator's requirements and the verifier's checks (spec §12.7). Editing a draft re-verifies by the same profile, found from its Patterns (`DraftReviewService.ProblemSetOfAsync`).
- **Problem Sets** (spec §12): Algorithms, LINQ and SQL (next bullet). Each Pattern belongs to one; each set has its own Daily Plan section, planning settings (`ProblemSet`, not `Settings`), teaching order and Verification Profile (ADR 0008). Algorithms is verified by Brute Force and large cases; LINQ (Fluency) by Answer Rules (Roslyn syntax checks in `AnswerRuleChecker`, reported as `LC01xx` compile errors) and a Plain Solution that must pass every case and break a rule. LINQ signatures can also use `decimal`, `Dictionary<K, V>`, `IEnumerable<T>` and **Provided Types** (spec §12.4): positional records a Problem declares, checked by Core's own parser (`ProvidedTypes`), compiled beside the user's code and converted to and from JSON objects by the harness (`ProvidedRecords`). Results that may be lazy are written on the solution's thread, under the Time Limit. An `IEnumerable<T>` parameter's Test Case value may be a **sequence object** (spec §12.5, `SequenceInputs` in Core): the harness passes a `TrackedSequence<T>` that counts passes and reads and knows when the method returned, and a broken limit is the Sequence Misuse verdict, which wins over whatever the misuse led to (an exception, a caught exception, a timeout).
- **SQL Problem Set** (spec §13, ADR 0010; all three slices built: twelve Patterns, 24 seed Problems, generation): interview queries in T-SQL, judged in the app's process on a dedicated SQL Server LocalDB instance (`Judging/Sql`), not by the harness. `JudgeRouter` is the app's `ICodeRunner` and sends a request with a `Schema` there; both judges share one `JudgeGate`. A Problem's schema is parsed by Core's own strict parser (`SqlSchema`) and run as rebuilt DDL; Test Case input is one array of row objects per table (`SqlTestData`); answers are checked by ScriptDom before they run (`SqlQueryChecker`, `LC0201`); results compare as result sets (`ResultSetComparer`). Each Run gets a scratch database, each case runs in a rolled-back transaction. Verified by the third profile, Relational: an Alternative Solution must agree and each Plausible Mistake must fail a hidden case. Without LocalDB, SQL can't be turned on and SQL tests are skipped (`SqlJudge.SkipUnlessAvailable`); tests use the `LeetCoachTests` instance, and the server-restart test uses its own, `LeetCoachTestsRestart`, under a cross-process lock, so overlapping test runs don't stop each other's server.
- **Catalogue** (`data/catalogue.json`, copied to the build output): imported at startup idempotently. It inserts missing slugs and never touches existing rows, so the user's edits survive. Editing an existing entry in the JSON won't update an existing database. Export writes back to the repo's `data/catalogue.json`. `CatalogueTests` runs every Catalogue Problem through the real judge by its profile (the Reference Solution for every Problem; `ProblemVerifier`'s Fluency checks for LINQ), and `ProblemVerifierTests.Every_catalogue_problem_verifies_and_reproduces_its_stored_large_case_outputs` fully verifies each Algorithms Problem, its Brute Force included, so a new or edited Problem must pass verification. `CatalogueCultureTests` also requires each LINQ Problem's solutions to be culture-safe and its Test Cases to fail every culture-naive variant of the Reference Solution (ADR 0009).
- Problem content is original. A Problem may link a similar LeetCode problem but never copies its text (ADR 0005).

## Tests

- `LeetCoach.Core.Tests`: pure domain tests with in-memory test doubles. FSRS is checked against py-fsrs reference vectors.
- `LeetCoach.Infrastructure.Tests`: use the real judge and migrated in-memory SQLite (`Support.cs`: `TestDatabase`, `Repo.Root`). Parallelisation is off for the assembly because runs are timed. Generation tests substitute fixed drafts for Claude, and the Claude client is tested against a fake HTTP endpoint. It also references `LeetCoach.Web`, for the workspace's save logic (`CodeAutosave`).

## Conventions

- Analyzers at `latest-recommended` with warnings as errors. CA1515 and CA1707 are suppressed. Use `[LoggerMessage]` source-generated logging, as elsewhere.
- Code comments explain *why* and cite spec sections or ADRs. Match that style.
- `docs/future-features.md` holds unscheduled ideas. A feature moves into `spec.md` once it is designed.
- A job that changes behaviour that `docs/spec.md` describes updates it in the same PR. Keep its section numbers, because code comments cite them.

## Habit Hooks

[habit-hooks](https://github.com/habit-hooks/habit-hooks) reports code smells with a coaching guide for each. Run `bash .habit-hooks/check.sh` before declaring work done; it checks what the branch changed since it left `origin/main` (pass `--all` for everything) and exits 0 clean, 1 for an enforced smell, 2 when it couldn't run. Fix each smell as its guide says, never by gaming the measure. `factory/checks.sh` runs it too, after the build.

- **Install** (once per machine): habit-hooks from upstream main, because 1.5.0 on PyPI reports clean on Windows after its jscpd scan found nothing: `pip install --user "habit-hooks @ git+https://github.com/habit-hooks/habit-hooks@main" "habit-hooks-generic @ git+https://github.com/habit-hooks/habit-hooks@main#subdirectory=plugins/generic"` (both in one command, or pip takes the generic plugin from PyPI). Also `npm i -g jscpd@4` (jscpd 5 reports paths habit-hooks can't key). `check.sh` finds pip's user scripts directory itself.
- **C# rules**: Sonar's S138, S107, S3776, S134 and a few others, plus CA1502, IDE0005 and IDE0051/52, run at `suggestion` severity from `.habit-hooks/csharp/habit.globalconfig` (loaded by `Directory.Build.props`), so they never fail the build. Each compile logs them to its project's `obj/habit-hooks.sarif`, which the sensor (`.habit-hooks/csharp/sarif_sensor.py`) reads. It refuses to answer when a log is missing, stale or shows a coached rule switched off, and in-source suppressions don't hide a coached rule. Every other rule Sonar turns on by default is turned off by ID; after upgrading `SonarAnalyzer.CSharp`, regenerate that list with `python .habit-hooks/csharp/sonar_defaults.py src/LeetCoach.Core/obj/habit-hooks.sarif`. Sensor tests: `python -m unittest discover -s .habit-hooks/csharp -p "test_*.py"`.
- **Snoozes**: `.habit-hooks/snooze.json` holds the findings the user accepted. Editing a file brings its findings back. Only the user snoozes: `habit-sensors --all | habit-snooze --snooze`, and now and then `habit-sensors --all --no-snooze | habit-snooze --prune`.
- **The user's configuration**: `.habit-hooks/`, `.jscpd.json`, any `.editorconfig` and `*.globalconfig`. `factory/checks.sh` fails a branch that changes any of them; set `HABIT_HOOKS_CONFIG_CHANGE=approved` for a run of your own that does so on purpose.
- Build a checkout from one spelling of its path: building from a different letter case than its earlier builds (`LeetCoach` vs `leetcoach`) misses the migrations' `generated_code` section of `.editorconfig`, and CA1861 then fails on them.

## Software factory

`/factory run` builds every open GitHub issue labeled `factory` through
intake → spec → build → gate → review → approve, one PR per issue. State is in
`factory/jobs/` (gitignored); `factory/bin/factory_ledger.py` is its only writer. Checks:
`factory/checks.sh`. Dashboard: `cd factory && python3 -m http.server`, then
open http://localhost:8000/dashboard.html.

`factory/hosts/claude-code/limits_status.py` saves the 5-hour and weekly limit
usage to `factory/limits.json` for the dashboard and for
`factory/bin/factory_resume.py`, when it is set as Claude Code's status line
(`python -B <absolute path>/factory/hosts/claude-code/limits_status.py` with `"refreshInterval": 60`, in `.claude/settings.local.json` or
`~/.claude/settings.json`). While jobs are queued or running, the orchestrator
books one one-shot `/factory run` in its own session a few minutes after the
next limit reset (`factory_resume.py` says when). The booking lasts only while that
session is open. `factory/resume.off` turns it off. The allowlist in
`.claude/settings.json` keeps a resumed run from stalling on prompts, and it
applies to every session in this repo.

Each job works in its own git worktree, a full checkout of the repo at
`.worktrees/<job-id>` (gitignored). A tool run from the repo root that doesn't
read `.gitignore` sees those copies too; exclude `.worktrees/` in its config.

The gate lets `factory/checks.sh` choose between the full and the fast suite
(`"gate_checks_mode": "auto"` in `factory/config.local.json`), so the script's
`catalogue_inputs` list must cover every path that can change a Catalogue result.

The factory comes from https://github.com/marc-young/software-factory-v2. Its
shipped files (listed in `factory/manifest.txt`) are never edited here: LeetCoach's
tailoring lives in `factory/local/<agent>.md` and `factory/config.local.json`,
and `factory/checks.sh` and `factory/metrics.sh` are LeetCoach's own.
`factory/UPSTREAM` records the commit the shipped files came from. `/factory run`
starts with `python3 -B factory/bin/factory_update.py --check`, which files an
update issue when upstream is newer; `factory/update.off` turns that off.
`/factory update` files that issue if needed and builds it. Changes upstream makes
to `factory/config.json`, or to `.claude/settings.json` beyond new allowlist
entries, are applied by hand in a direct PR. Run the scripts from Git Bash.

Don't run `factory/bin/factory_render.py` to apply an update, even when a changelog
step says to: the rendered `.claude/` files ship ready-made. It also replaces
`.claude/settings.json` with the factory's copy and drops LeetCoach's own allowlist
entries (`dotnet`, habit-hooks, `grep`, `netstat`, `taskkill`). Only a change to
`models` in `factory/config.local.json` needs a render; restore
`.claude/settings.json` after it. `factory_render.py --check` always reports that
one file as out of date.
