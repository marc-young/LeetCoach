# LeetCoach v1 Specification

LeetCoach is a coding-interview practice planner with a built-in workspace. It schedules practice by **Pattern** using a spaced-repetition algorithm (FSRS), serves **original** Problems to solve in C# in a LeetCode-style editor, and feeds each Attempt's Outcome back into the schedule.

Terms in this document are defined in [`CONTEXT.md`](../CONTEXT.md). Architectural decisions and their reasons are in [`docs/adr/`](adr/).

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

Accounts and authentication, hosting and deployment, a container sandbox, languages other than C#, IntelliSense, live LLM hints, a weekly coaching summary, fitting FSRS parameters, LeetCode sync, reminders and notifications, and Problem Sets other than data structures and algorithms (planned for v2, see §12).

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
| Code execution | Roslyn compile plus a child process with limits; **not a sandbox** | [0006](adr/0006-local-code-runner-is-not-a-sandbox.md), [0007](adr/0007-solutions-run-unoptimised-from-memory.md) |
| LLM | Claude via the official Anthropic C# SDK, behind `IProblemGenerator` | — |

### Solution layout

```
LeetCoach.sln
src/
  LeetCoach.Core/              domain model, FSRS scheduler, Daily Plan, Outcome rules
                               no references to EF Core, ASP.NET, Roslyn or the LLM
  LeetCoach.Harness/           the judge's child process: loads a compiled solution from bytes, runs cases,
                               provides ListNode/TreeNode; framework assemblies only
  LeetCoach.Infrastructure/    EF Core + SQLite, ICodeRunner (Roslyn + child process),
                               IProblemGenerator (Claude), Catalogue import/export
  LeetCoach.Web/               Blazor Web App (Interactive Server), MudBlazor, BlazorMonaco
tests/
  LeetCoach.Core.Tests/        xUnit: FSRS reference vectors, scheduling scenarios, Daily Plan
  LeetCoach.Infrastructure.Tests/  added when the runner and generation pipeline land
data/
  catalogue.json               seed Catalogue (version-controlled)
```

`Core` defines the interfaces it needs (`IAttemptRepository`, `ICodeRunner`, `IProblemGenerator`, `IClock`), and `Infrastructure` implements them.

## 4. Domain model

Persisted entities. Scheduling state is **not** among them (see §5.5).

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
- The code is auto-saved to `Attempt.CurrentCode`, debounced to about 2 seconds, and each save updates `LastActivityAt`.
- Compile errors appear as inline Monaco markers after a Run or Submit, and also as a list.

### 6.3 Comparing answers

Each Problem chooses one comparison mode:
- `Exact`: structural JSON equality.
- `Unordered`: a top-level list in any order.
- `UnorderedDeep`: inner lists sorted and the outer list in any order, e.g. for combination sums.
- `Tolerance`: `double` values within 1e-5.
- `Checker`: for Problems where several answers are valid. The Problem supplies `CheckerCode`, a static `bool Check(input…, expected, actual)`.

### 6.4 Run and Submit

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
Task<RunResult> RunAsync(Problem problem, string userCode, IReadOnlyList<TestCaseInput> cases,
                         RunMode mode, CancellationToken ct);
