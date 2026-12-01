# LeetCoach: code smells (habit-hooks)

`checks.sh` already ran habit-hooks on this branch: its summary is at the end of
`round-<N>/checks.md`. Don't re-report what it reports. Review what it can't see:
whether the smells were fixed or only hidden.

The builder commits smell fixes separately, as `Fix code smells habit-hooks
reported`: start there when you check for fixes that game the measure. In
LeetCoach, a domain concept is one from CONTEXT.md, and habit-hooks'
configuration (`.habit-hooks/`, `.jscpd.json`, `.editorconfig`,
`*.globalconfig`) counts as a linter's configuration.

## Metrics lines

End review-code.md with these two lines, after your findings. `factory/metrics.sh`
reads them, so keep the format exact:

    SMELL FIXES: <genuine>/<reviewed>
    SUPPRESSIONS: <n>

- <reviewed> is how many smells the `Fix code smells habit-hooks reported` commits
  fix. Count each smell in each file once.
- <genuine> is how many of those remove the cause the smell's guide describes,
  rather than game the measure in one of the ways under "Fixes that game the
  measure". Read each fix
  before you count it.
- Write `SMELL FIXES: 0/0` when the branch has no such commit.
- <n> is the number of new `[SuppressMessage]`, `#pragma warning disable` and
  `NoWarn` entries on the branch.

The first line of the file stays `VERDICT: ...`. The factory reads only that line,
and `metrics.sh` searches the rest of the file.
