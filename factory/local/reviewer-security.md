# LeetCoach: hot spots

LeetCoach is single-user and localhost-only, with no accounts and no HTTP API
(ADR 0002): Razor components call Core services directly. The risks are where
untrusted text meets the machine:

- **Bound to localhost**: nothing may make the app listen beyond localhost or add
  an endpoint; it would expose the judge, which runs arbitrary code. For the
  access control check, that means no new endpoints at all.
- **The judge** (`Judging/`, `LeetCoach.Harness`) runs the user's and Claude's code.
  It is not a sandbox (ADR 0006), but it must keep what it has: the Windows Job
  Object limits, the nonce prefix on every result line (`Harness/Protocol.cs`) so a
  solution's output can't forge a verdict, and loading from memory.
- **The SQL judge** (`Judging/Sql`): queries are checked by ScriptDom
  (`SqlQueryChecker`) before they run, schemas are rebuilt from Core's own parser
  (`SqlSchema`) with quoted names, and each case runs in a rolled-back
  transaction in a scratch database. String-built SQL is the thing to look for.
- **Generated content** (Claude drafts, `Core/Generation`) is untrusted: it is shown
  in the UI and run by the judge. Markdown goes through `MarkdownRenderer`
  (Markdig with `DisableHtml()`); any other `MarkupString` or raw HTML is a finding.
- **Secrets**: `Anthropic:ApiKey` comes from user secrets or `ANTHROPIC_API_KEY`
  and must never be logged, shown, exported or committed.
- **Files**: Catalogue import/export and run directories (`RunDirectory`) must not
  take paths from content.
