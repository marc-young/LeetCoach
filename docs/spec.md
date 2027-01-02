# LeetCoach Specification

LeetCoach is a coding-interview practice planner with a built-in workspace. It schedules practice by **Pattern** using a spaced-repetition algorithm (FSRS), serves **original** Problems to solve in a LeetCode-style editor, and feeds each Attempt's Outcome back into the schedule.

Terms in this document are defined in [`CONTEXT.md`](../CONTEXT.md). Architectural decisions and their reasons are in [`docs/adr/`](adr/).

**How to read it.** The spec was written before each part was built, and grew as the app did. §1–11 are v1: the planner, the workspace, the C# judge and generation, all for data structures and algorithms. §12 adds Problem Sets and the LINQ Problem Set, and §13 the SQL Problem Set. All of it is built. Where a later section changes an earlier one, the earlier one says so, and each part ends with the decisions made while building it.

## 1. Goals

1. **A tool the author actually uses** for their own interview preparation.
2. **A portfolio piece** that shows off two things in particular:
   - a self-implemented FSRS scheduler adapted from memorising flashcards to recognising Patterns, with tests checked against the reference implementation;
   - LLM integration: generating original Problems that are verified by machine before a person reviews them.

The single user for v1 is the author. Design for multiple users later, but build for one.

## 2. Scope

### In v1

- Planner: Patterns, FSRS scheduling, the Daily Plan, Weak Pattern detection, Pattern editing and merging.
- Workspace: a Monaco editor for C#, Run and Submit, detailed test feedback, pre-written Hints, the Attempt lifecycle.
- Code execution: Roslyn compilation and an out-of-process runner with time and memory limits.
- Content: an LLM generation pipeline with automatic verification, a Drafts review view, and a seeded Catalogue.

### Not in v1

Accounts and authentication, hosting and deployment, a container sandbox, languages other than C#, IntelliSense, live LLM hints, a weekly coaching summary, fitting FSRS parameters, LeetCode sync, reminders and notifications, and Problem Sets other than data structures and algorithms (since added: LINQ in §12, SQL in §13).

## 3. Architecture

| Concern | Choice | ADR |
| --- | --- | --- |
| Platform | ASP.NET Core Blazor Web App, .NET 10 (LTS), run on `localhost` | [0001](adr/0001-local-web-app-instead-of-desktop.md) |
| Render mode | Interactive Server; components call Core services directly; no HTTP API | [0002](adr/0002-blazor-server-without-http-api.md) |
| UI components | MudBlazor | — |
| Editor | Monaco via BlazorMonaco | — |
| Storage | SQLite with EF Core (migrations carry over to a server database later) | — |
| Scheduling unit | Pattern, not Problem | [0003](adr/0003-schedule-patterns-not-problems.md) |
| Source of truth | Attempts; schedules are derived by replaying them | [0004](adr/0004-attempts-are-the-source-of-truth.md) |
| Problem content | Original, LLM-drafted, verified by machine, reviewed by hand | [0005](adr/0005-original-problem-content.md) |
| Code execution | Roslyn compile plus a child process with limits, under a fixed `tr-TR` culture; **not a sandbox** | [0006](adr/0006-local-code-runner-is-not-a-sandbox.md), [0007](adr/0007-solutions-run-unoptimised-from-memory.md), [0009](adr/0009-solutions-run-under-a-fixed-non-english-culture.md) |
| SQL execution | SQL Server LocalDB through `Microsoft.Data.SqlClient`, answers checked with ScriptDom (§13.3) | [0010](adr/0010-sql-has-its-own-verification-profile.md) |
| Verification | One Verification Profile per Problem Set: Algorithmic, Fluency or Relational (§12.3, §13.2) | [0008](adr/0008-verification-depends-on-the-problem-set.md), [0010](adr/0010-sql-has-its-own-verification-profile.md) |
| LLM | Claude via the official Anthropic C# SDK, behind `IProblemGenerator` | — |

### Solution layout

```
LeetCoach.slnx
src/
  LeetCoach.Core/              domain model, FSRS scheduler, Daily Plan, Outcome rules, Problem Sets,
                               the generation pipeline (validator, verifier), its own parsers for
                               Provided Types and SQL schemas
                               no references to EF Core, ASP.NET, Roslyn, SQL Server or the LLM
  LeetCoach.Harness/           the C# judge's child process: loads a compiled solution from bytes, runs cases,
                               provides ListNode/TreeNode, builds Provided Types and instrumented sequences;
                               framework assemblies only
  LeetCoach.Infrastructure/    EF Core + SQLite, ICodeRunner (JudgeRouter: Roslyn + child process for C#,
                               LocalDB for SQL), Answer Rules, IProblemGenerator (Claude), background
                               generation jobs, Catalogue import/export
  LeetCoach.Web/               Blazor Web App (Interactive Server), MudBlazor, BlazorMonaco
tests/
  LeetCoach.Core.Tests/        xUnit v3: FSRS reference vectors, scheduling scenarios, Daily Plan, validators
  LeetCoach.Infrastructure.Tests/  xUnit v3: both judges, persistence, the Catalogue, generation
data/
  catalogue.json               the Catalogue (version-controlled)
```

`Core` defines the interfaces it needs (the stores such as `IAttemptStore` and `IProblemStore`, `ICodeRunner`, `IProblemGenerator`, `IClock`), and `Infrastructure` implements them.

## 4. Domain model

Persisted entities. Scheduling state is **not** among them (see §5.5). §12.1 and §13.1 later add the **ProblemSet** entity, the Pattern's `ProblemSetId`, and the Problem fields the LINQ and SQL Problem Sets need, and move the planning settings from Settings to each Problem Set.

**Pattern**: `Id`, `Name`, `Description`, `TeachingOrder`, `MergedIntoId?`.

**Problem**:
- Identity and display: `Id`, `Slug` (stable, unique), `Title`, `Difficulty` (Easy/Medium/Hard), `ExpectedMinutes` (§6.1), `StatementMarkdown`.
- Solving: `Signature` (§6.1), `Comparison` (§6.3), `CheckerCode?`, `ReferenceSolution`, `BruteForceSolution?` (§8.2), `TimeLimitMs`.
- Provenance and review: `SimilarLeetCodeUrl?`, `Status` (Draft / Accepted / Rejected), `RejectionReason?`, `Source` (Seed / Generated), `CreatedAt`, `ReviewedAt?`.

**ProblemPattern**: `ProblemId`, `PatternId`. A Problem has one or more of these.

**TestCase**: `Id`, `ProblemId`, `Order`, `InputJson`, `ExpectedJson`, `IsHidden`, `IsLarge`, `GeneratorCode?` (§7.3).

**Hint**: `ProblemId`, `Order` (1–3), `Text`.

**Attempt**:
- What was attempted: `Id`, `ProblemId`, `TargetPatternId`.
- Timing: `StartedAt`, `LastActivityAt`, `EndedAt?`, `Pauses` (each a `StartedAt` and an `EndedAt?`, §6.7).
- How it ended: `EndReason?` (Passed / GaveUp / RevealedSolution / Abandoned), `Outcome?`.
- Activity: `HintsRevealed` (0–3), `RunCount`, `SubmitCount`.
- Code: `CurrentCode` (auto-saved), `LastSubmittedCode?`, `FinalCode?`.
- `Notes?`

**Settings**: `ProblemsPerDay` (default 3), `NewPatternsPerDay` (default 1), `DesiredRetention` (default 0.9), `PracticeDifficulties` (one or more of Easy/Medium/Hard, default all three; §5.6), `AnthropicModel`.

## 5. Planner

### 5.1 Patterns

- The app ships with about 15–20 Patterns in teaching order, e.g. two pointers, sliding window, hash map counting, binary search, stack / monotonic stack, linked list, trees (DFS/BFS), heap / top-K, intervals, graphs (BFS/DFS), topological sort, union-find, backtracking, trie, 1-D DP, 2-D DP, greedy.
- The user can rename a Pattern, edit its description, reorder Patterns, add new ones and merge two together.
- **Merging A into B** re-points A's Attempts and ProblemPatterns to B and sets `A.MergedIntoId = B`. B's schedule is then recomputed by replay. The merge is not undoable in v1.

### 5.2 Outcome to FSRS grade

| Outcome | How it is determined | FSRS grade |
| --- | --- | --- |
| Failed | Gave up, revealed the Reference Solution, or the Attempt was abandoned | Again (1) |
| Hinted | Passing Submit after at least one Hint was revealed (set automatically); or chosen by the user | Hard (2) |
| Struggled | Passing Submit with no Hints revealed; chosen by the user | Good (3) |
| Clean | Passing Submit with no Hints revealed; chosen by the user | Easy (4) |

The mapping lives only in `Core`. The UI never shows FSRS grade names.

### 5.3 FSRS

- Implement the current FSRS version (FSRS-6) in `LeetCoach.Core` as a pure function of a Pattern's ordered Attempt history, the parameters and desired retention. It returns stability, difficulty, retrievability now, and the next due date.
- v1 uses the published default parameters. Elapsed time is measured in whole **local calendar days** between Attempts' `EndedAt`, so the day changes at the user's midnight. Two Attempts on the same day use FSRS's same-day (short-term) update.
- Scheduling matches the reference implementation (py-fsrs 6) run without learning steps and without fuzzing, so replays are deterministic, with one addition: a **Failed** review is followed by a one-day relearning step. The Pattern is due the next day however stable it was, and FSRS's post-lapse stability drives every interval after that.
- Practising early is allowed and needs no special handling: FSRS accounts for the actual time elapsed (§5.4).
- The first Attempt for a Pattern initialises its state. Before that, the Pattern is Unstarted.

### 5.4 Which Attempts update which Patterns

- Every ended Attempt is replayed into its **Target Pattern** as a full review, whether or not a Review was due.
- For the Problem's **other** Patterns the evidence counts for less (see §11, item 1).

### 5.5 Derived state

Pattern scheduling state is computed by replaying Attempts (ADR 0004). It may be cached in memory or in a table, but the cache must be rebuildable from Attempts and is never edited directly. Rebuild the cache after any change to Attempts, after a Pattern merge, and after a parameter change.