```

`RunMode` is either `Run` (keep going through every case) or `Submit` (stop at the first failure).

### 7.2 Local implementation (v1)

1. **Compile** in-process with Roslyn: the user's code, the Problem's input generators and `CheckerCode` if there is one, into one library that references the harness (`ListNode`, `TreeNode`). It is compiled unoptimised so runtime errors report exact lines (ADR 0007). Diagnostics keep the user's own line numbers.
2. **Execute** it in a child process: `dotnet exec --runtimeconfig <run>.json LeetCoach.Harness.dll solution.bin solution.pdb`. The harness loads the solution from bytes, never from a `.dll` on disk (ADR 0007).
   - Pass Test Cases on stdin and read results from stdout as JSON lines.
   - Cap memory with the runtime config's `System.GC.HeapHardLimit` (default 256 MB). On Windows a job object also forbids starting other processes, caps the process at 1 GB and kills it with the job.
   - Enforce each case's `TimeLimitMs` inside the harness, and also apply a wall-clock limit to the whole process, then kill the process tree if it is exceeded.
3. **Stack overflows** take down the child process. Report them as a runtime error on the case that was running.
4. Per ADR 0006, this is **not a security boundary**. Hosting needs a container-based `ICodeRunner` first.

### 7.3 Time Limits

- `TimeLimitMs` is 10× the Reference Solution's slowest case, with a minimum of 2000 ms. It is measured when a Problem is verified (§8.2).
- Every Problem has at least one `IsLarge` Test Case. These are hidden and sized so that the intended complexity passes and brute force exceeds the limit.

## 8. Problem generation

### 8.1 Request

`IProblemGenerator.GenerateAsync(Pattern, Difficulty, string? description, IReadOnlyList<string> recentRejectionReasons)`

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

## 10. Milestones

Build in vertical slices, each usable before the next starts.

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

These came up while building the planner. They are reflected in the sections above, and are listed here for the author to confirm.

1. **A Failed review is due the next day** (§5.3). Pure FSRS gives a lapse of a well-learned Pattern an interval of several days. A one-day relearning step, the daily-granularity form of FSRS's relearning steps, keeps "a Failed Attempt makes the Pattern due tomorrow" true for every Pattern.
2. **Days are local calendar days** (§5.3), so practising late one evening and early the next morning counts as a day apart. py-fsrs counts 24-hour periods instead.
3. **The Daily Plan is fixed at the start of the day** (§5.6). Otherwise finishing a Review would push its due date out and drop it from the list mid-day.
4. **Unstarted Patterns without Problems are skipped** for introduction (§5.6), until generation (slice 3) can fill them.
5. **An Attempt awaiting its Outcome is not yet evidence** for any schedule. It counts once the user chooses an Outcome.
6. **Only an Attempt targeting a plan item's Pattern completes that item** (§5.6). Weaker evidence from another Pattern's Attempt updates the schedule but doesn't tick the item off.
7. **A Catalogue slug that was merged away** links its Problems to the Pattern it was merged into, and a Catalogue Pattern whose name matches one the user added by hand reuses the user's Pattern.

### Decisions made while building slice 3

These came up while building generation. They are reflected in the sections above, and are listed here for the author to confirm.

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

These settle the questions that were left open when pausing was planned for v2 (§6.7). They are listed here for the author to confirm.

1. **Pauses are stored as intervals on the Attempt** (`Pauses`, a JSON column), not as a running total. They are part of the Attempt under ADR 0004, and intervals keep the record auditable: time spent, paused time and every pause can all be derived from them. An unreadable value reads as no pauses, so one bad row can't stop Attempts loading.
2. **A pause doesn't stop the 24-hour abandonment clock.** Pausing and resuming count as activity, but a pause that lasts 24 hours abandons the Attempt as Failed, ending it when the pause began. That makes 24 hours the longest pause, and it guarantees the lock can't outlive a forgotten pause. Trying to resume after that closes the Attempt instead and says why.
3. **The lock covers every page in every tab**, dialogs included. It is read from the database, so it holds after a reload or a restart, and an in-process broadcast tells open tabs to look again straight away. The app stays rendered under the lock, hidden and inert, so Resume brings back the editor's undo history and the last results.
4. **Pauses don't cap the Outcome.** The Outcome is self-reported anyway, and the lock hides the Problem in the app, though not elsewhere. The Outcome dialog shows the time spent against the Expected Time and how many times the user paused, so the choice between Struggled and Clean is an informed one.
5. **Only one Attempt can be paused at a time**, since the lock leaves nothing else to pause. If two tabs race, the Attempt paused first holds the lock.
6. **Pausing is offered only once an Attempt has started**: before the first action there is no clock to stop. Run and Submit are refused while paused, and the latest edits are saved before the pause takes effect.

### Decisions made while building Practice Difficulties

These came up while adding the choice of difficulties the plan offers (§5.6). They are listed here for the author to confirm.

1. **A set, not a minimum or a range.** Easy, Medium and Hard are chosen independently (e.g. Easy and Hard only). At least one must be chosen; saving none is refused.
2. **The difficulty preferences still apply within the set.** With Medium and Hard chosen, a new Pattern is introduced with Medium; with Easy and Hard, a Review gets Easy. A Problem generated from the Daily Plan or a Pattern's page defaults to that same difficulty, so the plan can offer it, and the generate dialog warns when the chosen difficulty isn't practised.
3. **Filtering never changes schedules.** A due Review whose Pattern has nothing at the Practice Difficulties stays in the plan, with no Problem and the offer to generate one, rather than being dropped. Dropping it would hide a due Review just because of a display preference.
4. **An item already worked on today stays**, even if its Problem's difficulty is no longer practised.
5. **Items hand over a contested Problem.** Fewer difficulties make it likelier that a Problem linked to two Patterns is the only one one of them can use; choosing in plan order would leave that item empty, so the other item takes its next choice instead.
6. **Stored as flags in one integer column.** A stored value outside the known levels keeps the levels it does name, and one naming none means every difficulty, so a hand-edited database can't empty the plan or crash it. Settings saved before this existed practise every difficulty.
7. **Settings show what a choice leaves out**: the Problem count at each difficulty, and which Patterns would have nothing to offer.

## 12. Planned for v2

### Problem Sets

v1 is entirely about data structures and algorithms. v2 adds **Problem Sets**: separate collections of Patterns and Problems, each testing a different kind of knowledge. The first example is a **LINQ** Problem Set that tests C# language and library features (e.g. `GroupBy`, `Join`, `SelectMany`, `Aggregate`, deferred execution) rather than algorithmic techniques.

Questions to settle when v2 is designed:

- **Language**: a Pattern is currently defined as a problem-solving technique. LINQ "Patterns" would be language skills, so either the definition widens or the Problem Set gets its own term.
- **Planning**: does the Daily Plan mix Problem Sets, or does the user choose which ones are active, with a share of the day's Problems for each?
- **Workspace fit**: LINQ problems may call for more than a single `Solution` method, e.g. provided record types or seed collections. They may also need new comparison modes, or rules about *how* the answer is written (e.g. "must use query syntax", "no loops").
- **Generation**: prompts and the verification rules become specific to each Problem Set.

Pausing an Attempt was planned here and has been built ahead of v2; see §6.7, with its decisions in §11.
