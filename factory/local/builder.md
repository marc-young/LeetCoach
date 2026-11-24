# LeetCoach: code smells (habit-hooks)

`factory/checks.sh` runs habit-hooks after the build, and the gate fails a branch
with an enforced code smell. Don't wait for the gate:

1. When the spec's work is done and `dotnet build` passes, run
   `cd <worktree> && bash .habit-hooks/check.sh`. It checks what your branch
   changed since it left `origin/main`, committed or not, in under a minute.
2. For each smell it reports, read that smell's guide in the output and fix the
   cause the guide describes. A fix that only moves the number is a failed fix:
   don't split a method into helpers that have no meaning of their own, merge
   conditions, or rename parameters into a bag. Keep the behaviour the same,
   and keep the tests passing.
3. Commit those fixes separately from the spec's work, as
   `Fix code smells habit-hooks reported`, so a reviewer can tell them apart.
4. Run the script again until it prints `habit-hooks: PASS`. Suggested smells
   (`oversized-file`, `duplicated-code`) don't fail it: fix them only where the
   fix is small and inside code you're already changing.

Editing a file brings back the smells snoozed in it, so touching an old file can
surface smells you didn't write. They're yours to fix in this branch, in the
same separate commit. If fixing one would change behaviour, or reach far beyond
the files the spec touches, don't force it: leave it, and say which smell and
why under `## Code smells` in build.md. The gate will fail and the job escalates
to the user, which is the right outcome.

Never change habit-hooks' configuration to make it pass: `.habit-hooks/`,
`.jscpd.json`, any `.editorconfig` or `*.globalconfig`. Never add a
`[SuppressMessage]`, `#pragma warning disable` or `NoWarn` for a rule it reports.
`checks.sh` fails a branch that changes the configuration, and suppressions don't
hide a coached rule. Only the user snoozes a smell.

# LeetCoach: which checks to run

Run `factory/checks.sh` in fast mode, not the full suite:
`cd <worktree> && FACTORY_CHECKS=fast bash <main checkout>/factory/checks.sh`.
This applies wherever the factory's instructions tell you to run `checks.sh`. It
takes a few minutes and must pass. The gate runs the full suite after you, on
the same commit, and a failure there comes back to you as the next round's work.

The full suite takes about 25 minutes, nearly all of it in six Catalogue-wide
tests (the ones fast mode skips). Running it twice per round, once yourself and
once in the gate, costs 25 minutes and buys nothing. A wait that long also trips
the agent's 600-second no-progress watchdog and stalls your session.

When your branch changes a Catalogue input (any path `catalogue_inputs` in
`checks.sh` lists), also run the per-Problem Catalogue tests your change can
affect, filtered to the Problems it touches:

- SQL parsing or judging (`SqlSchema*`, `Judging/Sql`): run
  `A_sql_problem_passes_relational_verification_unchanged`, filtered to the
  slugs that exercise what you changed.
- A LINQ Problem, or LINQ verification: run
  `A_linq_problem_passes_fluency_verification_unchanged` and
  `Every_culture_naive_variant_of_a_linq_reference_solution_fails_a_test_case`
  for those slugs.

Use `dotnet test --project tests/LeetCoach.Infrastructure.Tests --filter-method "*<test name>*"`.
Don't run `Every_reference_solution_passes_every_test_case_with_headroom` or
`Every_catalogue_problem_verifies_and_reproduces_its_stored_large_case_outputs`
yourself: each one loops over the whole Catalogue, and the gate runs both.

In build.md, record the command you ran and its result, and say that the full
suite is left to the gate.