### 5.6 Daily Plan

The Daily Plan is computed on demand for the current local date and never stored. It is rebuilt every day, and unfinished items don't carry over: overdue Reviews come back on their own.

The plan is decided from the schedules as they stood at the start of the day, so practising never reshuffles it.

1. **Due Reviews**: started Patterns whose due date is today or earlier, sorted by lowest current retrievability first. Take at most `ProblemsPerDay`.
2. **New Patterns**: if slots remain, add Unstarted Patterns in `TeachingOrder`, up to `NewPatternsPerDay`. A Pattern with no Accepted Problem at one of the **Practice Difficulties** can't be introduced, so it is skipped (and the plan says how many were, and whether they have no Problems at all or only ones at other difficulties).
3. Any slots still free stay empty. The plan shows "done for today", and the user can still practise anything they choose.
4. **Choosing a Problem for each item**: pick an Accepted Problem at one of the Practice Difficulties, linked to the item's Pattern, that the user has **never attempted**.
   - Prefer Easy for a new Pattern and Medium for a Review, then fall back to the other Practice Difficulties (Easy before Hard).
   - If the Pattern has no unseen Problems at the Practice Difficulties, suggest the one attempted longest ago **and** offer "Generate a new Problem for this Pattern" (§7), at the difficulty the plan would prefer.
   - One Problem is never offered for two items on the same day, and a Problem with an open Attempt for another Pattern isn't offered. If that leaves an item with nothing because an earlier item took the only Problem it could use, the earlier item takes another one instead.

**Practice Difficulties** only decide which Problems the plan offers. They never change a schedule, so a due Review stays in the plan even if its Pattern has nothing to offer at them. Problems at other difficulties can still be opened from anywhere in the app.
5. Items already completed today stay in the plan, marked as done with their Outcome. An item counts as done when an Attempt **targeting** its Pattern ended today; an open one shows the item as in progress.

### 5.7 Weak Patterns

- **Ranking**: started Patterns ordered by stability, lowest first.
- **Flag**: a Pattern whose most recent Attempt was Failed or Hinted.
- Unstarted Patterns never appear as weak.

## 6. Workspace

### 6.1 Problem format

**Expected Time**: each Problem stores `ExpectedMinutes`, roughly how long it should take to solve, about what an interview would allow. When a Catalogue entry leaves it out, it defaults from Difficulty: Easy 15, Medium 25, Hard 40. The problem list and the workspace show it ("~25 min"). It is a guide only: it does not affect the Outcome or the schedule.

A Problem asks the user to implement one public method on `public class Solution`. `Signature` holds:
- the method name;
- the return type;
- the ordered parameters, each a name and a type.

**Supported types**:
- `int`, `long`, `double`, `bool`, `char`, `string`;
- arrays and nested arrays of these (`int[]`, `int[][]`, `string[]`, `char[][]`);
- `IList<T>` and `IList<IList<T>>`;
- `ListNode` and `TreeNode`, supplied by the harness.

**Test Case encoding**:
- `InputJson` is a JSON array with one element per parameter. `ExpectedJson` is a JSON value.
- `ListNode` is encoded as an array of values.
- `TreeNode` is encoded as a LeetCode-style level-order array, with `null` for missing children.

The editor starts with a stub: the class, the method signature and a `// your code here` body.

### 6.2 Editor

- Monaco in C# mode with syntax highlighting. No IntelliSense.
- The code is auto-saved to `Attempt.CurrentCode`, debounced to about 2 seconds, and each save updates `LastActivityAt`. An edit whose save failed stays unsaved, and is saved by the next autosave or on leaving the page.
- Compile errors appear as inline Monaco markers after a Run or Submit, and also as a list.
- On wide screens, dividers resize the statement | code split and the editor | results split, by dragging or with the arrow keys. Double-clicking a divider resets its split. The sizes are remembered in the browser and apply to every Problem. Narrow screens stay stacked.

### 6.3 Comparing answers

Each Problem chooses one comparison mode:
- `Exact`: structural JSON equality.
- `Unordered`: a top-level list in any order.
- `UnorderedDeep`: inner lists sorted and the outer list in any order, e.g. for combination sums.
- `Tolerance`: `double` values within 1e-5.
- `Checker`: for Problems where several answers are valid. The Problem supplies `CheckerCode`, a static `bool Check(input…, expected, actual)`.

### 6.4 Run and Submit

Both save the code they judge to `Attempt.CurrentCode` before judging it, so leaving the page meanwhile keeps it. Neither replaces newer code saved while judging ran. Once judged, that code counts as saved, so the page doesn't write it again unless it's edited.

**Run**:
- Executes the visible Test Cases plus any custom inputs the user adds. A custom input has no expected value, so it shows the actual output only.
- Increments `RunCount`. Does not end the Attempt.

**Submit**:
- Executes all Test Cases in order and stops at the first failure.
- Increments `SubmitCount` and stores `LastSubmittedCode`.
- When every case passes, the Attempt ends with `EndReason = Passed`, and the user picks the Outcome (§6.6).

### 6.5 Test feedback

| Result | Shown |
| --- | --- |
| Run, per case | pass/fail, input, expected, actual, captured `Console` output, run time |
| Submit, success | "M / M passed" and total run time |
| Submit, failure | "N / M passed" and the first failing case in full (input, expected, actual, output) even if it is hidden |
| Compile error | Inline markers and a list of diagnostics; no cases run |
| Runtime error | Exception type, message, and the line in the user's code; the case counts as failed |
| Time Limit Exceeded | Which case went over and the limit that applied; the case counts as failed |
| Memory exceeded | Reported like a runtime error |

### 6.6 Attempt lifecycle

