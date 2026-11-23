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
