# Schedule Patterns, not Problems

Spaced-repetition tools usually schedule individual items, so the obvious design would schedule each Problem. LeetCoach schedules Patterns instead, and Problems are only evidence. Re-solving the same Problem mostly tests memory of that solution, while interviews test recognising a Pattern in an unseen Problem, so a due Review is satisfied by a fresh Problem from the Catalogue. This shapes the data model (scheduling state lives on Patterns) and is costly to reverse.

## Consequences

- A Problem linked to several Patterns gives full credit only to its Target Pattern, and weaker evidence to the others, so one hard solve can't mark several Patterns as mastered.
- The Catalogue is required, not optional: without unseen Problems per Pattern, this design falls back to repetition.