- **Start**: the first action on a Problem (an edit, a Run, or a Hint), so browsing a Problem never creates an Attempt. The Problem may be opened from the Daily Plan (the Target Pattern is the plan item's Pattern) or from anywhere else in the app.
  - Outside the plan, the Target Pattern is the Problem's first linked Pattern, and the user can change it before the first Run.
- **Resume**: if an open Attempt already exists for the Problem, reopen it with `CurrentCode`.
- **Hints**: revealed one at a time, in order. `HintsRevealed` goes up by one each time.
- **The Attempt ends** in one of these ways:
  - A passing Submit. If `HintsRevealed > 0`, the Outcome is Hinted. Otherwise the user chooses Hinted, Struggled or Clean, and may add notes. The choice can be put off ("Decide later"); until then the Attempt is *awaiting its Outcome* and the workspace asks again.
  - **Give up**: Outcome Failed.
  - **Reveal Reference Solution**: the app asks for confirmation, then ends the Attempt as Failed and shows the solution.
  - **Abandoned**: no activity for 24 hours. The Attempt is closed as Failed, either lazily the next time the app loads or on a background check.
- `FinalCode` stores the code as it was when the Attempt ended.
- **Time spent** is the time from start to end, less any pauses (§6.7).
- Ending an Attempt triggers a rebuild of the affected Patterns' schedules (§5.5).

### 6.7 Pausing an Attempt

An interruption shouldn't count as time spent solving, so an open Attempt can be **paused** from the workspace toolbar:

- The Attempt's clock stops. Paused time doesn't count towards its time spent.
- The Problem is hidden. The whole app is covered by a lock screen in every tab, so the statement, code, Test Cases and results can't be read while the clock is stopped. The lock holds through a page reload and a restart of the app.
- The only action is **Resume**, which lifts the lock, shows the Problem again and restarts the clock. The lock screen shows the time spent so far and how long the pause has lasted.
- Pausing and resuming count as activity, but a pause doesn't stop the 24-hour abandonment clock (§6.6). A pause that reaches 24 hours ends the Attempt as Failed, at the moment the pause began.
- Pauses don't change the Outcome. The Outcome dialog shows the time spent against the Expected Time and how many times the user paused.

## 7. Code execution

### 7.1 `ICodeRunner`

```csharp
Task<RunResult> RunAsync(RunRequest request, CancellationToken ct);
```

A `RunRequest` carries what the judge needs from the Problem (signature, comparison mode, `CheckerCode`, Time Limit, and since v2 its Answer Rules, Provided Types and SQL schema), the user's code, the cases and the `RunMode`: `Run` (keep going through every case) or `Submit` (stop at the first failure). It never throws for anything the solution does. The app's `ICodeRunner` is a router: a request with a schema goes to the SQL judge (§13.3), any other to the C# judge below.

### 7.2 Local implementation

1. **Compile** in-process with Roslyn: the user's code, the Problem's input generators and `CheckerCode` if there is one, into one library that references the harness (`ListNode`, `TreeNode`). It is compiled unoptimised so runtime errors report exact lines (ADR 0007). Diagnostics keep the user's own line numbers.
2. **Execute** it in a child process: `dotnet exec --runtimeconfig <run>.json LeetCoach.Harness.dll solution.bin solution.pdb`. The harness loads the solution from bytes, never from a `.dll` on disk (ADR 0007).
   - Pass Test Cases on stdin and read results from stdout as JSON lines.
   - Cap memory with the runtime config's `System.GC.HeapHardLimit` (default 256 MB). On Windows a job object also forbids starting other processes, caps the process at 1 GB and kills it with the job.
   - Enforce each case's `TimeLimitMs` inside the harness, and also apply a wall-clock limit to the whole process, then kill the process tree if it is exceeded.
   - Run every solution under the **Turkish (`tr-TR`) culture**, with cultural data on, whatever the machine's culture. Culture-sensitive casing, sorting and number formatting then fail visibly instead of passing by accident (ADR 0009).
3. **Stack overflows** take down the child process. Report them as a runtime error on the case that was running.
4. Per ADR 0006, this is **not a security boundary**. Hosting needs a container-based `ICodeRunner` first.

### 7.3 Time Limits

- `TimeLimitMs` is 10× the Reference Solution's slowest case, with a minimum of 2000 ms. It is measured when a Problem is verified (§8.2).
- Every Problem has at least one `IsLarge` Test Case. These are hidden and sized so that the intended complexity passes and brute force exceeds the limit.

## 8. Problem generation

### 8.1 Request

`IProblemGenerator.GenerateAsync(GenerationRequest request, IReadOnlyList<RepairRound> repairs, CancellationToken ct)`

The request carries the Pattern, the difficulty, an optional description, recent rejection reasons for the Pattern, the other Patterns the model may link, existing titles to avoid, and the Problem Set (§12.16 item 1). `repairs` holds the earlier replies of this generation and their errors (§8.2 step 4).

Ways to call it:
- **"Generate a Problem"** from the Drafts view, choosing a Pattern and difficulty, with an optional description.
- **"Generate a new Problem for this Pattern"** from the Daily Plan, when a Pattern has run out of unseen Problems.

### 8.2 Pipeline

1. **Draft**: Claude returns a structured draft (JSON matching a schema):
   - title, slug, statement in Markdown, Expected Time, signature, comparison mode and `CheckerCode` if any;
   - 2–3 visible and 6–12 hidden small Test Cases with expected outputs;
   - 1–2 large-case **generator snippets**, each a deterministic C# expression built from a seed;
   - 2–3 Hints, getting more specific;
   - a Reference Solution, a **Brute Force** (an obviously correct but asymptotically slower solution, written independently), an optional similar LeetCode URL, and the linked Patterns.
2. **Validate the schema**. The signature must use only the supported types (§6.1).
3. **Verify** with `ICodeRunner`:
   - The Reference Solution must compile.
   - It must pass every small Test Case.
   - The large-case generators must run. Their expected outputs are **computed** by the Reference Solution and stored, and its slowest time sets `TimeLimitMs`.
   - The finished Problem is then judged exactly as a Submit would judge it, with its final Time Limit.
   - The Brute Force must pass every small Test Case and exceed the Time Limit on at least one large one.
4. **Repair**: if step 2 or 3 fails, send the errors back to Claude for a corrected draft, at most 2 times. Then give up and show the error.
5. **Store** the result as a Draft Problem.

Small Test Cases are written independently by the model, so a Reference Solution that passes them is real cross-checking, and a Brute Force that agrees too is a third, independent check. Large cases test performance only, because their expected values come from the Reference Solution; the Brute Force timing out on one shows that they do.

### 8.3 Drafts view

The view lists Draft Problems and shows the full statement, Test Cases, Hints and Reference Solution. For each draft the user can:
- **Accept**: the Problem joins the Catalogue.
- **Edit and accept**: any edit to a Test Case or the Reference Solution re-runs verification. The Expected Time can be adjusted here too.
- **Reject**: requires a reason. Recent reasons for the same Pattern are passed to later generation requests.

### 8.4 Catalogue seed

- `data/catalogue.json` holds Patterns (with teaching order) and Accepted Problems, including Test Cases, Hints and Reference Solutions. Problems are keyed by `Slug`.
- **On startup**, import is idempotent: insert Problems that are missing, and leave existing ones and the user's own edits alone.
- **"Export Catalogue"** in the Drafts view writes every Accepted Problem back to `data/catalogue.json`, so improvements show up in git diffs.
- **Initial target**: 3–5 Problems per Pattern, produced by this pipeline and reviewed by the author.

### 8.5 Configuration

- The API key comes from .NET User Secrets in development, or the `ANTHROPIC_API_KEY` environment variable for a published build. The model comes from `Settings.AnthropicModel` (default `claude-sonnet-5-5`).
- In development: `dotnet user-secrets set Anthropic:ApiKey <key>` in `src/LeetCoach.Web`.
- Without a key, the generation entry points are disabled with an explanation. Everything else works.

## 9. Testing

- **FSRS**: test vectors from the reference implementation. Given a review history, expected stability, difficulty and intervals must match within tolerance.
- **Scheduling scenarios**, written in domain terms. For example:
  - "three Clean Attempts push the next Review out beyond 14 days";
  - "a Failed Attempt makes the Pattern due tomorrow and flags it weak";
  - "practising early moves the due date out less than practising on time";
  - "merging Patterns replays both histories".
- **Daily Plan**: ordering, the limit on new Patterns, never-seen-before selection, the fallback, and rebuilding after the day changes. `IClock` is faked in these tests.
- **Runner** (Infrastructure tests): one test for each row of §6.5, plus every comparison mode, `ListNode`/`TreeNode` round-trips, and killing an infinite loop.
- **Generation**: `IProblemGenerator` is faked with fixed drafts to test validation, verification and the repair loop. The real Claude client is never called in tests.
- **The Catalogue**: every Problem runs through the real judge and its Problem Set's verification (§12.8, §13.8), and LINQ Problems must catch culture-naive variants of their Reference Solutions (ADR 0009).

## 10. Milestones

Build in vertical slices, each usable before the next starts. All three are built, and so are LINQ's four slices (§12.11) and SQL's three (§13.11).

### Slice 1: Workspace

The solution skeleton, plus one **hand-written** original Problem stored in `catalogue.json`. Monaco editor, Run and Submit, all of §6.5, Hints, the Attempt lifecycle and Outcome selection, and the out-of-process runner.

**Done when**: you can solve the Problem, see each kind of feedback (pass, wrong answer, compile error, runtime error, Time Limit Exceeded), and the ended Attempt is saved with its Outcome and code.

### Slice 2: Planner

Seed Patterns, FSRS with reference-vector tests, derived schedules, the Daily Plan, Weak Patterns, and Pattern editing and merging. Add about 5 more hand-written Problems spread across 2–3 Patterns.

**Done when**: the Daily Plan reacts correctly to Attempts across several simulated days (with a faked clock), and the scenario tests in §9 pass.

### Slice 3: Generation

`IProblemGenerator` (Claude), the verify-and-repair pipeline, the Drafts view, Catalogue export, the "Generate a new Problem" fallback, and running without an API key.

**Done when**: you generate a Problem, it is verified automatically, you accept it, it shows up in the Daily Plan, and it is exported to `catalogue.json`. After that, build the initial Catalogue.

## 11. Decisions made while writing this spec

These came up while writing and weren't covered in the design interview. All were confirmed afterwards.

1. **Credit for non-target Patterns** (§5.4): a Failed or Hinted Attempt is replayed into the Problem's other Patterns (it is real evidence of weakness), but a Struggled or Clean one is **not**, so a single solve can't advance several schedules. This is a simple rule. A partial-weight update is the alternative.
2. **Large Test Cases use generator snippets** (§8.2): an LLM can't reliably write out an input with 10⁵ elements, so large inputs are generated by code from a seed, and their expected outputs are computed by the Reference Solution.
3. **Choosing a Problem by difficulty** (§5.6): Easy for a new Pattern, Medium for a Review.
4. **Abandoned Attempts** count as Failed. An unfinished Problem left for a day probably means you were stuck, but it could also just be an interruption.
5. **Memory cap of 256 MB** and the **10× / 2 s** Time Limit rule are starting values, to be tuned once real Problems exist.
6. **No undo for a Pattern merge** in v1.

### Decisions made while building slice 2

These came up while building the planner. They are reflected in the sections above. All were confirmed by the author.

1. **A Failed review is due the next day** (§5.3). Pure FSRS gives a lapse of a well-learned Pattern an interval of several days. A one-day relearning step, the daily-granularity form of FSRS's relearning steps, keeps "a Failed Attempt makes the Pattern due tomorrow" true for every Pattern.
2. **Days are local calendar days** (§5.3), so practising late one evening and early the next morning counts as a day apart. py-fsrs counts 24-hour periods instead.
3. **The Daily Plan is fixed at the start of the day** (§5.6). Otherwise finishing a Review would push its due date out and drop it from the list mid-day.
4. **Unstarted Patterns without Problems are skipped** for introduction (§5.6), until generation (slice 3) can fill them.
5. **An Attempt awaiting its Outcome is not yet evidence** for any schedule. It counts once the user chooses an Outcome.
6. **Only an Attempt targeting a plan item's Pattern completes that item** (§5.6). Weaker evidence from another Pattern's Attempt updates the schedule but doesn't tick the item off.
7. **A Catalogue slug that was merged away** links its Problems to the Pattern it was merged into, and a Catalogue Pattern whose name matches one the user added by hand reuses the user's Pattern.

### Decisions made while building slice 3

These came up while building generation. They are reflected in the sections above. All were confirmed by the author.

1. **Every draft has a Brute Force** (§8.2). Two independent solutions agreeing with the model's expected values is stronger evidence than one, and it is the only check that the large cases really separate the intended complexity from a naive one (§7.3). It is stored, exported with the Catalogue, and used by the Catalogue tests.
2. **Verification ends by judging the finished Problem as a Submit** (§8.2), so a checker that rejects the Reference Solution's own answer, or a Time Limit too tight for it, is caught before review.
3. **Harmless slips are corrected, not repaired**: a taken slug is numbered, an odd Expected Time falls back to the default, the difficulty is the one requested, unknown Pattern slugs are dropped, and any link that isn't an `https://leetcode.com/problems/…` page is dropped. Only mistakes the model must fix cost one of the two repairs.
4. **Bounds on what verification accepts**: the Reference Solution must finish each case within 2 s (so the Time Limit is at most 20 s), and a large case's computed output must be under 100,000 characters (large cases test speed, so their answer should be small).
5. **Generations run in the background**, at most three at once and one per Pattern, so leaving the page doesn't lose a run of several minutes. They are kept in memory; a restart forgets them, but never a stored draft.
6. **Drafts can't be practised.** The workspace refuses Draft and Rejected Problems, so an unreviewed Problem never produces an Attempt.
7. **Editing a draft keeps its signature, comparison mode and Patterns.** Changing those would invalidate everything else; reject it and generate again instead. Any edit to a Test Case, solution or checker re-runs verification, which also recomputes the large outputs and the Time Limit.
8. **"Export Catalogue" writes to the repository's `data/catalogue.json`** (found from the app's folder), not the copy the app reads from its build output. Problems already in the file keep their place and new ones are appended, and the format is deterministic: exporting an unchanged Catalogue reproduces the file byte for byte, which a test checks.
9. **Refusal fallbacks are on** for models that support them, so a policy decline is retried server-side on another model rather than ending the generation.
10. **Import fills in a missing Brute Force** on a Problem that already exists (§8.4). It only adds a field that was empty, so it can't undo an edit; without it, Problems imported before brute forces existed would lose theirs on the next export.
11. **Long lists of numbers in the Catalogue file fill lines**, rather than one value per line, since a large case's computed output can be thousands of numbers.

