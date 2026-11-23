# LeetCoach: code smells (habit-hooks)

`checks.sh` already ran habit-hooks on this branch: its summary is at the end of
`round-<N>/checks.md`. Don't re-report what it reports. Review what it can't see:
whether the smells were fixed or only hidden.

The builder commits smell fixes separately, as `Fix code smells habit-hooks
reported`. In that commit, and anywhere else the diff shrinks a method, its
parameters or its nesting, ask for changes when the fix games the measure:

- a method split into helpers with no meaning of their own (`Part1`,
  `HandleRest`, one caller each, passing the same long state along);
- conditions merged with `&&`/`||` or folded into nested ternaries just to cut
  the branch count;
- parameters bundled into a type named after the method (`FooArgs`,
  `FooOptions`) instead of a domain concept from CONTEXT.md;
- behaviour changed in the name of a smell fix, or a test weakened to keep up.

Also ask for changes for any new `[SuppressMessage]`, `#pragma warning disable`
or `NoWarn` entry, and for anything that changes habit-hooks' configuration
(`.habit-hooks/`, `.jscpd.json`, `.editorconfig`, `*.globalconfig`). If
build.md has a `## Code smells` section explaining a smell left unfixed, judge
whether the reason holds and say so.
