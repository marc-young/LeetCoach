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
the files the spec touches, don't force it: the build is BLOCKED, as for any
check you can't pass without silencing it. Name the smell and why under
`## Blocked`.

habit-hooks' configuration is `.habit-hooks/`, `.jscpd.json`, any
`.editorconfig` and `*.globalconfig`. `checks.sh` fails a branch that changes
it, and suppressions don't hide a coached rule. Only the user snoozes a smell.

# LeetCoach: Catalogue tests in fast mode

Fast mode skips six Catalogue-wide tests, nearly all of the full suite's 25
minutes. Don't run the full suite yourself: a wait that long trips the agent's
600-second no-progress watchdog and stalls your session.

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
Record the filtered runs in build.md with the rest of your validation.