### Decisions made while building pausing

These settle the questions that were left open when pausing was planned for v2 (§6.7). All were confirmed by the author.

1. **Pauses are stored as intervals on the Attempt** (`Pauses`, a JSON column), not as a running total. They are part of the Attempt under ADR 0004, and intervals keep the record auditable: time spent, paused time and every pause can all be derived from them. An unreadable value reads as no pauses, so one bad row can't stop Attempts loading.
2. **A pause doesn't stop the 24-hour abandonment clock.** Pausing and resuming count as activity, but a pause that lasts 24 hours abandons the Attempt as Failed, ending it when the pause began. That makes 24 hours the longest pause, and it guarantees the lock can't outlive a forgotten pause. Trying to resume after that closes the Attempt instead and says why.
3. **The lock covers every page in every tab**, dialogs included. It is read from the database, so it holds after a reload or a restart, and an in-process broadcast tells open tabs to look again straight away. The app stays rendered under the lock, hidden and inert, so Resume brings back the editor's undo history and the last results.
4. **Pauses don't cap the Outcome.** The Outcome is self-reported anyway, and the lock hides the Problem in the app, though not elsewhere. The Outcome dialog shows the time spent against the Expected Time and how many times the user paused, so the choice between Struggled and Clean is an informed one.
5. **Only one Attempt can be paused at a time**, since the lock leaves nothing else to pause. If two tabs race, the Attempt paused first holds the lock.
6. **Pausing is offered only once an Attempt has started**: before the first action there is no clock to stop. Run and Submit are refused while paused, and the latest edits are saved before the pause takes effect.

### Decisions made while building Practice Difficulties

These came up while adding the choice of difficulties the plan offers (§5.6). All were confirmed by the author.

1. **A set, not a minimum or a range.** Easy, Medium and Hard are chosen independently (e.g. Easy and Hard only). At least one must be chosen; saving none is refused.
2. **The difficulty preferences still apply within the set.** With Medium and Hard chosen, a new Pattern is introduced with Medium; with Easy and Hard, a Review gets Easy. A Problem generated from the Daily Plan or a Pattern's page defaults to that same difficulty, so the plan can offer it, and the generate dialog warns when the chosen difficulty isn't practised.
3. **Filtering never changes schedules.** A due Review whose Pattern has nothing at the Practice Difficulties stays in the plan, with no Problem and the offer to generate one, rather than being dropped. Dropping it would hide a due Review just because of a display preference.
4. **An item already worked on today stays**, even if its Problem's difficulty is no longer practised.
5. **Items hand over a contested Problem.** Fewer difficulties make it likelier that a Problem linked to two Patterns is the only one one of them can use; choosing in plan order would leave that item empty, so the other item takes its next choice instead.
6. **Stored as flags in one integer column.** A stored value outside the known levels keeps the levels it does name, and one naming none means every difficulty, so a hand-edited database can't empty the plan or crash it. Settings saved before this existed practise every difficulty.
7. **Settings show what a choice leaves out**: the Problem count at each difficulty, and which Patterns would have nothing to offer.

### Decisions made while fixing the judge's culture

These came up when the judge was found to hide culture bugs (ADR 0009). All were confirmed by the author.

1. **One fixed culture, not the user's own.** Verdicts must not depend on Windows settings, so every run uses `tr-TR`, chosen because it breaks upper-casing, default string sorting and decimal formatting at once.
2. **Not several cultures per run.** Running every case under two or more cultures would catch more, but it would multiply run time, and the judge serialises runs so their timings mean something (§7.2).

## 12. Problem Sets and LINQ (v2)

### Problem Sets

This section was the design for v2, and is built: Problem Sets and all four LINQ slices (§12.11).

v1 is entirely about data structures and algorithms. v2 adds **Problem Sets**: separate collections of Patterns and Problems, each testing a different kind of knowledge. The first new one is **LINQ**, which tests fluency with C#'s query operators (`GroupBy`, `Join`, `SelectMany`, `Aggregate`, deferred execution) rather than algorithmic technique. Everything in v1 becomes the **Algorithms** Problem Set, and works exactly as before.

The design below settles the questions that were left open here. Its decisions are listed in §12.12, and were confirmed by the author, and the change to verification is recorded in [ADR 0008](adr/0008-verification-depends-on-the-problem-set.md).

#### 12.1 Model

**ProblemSet** (new entity): `Id`, `Slug` (stable, unique: `algorithms`, `linq`), `Name`, `Description`, `Order`, `IsActive`, `Verification` (a Verification Profile, §12.3), `ProblemsPerDay`, `NewPatternsPerDay`, `PracticeDifficulties`, and the default Expected Time for each difficulty.

- **Pattern** gains `ProblemSetId`. The Pattern's definition widens from "problem-solving technique" to "the recognisable idea a Problem Set schedules": a technique in Algorithms, a choice of operators in LINQ (e.g. a left join is `GroupJoin` with `DefaultIfEmpty`). ADR 0003 applies unchanged: LINQ schedules Patterns, not Problems.
- `TeachingOrder` is ordered **within** a Problem Set.
- A Problem belongs to the Problem Set of its Patterns. All of a Problem's Patterns must be in one Problem Set, and the validator refuses a Problem that mixes them.
- Two Patterns can be merged only if they are in the same Problem Set.
- **Problem** gains `ProvidedTypes?` (§12.4), `AnswerRules` (§12.6) and `PlainSolution?` (§12.3).
- **Settings** loses `ProblemsPerDay`, `NewPatternsPerDay` and `PracticeDifficulties`. They move to each Problem Set, and a migration copies the current values to Algorithms. `DesiredRetention` and `AnthropicModel` stay global.

#### 12.2 Planning

- The Daily Plan is one section per **active** Problem Set, in `Order`. Each section is built by §5.6 on its own, with that Problem Set's Patterns, slots, new-Pattern limit and Practice Difficulties. A Problem Set's sections never compete for slots, so adding LINQ can't push out an Algorithms Review, and the reverse.
- LINQ defaults to 1 Problem a day and 1 new Pattern a day, and starts **inactive**, so upgrading changes nothing until the user turns it on.
- **Deactivating** a Problem Set hides its section and its Weak Patterns. It changes no schedule (ADR 0004): its Reviews keep falling due, and when it is turned on again §5.6 takes the most overdue first, at most that Problem Set's `ProblemsPerDay`.
- Weak Patterns (§5.7) are ranked within each Problem Set, since stabilities from different kinds of knowledge aren't comparable.
- Problems from inactive Problem Sets can still be opened and practised from anywhere in the app, as with Practice Difficulties. Attempts at them update schedules as usual.

#### 12.3 Verification Profiles

Each Problem Set has one **Verification Profile**, which decides what §8.2 step 3 checks and what a Problem must contain (ADR 0008).

**Algorithmic** (Algorithms): §7.3 and §8.2 exactly as in v1. Large Test Cases with generators, a Brute Force that exceeds the Time Limit on a large case, and the Time Limit taken from the Reference Solution's slowest case.

**Fluency** (LINQ): the question is whether the user can express an answer idiomatically, not whether it's fast.
- **No large Test Cases and no Brute Force.** Most LINQ Problems are linear whichever way they are written, so a Brute Force that times out can't exist. Requiring one would make the Problem Set impossible to verify.
- **At least one Answer Rule** (§12.6), so a Problem can't be solved with a loop that ignores the operators it is about.
- **A Plain Solution** takes the Brute Force's place as the independent cross-check: an obviously correct solution that **ignores the Answer Rules**, usually with loops. It must pass every Test Case and **break at least one Answer Rule**. Agreeing proves the expected values are right; breaking a rule proves the rules really constrain the answer. This matches what the Brute Force proves about large cases.
- The Reference Solution must pass every Test Case and satisfy every Answer Rule.
- The Time Limit is 2000 ms (the §7.3 minimum, since nothing is large). It only stops runaway code, such as an eager solution reading an endless sequence (§12.5).
- Test Cases: 2–3 visible and 6–12 hidden, as in v1. The hidden ones must cover the cases LINQ makes easy to get wrong: empty input, ties, duplicates, `null` elements and case sensitivity.

Expected Time defaults for LINQ are Easy 5, Medium 10 and Hard 20 minutes.

#### 12.4 Signatures and Provided Types

Supported types (§6.1) gain:

| Type | Test Case encoding | Notes |
| --- | --- | --- |
| `decimal` | JSON number | Compared by value, so `150` equals `150.00`. The comparer already does this for non-integers, within `double` precision. |
| `IEnumerable<T>` | as a parameter, a JSON array or a sequence object (§12.5); as a return value, a JSON array | `T` is any supported type except `ListNode` and `TreeNode`. A returned sequence is enumerated once by the harness, after the method returns and on the solution's thread, so the work it does lazily counts against the Time Limit and exceptions raised inside a lambda are reported against that case and line. |
| `Dictionary<K, V>` | JSON object | `K` is `string`, `int`, `long` or `char`, written as the key's invariant string form. `V` is any supported type. Key order never matters (objects already compare that way). |
| Provided Types | JSON object, one property per record member, camelCase | see below |

**Provided Types**: a Problem may carry `ProvidedTypes`, C# source declaring **positional records only** (e.g. `public record Employee(string Name, string Department, decimal Salary);`), with members of supported types.
- They are compiled into the same assembly as the user's code, and shown above the stub as "Provided for you", as `ListNode` and `TreeNode` are now (`StarterCode`).
- The harness builds a record from a JSON object through its positional constructor, matching parameter names case-insensitively, and writes a record back as an object of its public properties.
- The validator refuses anything but `public` record declarations, a member type outside the supported set, and a name clashing with `Solution`, `ListNode`, `TreeNode` or a type in the namespaces every solution imports (`System`, `System.Collections.Generic`, `System.Linq`, `System.Text`).
- In a Test Case, a record's object must give every member (`null` is allowed for a reference type or a `T?`), and a property the record doesn't have is an error, so a typo can't silently test something else.
- Value tuples aren't supported. A Problem returns a Provided Type instead, which also reads better in test feedback (`{"name":"Ann","department":"IT"}` rather than `{"item1":…}`).

