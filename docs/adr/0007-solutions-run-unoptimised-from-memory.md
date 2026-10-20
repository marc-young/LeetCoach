# Solutions run unoptimised, loaded from memory

Two choices in the code runner look like mistakes, but are deliberate.

**Solutions are compiled with `OptimizationLevel.Debug`.** Optimised code can't report which line threw: Roslyn's Release IL merges statements, and JIT-optimised code loses statement boundaries even when `[Debuggable]` is set by hand (both were tried). Exact error lines matter more while practising than raw speed, and the slowdown is a constant factor that can't flip a verdict: Time Limits are measured from the Reference Solution compiled the same way, with a 10x margin (spec §7.3).

**The compiled solution never exists as a `.dll` on disk.** The harness is an ordinary executable in LeetCoach's build output (`dotnet exec LeetCoach.Harness.dll`), and it loads the solution with `Assembly.Load(bytes, pdb)`. Windows Smart App Control (and other application-control policies) refused to load the freshly written, unsigned `Solution.dll` that the first design put in a temp folder, intermittently and without any fault in the code. Images loaded from memory aren't subject to those file-based checks.

## Consequences

- Smart App Control can still block LeetCoach's own unsigned build outputs on a development machine; turning it off is the only fix Windows offers.
- A solution's `Assembly.Location` is empty, which no supported Problem relies on.
