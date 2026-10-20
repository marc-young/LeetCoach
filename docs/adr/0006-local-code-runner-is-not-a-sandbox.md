# The local code runner is not a security sandbox

Solutions are compiled with Roslyn in the server process and executed in a short-lived child process with a time limit, a memory cap and a kill switch, behind `ICodeRunner`. This protects the app from the user's own infinite loops and crashes, but it does **not** isolate untrusted code: a solution can still reach the file system and network with the user's permissions. That is acceptable while the only code run is the local user's own. Before LeetCoach is hosted for other people, `ICodeRunner` must get an isolated implementation (e.g. a locked-down container per run with no network); hosting the current runner would be a remote-code-execution hole.

## Considered Options

- **In-process execution**: one infinite loop or stack overflow kills the app.
- **Container per run now**: the right answer for hosting, but needs Docker installed locally for a single-user tool.
- **External judge service (e.g. Judge0)**: adds a dependency and sends code to a third party.