#### 12.5 Sequence inputs

An `IEnumerable<T>` parameter can be given an **instrumented sequence**, which records how the solution consumed it. A Test Case can then check the behaviour LINQ is really about, not only the answer. In `InputJson`, the parameter's value is either:

- a plain array: an ordinary sequence (a list), with nothing checked; or
- a **sequence object** with some of these properties:

| Property | Meaning | Fails when |
| --- | --- | --- |
| `items` | the elements | — |
| `cycle` | elements repeated forever, instead of `items` | (see `maxRead`) |
| `maxPasses` | how many times the sequence may be enumerated | `GetEnumerator` is called more often, e.g. `Count()` then `Where(...)` |
| `maxRead` | how many elements may be pulled in total | more are read, e.g. `ToList()` before `First`. Required with `cycle`. |
| `deferred` | `true`: the method must not read the sequence until its result is enumerated. Only for a method returning `IEnumerable<T>`. | an element is asked for before the method returns |

- A violation is a new verdict, **Sequence Misuse**, reported like a wrong answer with a plain explanation: "`numbers` was enumerated twice; at most once is allowed" or "`numbers` was read before the result was enumerated, so the query isn't deferred", and the line that broke the limit when it is in the user's code. The case counts as failed, even if the answer was right.
- A `cycle` sequence with `maxRead` makes "stops early" testable without waiting for the Time Limit: an eager solution fails as soon as it reads one element too many.
- Test feedback shows a sequence object's input as its elements followed by its limits (`[1, 2, 3, …] repeating · read at most 10`).

These checks make the **Deferred execution** Pattern (§12.9) possible.

#### 12.6 Answer Rules

`AnswerRules` is a set chosen from a fixed list. Each rule is checked by a Roslyn syntax walker over the user's whole code, helper methods included, after compiling and before any case runs:

| Rule | Refuses |
| --- | --- |
| `NoLoops` | `for`, `foreach`, `while`, `do` and `goto` |
| `SingleExpression` | a method body other than one expression (an expression-bodied member or a single `return`), in the method being solved |
| `QuerySyntax` | an answer without a query expression (`from … select …`) |
| `MethodSyntax` | an answer with a query expression |

- A broken rule is reported as a compile error with inline markers (§6.5), with IDs `LC0101`–`LC0104` (`LC0001`–`LC0003` already report a missing `Solution`, a missing method and a slow compile) and a message naming the rule, so the existing compile-error feedback shows it unchanged. A Run or Submit that breaks a rule runs no cases, and the Submit still counts in `SubmitCount`.
- The statement lists the Problem's rules under **Rules**, generated from `AnswerRules`, so the text and the check can't disagree.
- Rules are only for the Fluency profile. An Algorithmic Problem has none.

#### 12.7 Generation

- `IProblemGenerator.GenerateAsync` is unchanged. The Pattern decides the Problem Set, and the Problem Set's Verification Profile chooses the prompt, the draft schema and the checks.
- The Fluency draft schema drops the large-case generators and the Brute Force, and adds `providedTypes`, `answerRules`, `plainSolution` and sequence objects in Test Case inputs.
- `DraftValidator` checks the profile's requirements (§12.3), and `ProblemVerifier` runs the profile's checks. Repair (at most 2) and the Drafts view are unchanged.
- The LINQ prompt asks for scenarios that need the Pattern's operators, rather than "use `GroupBy`" exercises. It asks for Hints that get more specific, with only the last one naming the operator.
- `SimilarLeetCodeUrl` doesn't apply to LINQ and is always dropped (§11, slice 3, item 3).

#### 12.8 Catalogue

- `catalogue.json` gains a `problemSets` array: slug, name, description, order, Verification Profile and the default Expected Time at each difficulty. Planning settings aren't in it: they are the user's, and a Problem Set new to the database starts inactive with 1 Problem and 1 new Pattern a day. Each Pattern gains `problemSet`, a slug; a Pattern without one belongs to `algorithms`, so the current file stays valid.
- Problems gain `providedTypes`, `answerRules` and `plainSolution`, each left out when empty, so export still reproduces an unchanged file byte for byte (§11, slice 3, item 8).
- Import stays idempotent (§8.4): a missing Problem Set is inserted, and an existing one, including the user's settings for it, is never touched.
- `CatalogueTests` runs each Problem through its own profile's checks: Brute Force and large cases for Algorithms; Plain Solution and Answer Rules for LINQ.

#### 12.9 The LINQ Problem Set

Patterns, in teaching order:

| # | Pattern | Operators |
| --- | --- | --- |
| 1 | Filtering and projection | `Where`, `Select`, `OfType` |
| 2 | Flattening | `SelectMany` |
| 3 | Ordering and partitioning | `OrderBy`/`ThenBy`, `Skip`, `Take`, `TakeWhile`, `Chunk` |
| 4 | Element operators | `First`, `Last`, `Single` and their `OrDefault` forms, `ElementAt` |
| 5 | Set operations | `Distinct`, `DistinctBy`, `Union`, `Intersect`, `Except`, comparers |
| 6 | Indexed and paired sequences | indexed `Select`/`Where`, `Zip`, `Index` |
| 7 | Aggregation | `Sum`, `Count`, `MinBy`/`MaxBy`, `Aggregate` with a seed |
| 8 | Grouping | `GroupBy`, `ToLookup`, `ToDictionary`, `CountBy`, `AggregateBy` |
| 9 | Joins | `Join`, `GroupJoin`, left joins with `DefaultIfEmpty` |
| 10 | Deferred execution | lazy pipelines, single enumeration, early exit, `yield return` |

**Seed content.** The author's local LINQ exercise collection (40 exercises adapted from PYnative's C# LINQ exercises) is the syllabus, not the source text. ADR 0005 applies: each Problem is rewritten as an original scenario, with new examples, 2–3 graded Hints and the full Test Case set, and passes Fluency verification. The initial target is 2 hand-written Problems per Pattern (one Easy, one Medium); generation fills in the rest, to 3–5 per Pattern as in §8.4. The collection's 33 Easy exercises are mostly single-operator warm-ups. They suit a newly introduced Pattern, but a Review needs a Problem where the operator has to be recognised, so Medium Problems matter more here.

No Attempts are created from progress made outside LeetCoach. Under ADR 0004 they would be invented history.

#### 12.10 Not included

- Problems that span Problem Sets, and Problem Sets in languages other than C#.
- `IQueryable` and translation to SQL (EF Core). That would need a database inside the harness, which is a different Problem Set (SQL, §13).
- `ILookup`, `IGrouping` and value tuples as signature types. Problems use `Dictionary` and Provided Types instead.
- Answer Rules beyond the four in §12.6, such as "no `ToList`". `maxPasses` and `deferred` (§12.5) test what such a rule would be for, and test it by behaviour.

#### 12.11 Building it

Build in vertical slices, as in §10: each one adds LINQ practice that can be used before the next starts. Each slice adds the next Patterns in teaching order (§12.9) with their hand-written seed Problems (2 per Pattern, one Easy and one Medium), so the Daily Plan never has to skip a Pattern for lack of Problems (§5.6).

1. **Thinnest LINQ**: Problem Sets (§12.1–12.2: the entity, Pattern membership, the migration, per-Problem-Set planning and settings) and the Catalogue format (§12.8). The Fluency profile (§12.3) with the `NoLoops` rule and the Plain Solution. Signatures use only the v1 types (§6.1). Patterns 1–6: Filtering and projection, Flattening, Ordering and partitioning, Element operators, Set operations, and Indexed and paired sequences.
   **Done when** the Algorithms plan, its tests and the exported Catalogue are unchanged; the LINQ section can be turned on and introduces Pattern 1; a looping answer is refused with an inline marker; and every seed Problem passes `CatalogueTests`.
   This is the largest slice, because Problem Sets have to come first. It can be split if needed: first Problem Sets with only Algorithms (no visible change, proven by the existing tests), then the Fluency profile and the Patterns.
2. **Domain data**: `decimal`, `Dictionary<K, V>`, Provided Types, and `IEnumerable<T>` as an ordinary parameter and return type (§12.4). The `SingleExpression`, `QuerySyntax` and `MethodSyntax` rules (§12.6). Patterns 7–9: Aggregation, Grouping and Joins.
   **Done when** each new type round-trips in the runner tests; a record-based Problem shows its Provided Types above the stub; and the slice's seed Problems pass `CatalogueTests`.
3. **Sequence checks**: sequence objects, the Sequence Misuse verdict and how test feedback shows them (§12.5). Pattern 10: Deferred execution. Sequence checks can also be added to Test Cases of the earlier Patterns' Problems.
   **Done when** each check (`maxPasses`, `maxRead` with `items` and with `cycle`, and `deferred`) has a failing and a passing runner test, and the Deferred execution seed Problems pass `CatalogueTests`.
4. **Generation**: the Fluency prompt and draft schema, and the Drafts view fields (§12.7). It comes last because the draft schema follows the types and sequence checks, so building it earlier would mean rewriting it in slices 2 and 3.
   **Done when** a LINQ Problem is generated, verified, accepted, offered in the LINQ section of the Daily Plan and exported.

#### 12.12 Decisions

1. **Planning settings move to each Problem Set**, rather than one daily total shared between them. Separate counts need no rule for dividing slots, and one Problem Set can never crowd out another's Reviews.
2. **LINQ starts inactive**, so upgrading leaves the plan as it was.
3. **The Pattern's definition widens** rather than LINQ getting its own term. Everything that works on Patterns (FSRS, merging, Weak Patterns, Target Patterns) applies to LINQ unchanged.
4. **Fluency Problems have no large cases and no Brute Force**, and a Plain Solution that breaks an Answer Rule takes its place (ADR 0008).
5. **Answer Rules are reported as compile errors**, so they reuse the inline-marker feedback and don't spend a Test Case.
6. **Sequence checks are per Test Case**, not per Problem. A Problem can have ordinary cases for the answer and a few strict ones for laziness, and the strict ones are visible in the input.
7. **Provided Types are positional records declared per Problem**, not shared across a Problem Set, so every Problem stays self-contained in the Catalogue and in a generated draft.
8. **The LINQ exercise collection is a syllabus only**; its text isn't copied (ADR 0005).

