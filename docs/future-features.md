# Possible future features

Ideas that aren't scheduled yet. Nothing here is committed to; an idea moves into the spec (`spec.md`) once it is designed. Problem Sets are already planned for v2 (spec §12) and aren't repeated here. Pausing an Attempt, once planned there too, is built (spec §6.7).

## Hidden Patterns

An option to hide a Problem's Patterns while practising, so the user has to recognise the technique for themselves, as in a real interview.

- While an Attempt is open, the workspace doesn't show the Problem's Patterns, and the Daily Plan shows a due Review as "a Problem" rather than by its Target Pattern.
- The Patterns are revealed when the Attempt ends, or earlier if the user asks. Revealing them early could count like a Hint, capping the Outcome at Hinted.
- Optionally, the user names the Pattern they think applies before revealing it. That makes Clean ("recognised the Pattern quickly") something LeetCoach can check, rather than only self-reported, and a wrong guess is useful evidence about which Patterns get confused with each other.
- Hints would need care: the first Hint often names the technique.

Questions to settle: whether this is a global setting or per Attempt; whether hiding should apply only to Reviews, since a newly introduced Pattern has to be named to be taught; and how the Daily Plan avoids giving the Pattern away through the Problem's title.

## Diagnosing Plausible Mistakes

For the SQL Problem Set (ADR 0010): when a Submit fails and the user's results match one of the Problem's Plausible Mistakes on every Test Case, say which mistake it looks like ("this looks like `RANK` where ties shouldn't skip"). The mistakes could also be listed beside the Reference Solution once an Attempt ends.

Questions to settle: whether a diagnosis counts like a Hint and caps the Outcome at Hinted; whether matching on the visible cases only is enough evidence during a Run; and how to word a diagnosis so it points at the bug without giving away the fix.

## Other ideas

From the spec's "Not in v1" list (§2):

- Accounts and authentication, then hosting and deployment.
- A container sandbox for running code.
- Languages other than C#.
- IntelliSense in the editor.
- Live LLM hints, beyond the pre-written ones.
- A weekly coaching summary.
- Fitting FSRS parameters to the user's own Attempts.
- LeetCode sync.
- Reminders and notifications.
