# LeetCoach

A practice planner and workspace for coding-interview preparation: it decides what to study next, schedules spaced-repetition practice, tracks which patterns are weak, and is where solutions are written and tested.

## Language

**Pattern**:
The recognisable idea a Problem Set schedules: in Algorithms a problem-solving technique (e.g. sliding window, two pointers, topological sort), in LINQ a choice of operators (e.g. a left join), in SQL a query technique (e.g. an anti-join, top-N per group). Patterns are what LeetCoach schedules and measures mastery of. Each belongs to one Problem Set.
_Avoid_: Topic, tag, category (LeetCode's "topics" are data structures, not techniques)

**Problem Set**:
A separate collection of Patterns and Problems testing one kind of knowledge, with its own teaching order, its own section of the Daily Plan and its own Verification Profile. **Algorithms** is everything in v1; **LINQ** tests C#'s query operators (spec §12); **SQL** is planned and tests interview-style queries written in T-SQL. A Problem's Patterns are all in one Problem Set.
_Avoid_: Track, course, module, deck

**Problem**:
An original coding challenge with a statement, a function signature, Test Cases and a Reference Solution, linked to one or more Patterns. It may cite a similar LeetCode problem, but never copies its text. Problems are the evidence for a Pattern's mastery, not the unit of scheduling.
_Avoid_: Question, exercise, challenge

**Test Case**:
One input to a Problem's function together with its expected output. **Visible** Test Cases appear in the statement and are used by Run; **hidden** ones are used only by Submit.
_Avoid_: Example, check, assertion

**Hint**:
One of a Problem's two or three pre-written nudges, each more specific than the last. Revealing any Hint makes the Attempt's Outcome at best Hinted.
_Avoid_: Tip, clue

**Run**:
Checking the current code against the visible Test Cases and any custom input. Does not end the Attempt.
_Avoid_: Test, execute

**Submit**:
Checking the current code against all Test Cases. A passing Submit ends the Attempt.
_Avoid_: Run all, judge

**Reference Solution**:
A known-correct solution stored with a Problem, used to verify that the Problem's Test Cases are correct. Revealing it during an Attempt ends that Attempt as Failed.
_Avoid_: Answer, model solution

**Brute Force**:
An obviously correct but deliberately slow solution stored with a Problem. Verification checks that it agrees with every small Test Case and exceeds the Time Limit on a large one, which cross-checks the expected outputs and proves the large cases need the intended technique. Never shown while practising.
_Avoid_: Naive solution, slow solution

**Verification Profile**:
The rules a Problem Set's Problems are verified by. **Algorithmic** requires large Test Cases and a Brute Force; **Fluency** requires Answer Rules and a Plain Solution instead (ADR 0008); **Relational** requires an Alternative Solution and Plausible Mistakes (ADR 0010).
_Avoid_: Mode, validation type

**Plain Solution**:
In a Fluency Problem Set, an obviously correct solution that ignores the Answer Rules, usually written with loops. Verification checks that it passes every Test Case and breaks at least one Answer Rule. Never shown while practising.
_Avoid_: Loop solution, Brute Force (that one must be slow)

**Alternative Solution**:
In a Relational Problem Set, a second correct query written by a different method from the Reference Solution. Verification checks that it agrees with every Test Case. Never shown while practising.
_Avoid_: Second solution, Plain Solution (that one breaks an Answer Rule)

**Plausible Mistake**:
In a Relational Problem Set, a realistic wrong query stored with a Problem (e.g. an inner join where an outer one is needed). Verification checks that each one fails at least one hidden Test Case, proving the cases catch the bugs the Pattern is about. Never shown while practising.
_Avoid_: Wrong answer, decoy, mutant

**Answer Rule**:
A constraint on how a Fluency Problem's answer is written (e.g. no loops, a single expression, query syntax), checked from the code before any Test Case runs and reported like a compile error.
_Avoid_: Style rule, restriction, lint

**Provided Type**:
A record declared by a Problem and compiled alongside the user's code, so the signature can use domain data such as `Employee`.
_Avoid_: Model, helper class

**Sequence object**:
In a Test Case, the value of an `IEnumerable<T>` parameter written as an object (`items` or an endless `cycle`, with `maxPasses`, `maxRead` and `deferred` limits) rather than an array. The solution receives a sequence that records how it was consumed, so a case can check laziness and single enumeration, not only the answer.
_Avoid_: Stream, tracked list, probe (that's the harness's internal name)

**Sequence Misuse**:
The verdict for a Test Case whose sequence object's limits the solution broke: enumerated too often, read too far, or read before its result was enumerated. It fails the case even when the answer is right.
_Avoid_: Wrong Answer, laziness error

**Draft Problem**:
A generated Problem whose Reference Solution has passed all its Test Cases but that hasn't been accepted by hand yet. Never offered for a Review.
_Avoid_: Pending problem, candidate

**Time Limit**:
The per-Problem maximum run time for a Test Case, derived from the Reference Solution's run time with a generous margin. Exceeding it fails the Test Case.
_Avoid_: Timeout

**Expected Time**:
Roughly how long a Problem should take to solve, about what an interview would allow. Shown as a guide only: it never changes an Attempt's Outcome or the schedule.
_Avoid_: Time Limit (that's per Test Case run time), target time, par

**Catalogue**:
The curated set of Problems, drafted by the LLM, verified against their Reference Solutions and reviewed by hand, from which LeetCoach suggests unseen Problems.
_Avoid_: Problem bank, question list

**Target Pattern**:
The Pattern a Problem was chosen to practise. An Attempt counts as a full Review only for its Target Pattern, and as weaker evidence for the Problem's other Patterns.
_Avoid_: Primary pattern, main pattern

**Attempt**:
One effort at a Problem in the workspace, from the first action on it (an edit, a Run or a Hint; merely opening a Problem doesn't count) until a passing Submit, giving up, revealing the Reference Solution, or 24 hours without activity (the last three end as Failed). Records its Outcome, time spent (not counting Pauses) and optional notes. Every Attempt updates its Patterns' schedules, whether or not a Review was due.
_Avoid_: Submission, solve, session

**Pause**:
A stretch of an open Attempt during which its clock is stopped and the whole app is locked, with the Problem hidden, until the user resumes. Paused time isn't time spent. A Pause doesn't stop the 24 hours without activity that abandon an Attempt.
_Avoid_: Break, suspend, hold

**Outcome**:
How an Attempt went: **Failed** (couldn't solve it, or read the solution), **Hinted** (solved with hints), **Struggled** (solved unaided but slowly or with false starts), or **Clean** (recognised the Pattern quickly and solved it). Failing tests decide Failed; if they pass, the user picks among the rest.
_Avoid_: Grade, rating, score

**Review**:
A scheduled occasion to practise a Pattern again, satisfied by an Attempt at a Problem linked to that Pattern.
_Avoid_: Card, repetition, reminder

## Planning

**Daily Plan**:
The day's set number of Problems: due Reviews first, with any remaining slots introducing a new Pattern in the Catalogue's teaching order.
_Avoid_: Queue, session, agenda

**Practice Difficulties**:
The difficulty levels (Easy, Medium, Hard; at least one) that the Daily Plan offers Problems at. They decide only which Problems are offered, never when a Pattern is due.
_Avoid_: Difficulty filter, level

**Unstarted Pattern**:
A Pattern with no Attempts yet. Never counted as weak.
_Avoid_: New card, locked pattern

**Weak Pattern**:
A started Pattern ranked low on how long it is likely to be remembered, or flagged because its most recent Attempt was Failed or Hinted.
_Avoid_: Struggling topic, problem area
