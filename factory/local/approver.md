# LeetCoach: also ESCALATE when the change

- adds an EF Core migration (`src/LeetCoach.Infrastructure/Persistence/Migrations`):
  it runs against the user's real database at the next startup;
- changes how Attempts become schedules (`Scheduling/`, FSRS, `PatternSchedule`,
  replay) or stores scheduling state (ADR 0003, ADR 0004);
- changes the judge's isolation or protocol: the Job Object, the harness's
  nonce-prefixed JSON, the `tr-TR` culture, `Assembly.Load` from memory, the SQL
  judge's scratch databases and rolled-back transactions (ADR 0006, 0007, 0009, 0010);
- changes the generation prompts or how often Claude is called (`Core/Generation`,
  `GenerationPrompt`, the Claude client): that spends the user's API money;
- edits an existing ADR, a §11 decision in `docs/spec.md`, or `CONTEXT.md`'s terms;
- edits an existing Problem in `data/catalogue.json` (the import never updates an
  existing database row, so the user won't see the change) or adds Problem text
  that may copy LeetCode (ADR 0005);
- changes `Directory.Build.props`, `Directory.Packages.props`, `global.json` or the
  analyzer suppressions.