#### 12.13 Decisions made while building slice 1

These came up while building Problem Sets, the Fluency profile and the first LINQ Patterns. They are reflected in the sections above. All were confirmed by the author.

1. **Planning settings stay out of the Catalogue** (§12.8). Exporting them would write the user's choices into the seed file, and importing them would override a new user's. A new Problem Set starts inactive with 1 Problem and 1 new Pattern a day; Algorithms keeps the settings it had before Problem Sets existed, which the migration copies across.
2. **Answer Rule ids are `LC0101` onwards** (§12.6), since `LC0001`–`LC0003` were already in use. Rules are checked only once the code compiles, so the first thing to fix is always a real compile error, and at most 10 markers are shown per rule.
3. **Generation is refused for LINQ Patterns until slice 4**, with an explanation, rather than drafting a LINQ Problem under the Algorithmic schema. The generate dialog only lists Patterns that can be generated for, and the model is only told about Patterns in the same Problem Set. (Slice 4 lifted the refusal; see §12.16.)
4. **Bad data can't empty the plan.** A Pattern pointing at a Problem Set that isn't stored joins the first Problem Set; no stored Problem Sets at all means Algorithms with its defaults; and a stored default Expected Time outside 1–180 minutes falls back to v1's.
5. **A Catalogue Pattern reuses a hand-made one of the same name only within its own Problem Set**, so LINQ's "Filtering and projection" can never be folded into an Algorithms Pattern the user happened to name the same.
6. **The Today page shows section headings only once a second Problem Set exists**, so with Algorithms alone it looks as it did in v1. Weak Patterns shows a few from each active Problem Set, so one can't crowd out the other.
7. **Settings saves each Problem Set separately.** An inactive Problem Set keeps its stored numbers if its hidden fields are out of range, and "Restore defaults" resets the numbers but leaves which Problem Sets are on alone.
8. **The LINQ seed Problems use only v1's signature types** (arrays of scalars), as slice 1 planned; the Patterns that need records, dictionaries or `decimal` (Aggregation, Grouping, Joins) come with slice 2.

#### 12.14 Decisions made while building slice 2

These came up while building `decimal`, `Dictionary<K, V>`, Provided Types, `IEnumerable<T>`, the three syntax rules and Patterns 7–9. They are reflected in the sections above. All were confirmed by the author.

1. **Signature types compose.** A type is a scalar (`decimal` included), a nullable scalar or Provided Type (`int?`, `Employee?`), a Provided Type, or an array, `IList<T>`, `IEnumerable<T>` or `Dictionary<K, V>` of a type, nesting at most two levels as v1 did (`int[][]` yes, `int[][][]` no). `ListNode` and `TreeNode` still only stand alone. This is a little wider than §12.4's table (e.g. `IEnumerable<int?>` or `Dictionary<string, Employee[]>`), at no extra cost, since the converter is recursive anyway.
2. **Provided Types are checked by Core's own strict parser**, not Roslyn, which Core doesn't reference. It accepts only `public [sealed] record Name(Type Member, …);` and `//` comments, so a mistake is explained when the Problem is imported, not as "the test data failed to compile" when it is run. `public` is required because C# refuses a public method whose parameter type is less accessible (CS0051), and the user would see that as an error in their own code.
3. **A solution that declares a Provided Type again gets `LC0004`** at its own declaration. Roslyn would report the clash in the Provided Types' file, where the user can't see it. A type of the same name nested in `Solution` or inside a namespace is a different type, and is fine.
4. **Only results that may still run the solution's code are written on its thread**: anything other than v1's scalars, arrays, lists, linked lists and trees. A lazy `IEnumerable<T>` result, or one inside a record or dictionary, is read under the Time Limit, so an endless sequence can't hang the judge. v1's types are written as before, so Algorithms timings and Time Limits don't move.
5. **`SingleExpression` looks only at the method being solved**, so helpers may have bodies; `QuerySyntax` is satisfied by a query anywhere in the user's code, helpers included; `MethodSyntax` marks every query's `from`. A Problem requiring both `QuerySyntax` and `MethodSyntax` is refused, since no answer could keep both.
6. **Statements don't restate the Answer Rules**; the Rules box under the statement lists them, generated from `AnswerRules` (§12.6).

#### 12.15 Decisions made while building slice 3

These came up while building sequence objects, the Sequence Misuse verdict and Pattern 10. They are reflected in the sections above. All were confirmed by the author.

