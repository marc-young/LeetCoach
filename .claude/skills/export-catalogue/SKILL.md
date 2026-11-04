---
name: export-catalogue
description: Export the app database's Accepted Problems to data/catalogue.json, check the diff for lost file edits, then run CatalogueTests.
disable-model-invocation: true
---

# Export the Catalogue and run CatalogueTests

The export rebuilds `data/catalogue.json` from the app database (`%LOCALAPPDATA%\LeetCoach\leetcoach.db`). Startup import only inserts missing slugs and never updates existing rows, so **edits made directly to the JSON live only in the file**. Exporting them over the top silently reverts them. The backup and diff review below are what guard against that.

## Steps

1. **Back up** the current file to the session scratchpad: `cp data/catalogue.json <scratchpad>/catalogue.before-export.json`. Done when the copy exists.

2. **Export** from the repository root:

   ```sh
   dotnet run .claude/skills/export-catalogue/export.cs
   ```

   [`export.cs`](export.cs) is a file-based app that calls `CatalogueExporter` against a read-only connection to the app database. It is safe to run while the app is running. Done when it prints `Exported N problems (M new) and P patterns`.

3. **Review the diff** between the backup and the new file: `git diff --no-index <backup> data/catalogue.json`. Sort every hunk into one of two groups:
   - **From the database**: new Problems or Patterns, or in-app edits (from Drafts or the workspace) reaching the file. These are what an export is for.
   - **Reverted file edits**: the hunk takes the file back to an older version of content someone hand-edited in the JSON. Typical examples are removed sequence objects (`items`/`maxPasses`), dropped description sentences, or a Plain Solution or Reference Solution going back to an earlier version. `git diff data/catalogue.json` against HEAD helps tell them apart: uncommitted edits the export removed are file edits.

   Done when every hunk is in a group. If any hunk is a reverted file edit, stop and ask the user which version to keep for those Problems: the file's (restore the backup, or splice back just those hunks) or the database's. Report the counts from step 2 either way.

4. **Run CatalogueTests** in the background, since every Catalogue Problem goes through the real judge and the run takes more than 10 minutes:

   ```sh
   dotnet test --project tests/LeetCoach.Infrastructure.Tests --filter-class "*CatalogueTests"
   ```

   Leave the output unpiped so progress shows in the task's output file. Done when the run finishes. Then report the totals and, for each failure, the Problem slug and the reason the verifier gave.
