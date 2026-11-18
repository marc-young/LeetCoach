# Verification depends on the Problem Set

v1 makes every Problem prove that it measures what it claims to: it has large Test Cases, and a Brute Force that agrees on every small case but exceeds the Time Limit on a large one (spec §7.3, §8.2). The LINQ Problem Set (spec §12) drops both, which looks like a lapse in rigour. It is deliberate.

Most LINQ Problems are linear however they are written. A loop and a `GroupBy` take the same time, so no Brute Force could ever time out, and keeping the rule would make the Problem Set impossible to verify. Dropping verification would be worse: a LINQ Problem that a `foreach` solves teaches nothing about LINQ, and nothing would cross-check the expected outputs.

So each Problem Set has a **Verification Profile**. **Algorithmic** is v1's rules, unchanged. **Fluency** (LINQ) keeps the same two goals with different evidence:

- **Independent cross-check**: a **Plain Solution**, an obviously correct answer usually written with loops, must agree with every Test Case. It does the Brute Force's job of confirming the model's expected values.
- **The Problem measures the skill**: every Fluency Problem has at least one **Answer Rule** (e.g. `NoLoops`), which the Reference Solution must satisfy and the Plain Solution must break. This proves the rules really constrain the answer, as a Brute Force timing out proves the large cases do. Behaviour that matters in LINQ, such as single enumeration, early exit and deferral, is checked by instrumented sequence inputs rather than by time.

A third profile is not expected soon. A new Problem Set picks an existing profile unless its Problems can't meet either. (SQL couldn't, and got a third: see ADR 0010.)

## Consequences

- `CatalogueTests`, `DraftValidator`, `ProblemVerifier` and the generation prompt each branch on the profile. The profile belongs to the Problem Set, not the Problem, so one Problem Set can't hold Problems verified in two ways.
- The Brute Force keeps its meaning (CONTEXT.md: deliberately slow, exceeds the Time Limit), rather than being stretched to cover the Plain Solution. A Fluency Problem has no Brute Force, and an Algorithmic Problem has no Plain Solution.
- Fluency Time Limits are a flat 2000 ms, which only stop runaway code. A LINQ Problem can't test speed; if one ever needs to, it belongs in Algorithms.
- Answer Rules are syntax checks and can be gamed, e.g. by recursion in place of a loop. That is acceptable for a single-user practice tool, where the user gains nothing by fooling it.