1. **A plain array is still passed as a list**, and only a sequence object is instrumented, so slice 2's Problems behave and time exactly as before. The instrumented sequence implements nothing but `IEnumerable<T>`, so LINQ can't take a shortcut through `ICollection<T>`: `Count()`, `Last()` and `ElementAt` really enumerate it.
2. **A broken limit stops the solution at once.** The sequence throws an `InvalidOperationException` at the call that broke it, so an eager read of a `cycle` fails in milliseconds rather than at the Time Limit. The first violation is remembered, and it is the verdict whatever it led to: an exception, an answer from a solution that caught it (right or wrong), a timeout, or a crash on a thread the solution started (PLINQ included).
3. **`deferred` counts every request for an element**, including the one that finds an empty sequence's end, so an eager `ToList()` fails even on an empty case. Calling `GetEnumerator` alone doesn't count, since `GetEnumerator` alone reads nothing.
4. **Sequence Misuse carries the line** in the user's code that broke the limit, so the editor marks it like a runtime error. Feedback shows the explanation without an exception type.
5. **The shape is checked in Core, the elements in the harness.** The validator refuses an unknown property (so a typo like `maxReads` can't silently check nothing), both or neither of `items` and `cycle`, an empty `cycle`, a `cycle` without `maxRead`, a limit that isn't a whole number of at least 0, and `deferred` on a method that doesn't return `IEnumerable<T>` (any other result is built before the method returns, so the check could only fail). `maxPasses: 0` and `maxRead: 0` are allowed: they say the input mustn't be touched, e.g. when `count` is 0. The harness checks the elements against the parameter's item type, as for arrays.
6. **Only a parameter takes a sequence object**, not a value nested in an array, dictionary or record. An object given for a parameter that isn't `IEnumerable<T>` is a record or dictionary, as before.
7. **Custom inputs can use sequence objects.** The harness checks them with the same rules, so the user can try a limit before submitting.
8. **Feedback wording**: `[1, 2, 3, …] repeating` for a cycle, then `enumerated at most once`, `read at most 10` and `deferred`, joined by ` · `. The statement's examples use the same form.
9. **Statements state their limits** ("can be enumerated only once"), so a hidden case never fails a rule the statement didn't mention.
10. **Slice 2's Problems gained `maxPasses: 1` cases** where both their Reference and Plain Solutions honour it: Till Takings, Lowest Balance, Department Payroll and Parcel Labels. Parcel Labels' Plain Solution now builds a dictionary of the lockers first, since searching the lockers again for each parcel is what a join avoids. Member Spend is unchanged: its Plain Solution reads the bookings once per member. Databases that already hold these Problems keep their old versions (§8.4).

#### 12.16 Decisions made while building slice 4

These came up while building LINQ generation: the Fluency prompt and draft schema, and the Drafts view fields. They are reflected in the sections above. All were confirmed by the author.

1. **The request carries the Problem Set**, not only the Pattern, and everything downstream follows its Verification Profile: the system prompt and draft schema, the validator's requirements, the verifier's checks and the progress messages. A request without one is for Algorithms, so nothing about Algorithms generation changed. A Pattern whose Problem Set isn't stored is generated for as the first Problem Set, as the plan treats it (§12.13, item 4).
2. **Each profile has its own system prompt**, rather than one prompt with a LINQ section. The LINQ prompt drops large cases, Brute Forces and LeetCode links, and explains the extra types, Provided Types, sequence objects and Answer Rules. Each is cached on its own.
3. **Answer Rules are drafted by name** (`"NoLoops"`), constrained by the schema to the four the judge knows. An unknown name, no rules at all, or both `QuerySyntax` and `MethodSyntax` costs a repair, since the model meant some constraint by it.
4. **What a LINQ draft can't have is dropped, not repaired**: large-case generators, a Brute Force and a LeetCode link (§12.7). The Fluency schema has no field for them, so they only appear if a reply ignores the schema.
5. **A LINQ draft's Expected Time is accepted between 2 and 60 minutes**; anything else falls back to the Problem Set's default for the difficulty (Easy 5, Medium 10, Hard 20), as Algorithms falls back to its own.
6. **Editing a LINQ draft can change its Answer Rules and Plain Solution**, which re-runs verification. Its Provided Types stay as generated, like the signature that names them (§11, slice 3, item 7). A large case can't be added and a Brute Force or LeetCode link is never kept.
7. **A draft's Problem Set is its first Pattern's**, following merges. All of a Problem's Patterns are in one Problem Set (§12.1).
8. **Generation is refused only for a Verification Profile this version doesn't know**, e.g. one written by a newer app. Every known profile has a prompt and a schema, so every Pattern can be generated for, and the generate dialog lists Patterns from every Problem Set, labelled by set, warning about the chosen Pattern's own Practice Difficulties.
9. **The Drafts view shows a LINQ draft as the workspace will**: the Rules box under the statement (one shared component), its Provided Types above the stub, and the Plain Solution in place of the Brute Force.

Pausing an Attempt was planned here and has been built ahead of v2; see §6.7, with its decisions in §11.

## 13. The SQL Problem Set

This section was the design for SQL, and is built: all three slices (§13.11).

The third Problem Set is **SQL**: the queries asked in SQL interview rounds (joins, anti-joins, aggregation, window functions, gaps and islands), written in T-SQL and run against SQL Server. It tests whether the user gets exactly the right rows, including on NULLs, ties, duplicates and rows with no match. Neither existing Verification Profile can verify that, so it has its own (ADR 0010).

Out of scope: the T-SQL dialect for its own sake (`MERGE`, `TRY/CATCH`, procedures, transactions), and DML (see §13.10).

#### 13.1 Model and planning

SQL is a Problem Set like LINQ, and §12.1–12.2 apply unchanged: its own Patterns and teaching order, its own Daily Plan section and planning settings, and it starts **inactive** with 1 Problem and 1 new Pattern a day.

- **Problem** gains `Schema` (the tables, §13.4), `AlternativeSolution?` and `PlausibleMistakes` (§13.2). Whether rows must be in order is its existing `Comparison`: `Unordered` or `Exact` (§13.5). A SQL Problem has no signature, Provided Types, Answer Rules, Brute Force, Plain Solution or large cases.
- **If SQL Server LocalDB isn't installed**, the SQL Problem Set can't be turned on, and Settings says why. Everything else works, as when generation has no API key (§8.5).

#### 13.2 The Relational profile

ADR 0010 explains why neither Algorithmic nor Fluency fits. **Relational** keeps ADR 0008's two goals:

- **An Alternative Solution** is a second correct query, written by a different method from the Reference Solution (e.g. a correlated subquery where the Reference Solution ranks with a window function). It must agree with every Test Case. It is the independent cross-check of the expected outputs.
- **Plausible Mistakes**: 2–4 realistic wrong queries, each with a one-line description of what is wrong (an `INNER JOIN` where rows without a match must survive; `RANK` where ties mustn't skip; `= NULL`; `COUNT(*)` for `COUNT(column)`; `NOT IN` against a column holding NULL). **Each must fail at least one hidden Test Case.** This proves the hidden cases catch the bugs the Pattern is about.
- The Reference Solution must pass every Test Case. Every solution and mistake must pass the one-query check (§13.3).
- The Time Limit is a flat 2000 ms. It only stops runaway queries, such as an accidental cross join.
- Test Cases: 2–3 visible and 6–12 hidden. The hidden ones must cover the cases SQL makes easy to get wrong: empty tables, NULLs, ties, duplicates, rows with no match and groups of one.
- Expected Time defaults are Easy 5, Medium 12 and Hard 25 minutes.

None of the three solutions is shown while practising, apart from the Reference Solution as now (§6.6).

#### 13.3 Execution

SQL is judged against **SQL Server LocalDB** (T-SQL, the real engine), not an emulator.

- **The instance** is a dedicated LocalDB instance named `LeetCoach`, created and started on demand. LeetCoach never uses the shared `MSSQLLocalDB`, so it can't touch the user's own databases.
- **Cold start**: LocalDB stops itself when idle and takes several seconds to start. The instance is warmed up in the background when a SQL Problem is opened, so the first Run isn't the slow one.
- **The judge runs in the app's process** through `Microsoft.Data.SqlClient`, not through the harness: there is no user code to load. ADR 0006 still applies: this is not a sandbox. Runs share the existing semaphore, so timings stay meaningful.
- **Each Run or Submit gets a scratch database**, `LeetCoach_Judge_<guid>`, built from the Problem's schema and dropped afterwards. Each Test Case inserts its rows in a transaction, runs the query, reads the results and rolls back. Any `LeetCoach_Judge_*` database left by a crash is dropped at startup.
- **Collation** is SQL Server's default, `SQL_Latin1_General_CP1_CI_AS` (case-insensitive), as an interview or a real database would have. ADR 0009's hostile culture doesn't carry over: collation is a property of the schema the user is given, not a bug in their code. A Problem where case matters says so and tests it.
- `MAXRECURSION` stays at its default of 100.

**The answer is one query**: a single `SELECT`, optionally led by `WITH` CTEs, whose result set is the answer. It is parsed with `Microsoft.SqlServer.TransactSql.ScriptDom` before anything runs.
- A parse error is a compile error with inline markers (§6.5).
- Anything that isn't one query is refused as a compile error, `LC0201`, at the offending statement. That covers DML, DDL, several statements, `EXEC`, `SELECT … INTO`, variables, temp tables, `OPENROWSET` and its relatives, and a top-level `FOR XML`/`FOR JSON` (§13.14). No case runs, and a Submit still counts in `SubmitCount`, as for Answer Rules (§12.6).
- An error SQL Server raises while running (an invalid column, a divide by zero, a failed conversion) is a runtime error on that Test Case, marked on the line of the name it is about when there is one (§13.14).

#### 13.4 Schema and Test Cases

- **`Schema`** is `CREATE TABLE` statements only: column types, `PRIMARY KEY`, `NOT NULL`, `UNIQUE` and `FOREIGN KEY`. The validator checks it with ScriptDom.
- **Column types** are those in the table below. `char`/`nchar` (their space padding makes exact comparison a trap that is about schema design, not queries), `datetime`, `money`, `uniqueidentifier`, `xml`, spatial types and `sql_variant` are refused.

| SQL type | JSON | Note |
| --- | --- | --- |
| `int`, `bigint`, `smallint`, `tinyint` | number | |
| `decimal(p,s)`, `numeric` | number | compared by value |
| `float`, `real` | number | compared within `double` precision |
| `nvarchar(n)`, `varchar(n)` | string | |
| `date`, `datetime2`, `time` | ISO string | |
| `bit` | `true`/`false` | `1`/`0` also accepted in input |

- **Input** is an object with one property per table, each an array of row objects: `{"Orders": [{"id": 1, "customerId": 7, "amount": 12.50}], "Customers": []}`. Every table must appear (an empty array is allowed), and every row must give every column, with `null` only for a nullable column, so a typo can't silently test something else (as with Provided Types, §12.4). Table and column names match case-insensitively, as SQL Server does under this collation.
- **Constraints are enforced**: a Test Case that breaks a key, `NOT NULL` or a foreign key fails verification, so every case is data that could really exist.
- **Expected output** is an array of row objects: `[{"name": "Ann", "total": 30}]`.
- **Custom input** uses the same format.

#### 13.5 Comparing result sets

- **Rows** compare as a multiset (duplicates count), unless the Problem is ordered (`Comparison` is `Exact`), when they compare in order and the statement must say how to order them.
- **Columns** are matched by name, case-insensitively. Column order is ignored. A missing or extra column fails the case with a plain message ("expected a column `total_spent`; the result has `spent`").
- **Values**: NULL equals NULL for this purpose. Numbers compare by value (`150` equals `150.00`). Dates and times compare in ISO form. Strings compare exactly, case and trailing spaces included. Result columns of any type SQL Server can produce are read by their .NET type, so a computed `money` or `float` still compares.

#### 13.6 Workspace

- In place of the signature and "Provided for you", the statement shows **the schema**: each table's columns, types and keys, read-only. Visible Test Cases are shown as small tables.
- The editor is Monaco in `sql` mode. The starter code is a `SELECT` with a comment naming the expected columns.
- **Wrong-answer feedback** shows the expected and actual result sets as tables, with missing and unexpected rows highlighted, in place of a JSON diff.

#### 13.7 Generation

- The Relational profile has its own system prompt and draft schema (§12.16 item 2). The draft gives `schema`, `comparison`, Test Cases as in §13.4, `referenceSolution`, `alternativeSolution`, `plausibleMistakes` (2–4, each a query and a description), Hints and `similarLeetCodeUrl`.
- **`SimilarLeetCodeUrl` is kept** for SQL. Unlike LINQ, interview SQL Problems have real LeetCode counterparts, and solving the original afterwards is useful. ADR 0005 still applies: the text is never copied.
- The prompt asks for scenarios that need the Pattern, not "use `LAG`" exercises, with only the last Hint naming the technique (§12.7).
- **Repair** (at most 2) also triggers when the Alternative Solution disagrees, or when a Plausible Mistake passes every hidden case. For an uncaught mistake, the model may only **add a Test Case that catches it**, never drop or replace the mistake: a check the model can swap out is one it can quietly dodge.
- The Drafts view shows the schema, the Alternative Solution and the Plausible Mistakes. Editing a draft re-verifies it by the Relational profile.

#### 13.8 Catalogue

- `problemSets` gains `sql` (Relational). Problems gain `schema` (in place of `signature`), `alternativeSolution` and `plausibleMistakes`, each left out when empty, so export reproduces existing entries byte for byte. `comparison` is `Unordered` or `Exact`.
- `CatalogueTests` runs every SQL Problem through the Relational checks. Without LocalDB those tests are reported as **skipped** with a reason, never passed.

#### 13.9 The SQL Problem Set

Patterns, in teaching order:

| # | Pattern | Covers |
| --- | --- | --- |
| 1 | Filtering and NULL logic | `WHERE`, three-valued logic, `IS NULL`, `CASE`, `COALESCE` |
| 2 | Joins | inner, left and self joins; join conditions vs `WHERE` |
| 3 | Semi- and anti-joins | `EXISTS`, `NOT EXISTS`, `LEFT JOIN … IS NULL`, the `NOT IN` and NULL trap |
| 4 | Aggregation | `GROUP BY`, `HAVING`, `COUNT(DISTINCT …)`, conditional aggregation |
| 5 | Subqueries | scalar, correlated, derived tables, CTEs |
| 6 | Set operations | `UNION` vs `UNION ALL`, `INTERSECT`, `EXCEPT` |
| 7 | Strings and dates | `STRING_AGG`, `LIKE`, `DATEADD`/`DATEDIFF`, date bucketing |
| 8 | Ranking and top-N per group | `ROW_NUMBER`, `RANK`, `DENSE_RANK`, ties |
| 9 | Window aggregates | running totals, moving averages, `LAG`/`LEAD`, frames |
| 10 | Gaps and islands | consecutive runs, streaks, sessions |
| 11 | Recursive CTEs | hierarchies, generating date series |
| 12 | Pivoting | conditional aggregation as a pivot, `PIVOT`/`UNPIVOT` |

**Seed content.** LeetCode's Top SQL 50 study plan is the syllabus for Patterns 1–7, not the source text (ADR 0005), as the PYnative exercises were for LINQ (§12.12 item 8). Patterns 8–12 cover what that list mostly leaves out and what separates Medium and Hard SQL interviews. The initial target is 2 hand-written Problems per Pattern (one Easy, one Medium), each an original scenario carrying the `SimilarLeetCodeUrl` of the idea it is modelled on, where there is one. Generation fills in the rest, to 3–5 per Pattern. Top SQL 50's DML Problems are rewritten as queries ("return the rows to keep").

#### 13.10 Not included

- DML Problems judged by a table's state afterwards, procedures, functions and transactions. These could be added later as a separate answer shape.
- Performance: indexes, sargability, query plans. Relational can't test speed (ADR 0010).
- Engines other than SQL Server, and running without LocalDB.
- Showing Plausible Mistakes to the user, or diagnosing a failed Submit by them (`docs/future-features.md`).

#### 13.11 Building it

In vertical slices, as in §12.11:

1. **Thinnest SQL**:
   - the Relational profile, the LocalDB judge and its lifecycle, the one-query check and error markers (§13.2–13.3)
   - the schema and Test Case format and the result-set comparison (§13.4–13.5)
   - the schema panel and result-set diff (§13.6)
   - the Catalogue format (§13.8)
   - Patterns 1–4 with their 8 seed Problems

   **Done when** the SQL section can be turned on and introduces Pattern 1; a `DELETE` is refused with a marker; a wrong answer shows the row diff; every seed Problem's Alternative Solution agrees and every Plausible Mistake fails a hidden case; and the Algorithms and LINQ plans, their tests and the exported Catalogue are unchanged.
   It can be split if needed: first the judge alone, proven by runner tests, then the UI and the seed Problems.
2. **The rest of the syllabus**: Patterns 5–12 and their 16 seed Problems, with any judge gaps they expose, such as a clear message when `MAXRECURSION` is hit.
   **Done when** every seed Problem passes `CatalogueTests`.
3. **Generation** (§13.7). It comes last because the draft schema follows the format.
   **Done when** a SQL Problem is generated, verified (including a repair that adds a case to catch a mistake), accepted, offered in the SQL section of the Daily Plan and exported.

#### 13.12 Decisions

1. **Interview SQL, written in T-SQL**, named SQL. The dialect for its own sake is out of scope.
2. **SQL Server LocalDB** runs the queries. Without it, the SQL Problem Set can't be turned on, and its tests are skipped.
3. **Each Problem declares its own tables**, and a Test Case is the rows in them. There is no shared sample database.
4. **Top SQL 50 is a syllabus**, extended with Patterns 8–12, and `SimilarLeetCodeUrl` is kept for SQL.
5. **An answer is one `SELECT`**, optionally led by CTEs. DML Problems are rewritten as queries.
6. **A third Verification Profile, Relational**: an Alternative Solution and Plausible Mistakes (ADR 0010).
7. **Rows compare as a multiset** unless the Problem is ordered. Column names are required, case-insensitively, and column order is ignored.
8. **The default case-insensitive collation**, not a hostile one.
9. **One scratch database per Run or Submit**, with each Test Case rolled back, in the app's process, on a dedicated `LeetCoach` LocalDB instance.
10. **ScriptDom checks the answer before it runs**: parse errors and non-queries (`LC0201`) are compile errors.
11. **Strict Test Case data**: every table and column given, constraints enforced, and a restricted set of column types (no `char`/`nchar`).
12. **Repair may only add a Test Case** to catch an uncaught Plausible Mistake, never drop or replace it.
13. **Plausible Mistakes are never shown** to the user for now.

#### 13.13 Decisions made while building slice 1

These came up while building the SQL judge, the Relational profile and the first four SQL Patterns. They are reflected in the sections above. All were confirmed by the author.

1. **"Ordered" is the Problem's existing `Comparison`**, `Unordered` (a multiset) or `Exact` (in order), rather than a new field. The Catalogue writes `comparison` as it does for every Problem.
2. **A SQL Problem stores a fixed placeholder signature** (`ProblemSignature.SqlQuery`), so `Signature` stays required for the C# Problem Sets. The Catalogue writes `schema` in its place, and an entry with both is refused.
3. **The schema is read by Core's own strict parser**, as Provided Types are (§12.14 item 2), and the judge runs `CREATE TABLE` statements rebuilt from what was parsed, never the text itself. `CHECK`, `DEFAULT`, `IDENTITY`, `COLLATE`, schema-qualified names and foreign keys that form a cycle through other tables are refused; a table may refer to itself.
4. **Test Case values must fit their columns.** SQL Server would otherwise round extra decimal places, refuse or truncate long text, and turn `varchar` characters outside Latin-1 into `?` without a word, leaving an expected output that doesn't match the data. A table holds at most 1,000 rows in a case.
5. **Rows are loaded by bulk copy with constraints checked**, parents before children. A case that breaks a key is invalid test data, which verification reports, and a custom input that does is Invalid Input.
6. **Every result column needs its own name.** An unnamed computed column, or two columns with one name, fails the case with a message to name them with `AS`, since the comparison matches columns by name.
7. **Numbers compare to 12 significant digits, and dates by the moment they name**, so `AVG` over `float` or a `date` cast to `datetime2` isn't failed on how the value is written.
8. **A result stops at 5,000 rows** (or two million characters) and fails as a wrong answer that suggests a missing join condition; the Time Limit cancels the query on the server.
9. **The SQL judge shares the C# judge's gate**, and the app's `ICodeRunner` sends each request to one or the other by whether it has a schema.
10. **The query check refuses `GO`, `SELECT … INTO` and variable assignment** as well as other statements, all as `LC0201`. Parse errors keep SQL Server's numbers (`SQL46010`); errors raised while running show SQL Server's message number (`Msg 8134`) and line.
11. **A Plausible Mistake must run.** One that fails to parse or is refused doesn't count as caught: it has to return wrong rows, or raise an error, on a hidden case.
12. **Leftover databases are dropped the first time the server is used in a session**, not at startup, so LocalDB isn't started for someone who doesn't practise SQL. `SqlJudge:ConnectionString` can name another SQL Server, and the tests use their own instance, `LeetCoachTests`, except the server-restart test, which stops its own, `LeetCoachTestsRestart`, under a cross-process lock.
13. **Generation is refused for SQL Patterns until slice 3**, with an explanation, as it was for LINQ before its slice 4 (§12.13 item 3).
14. **A query that returns no rows is told which rows are missing**, not that its columns are wrong: an empty result carries no column names, so only the count can be compared.

#### 13.14 Decisions made while building slice 2

These came up while writing Patterns 5–12 and probing the judge with the T-SQL they need (about 125 queries). All were confirmed by the author.

1. **The judge pins its session settings**: `us_english`, `DATEFIRST 7`, `DATEFORMAT mdy` and the ANSI options, rather than inheriting the login's, which follow how SQL Server was installed. `DATENAME`, `DATEPART(weekday)` and ambiguous date strings then mean the same on every machine, and an answer can't change them, since `SET` isn't a query.
2. **A runtime error is marked where the mistake is, or not at all.** SQL Server reports the line a statement starts on, which for a one-statement answer is always line 1. An unknown or ambiguous name (`Msg 207`, `208`, `209`, `4104`, …) is marked on the line where that name appears. Any other error keeps a line only when the query is a single line.
3. **`OPENROWSET`, `OPENDATASOURCE`, `OPENQUERY` and `OPENXML` are refused** as `LC0201`. They reach files and other servers, and an answer has no business there. ADR 0006 still holds. **A top-level `FOR XML`/`FOR JSON` is refused too**, because it turns the rows into one text value. Inside a subquery it is allowed, for example to concatenate strings.
4. **Errors the later Patterns run into come with advice**: exhausted recursion (`Msg 530`) names `OPTION (MAXRECURSION n)`, an overlong `STRING_AGG` (`Msg 9829`) names `nvarchar(max)`, and divide by zero names `NULLIF`. `MAXRECURSION` stays at 100 (§13.3), so a long date series needs the hint, and the Recursive CTEs Pattern tests that.
5. **`money` and `smallmoney` results compare as numbers.** `hierarchyid`, `geometry` and `geography` results are a runtime error that asks for the value as text, not a judge failure.
6. **A misspelt first keyword is reported as a typo** (`SELEC 1` would otherwise call a procedure named `SELEC`). When the first statement is refused, the statements after it get no further markers.
7. **Leftover scratch databases are dropped only when they are more than 10 minutes old and unused.** Another process can share the instance, such as a test run beside the app, or a second copy of the app.

#### 13.15 Decisions made while building slice 3

These came up while building SQL generation: the Relational prompt and draft schema, the repair rule and the Drafts view. They are reflected in the sections above. All were confirmed by the author.

1. **An uncaught Plausible Mistake is pinned for the rest of the generation.** Once verification finds a mistake that passes every hidden case, every later draft must contain the same query (ignoring whitespace, letter case and semicolons). A draft that drops or rewrites it is sent back with that error before it is verified, and costs a repair like any other. The model may change anything else, including other cases, as long as a hidden case then catches the mistake.
2. **A mistake that only fails on a name the schema doesn't have isn't caught** (`Msg 207`, `208`, `209`, `4104`). It can't run against these tables, so counting it would let a repair "catch" a pinned mistake by renaming the column it reads. This applies to the Catalogue too, and every seed Problem still passes.
3. **SQL generation needs SQL Server, as SQL practice does.** Without LocalDB, generation for a SQL Pattern is refused with the reason before Claude is asked, since the draft couldn't be verified (§13.1).
4. **A SQL draft's comparison is `Unordered` unless it says `Exact`**, so a reply that asks for a checker is read as a multiset rather than costing a repair. Its Expected Time is accepted between 2 and 60 minutes, as LINQ's is; anything else falls back to the Problem Set's default.
5. **Editing a SQL draft can change its Alternative Solution and Plausible Mistakes**, which re-runs verification. Its schema stays as generated, as a signature does, since every Test Case's rows follow it.
6. **The reviewer may drop or replace a Plausible Mistake** in the Drafts view. The pinning in item 1 guards against the model, not the reviewer, who still needs 2–4 mistakes that a hidden case catches.
