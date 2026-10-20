namespace LeetCoach.Infrastructure.Judging;

public sealed class RunnerOptions
{
    public const string Section = "Runner";

    /// <summary>The solution's managed heap limit (spec §7.2).</summary>
    public int MemoryLimitMb { get; set; } = 256;

    /// <summary>A looser operating-system limit on the whole process, as a backstop for native allocations.</summary>
    public int ProcessMemoryLimitMb { get; set; } = 1024;

    /// <summary>How long past a case's Time Limit the runner waits before killing the process itself.</summary>
    public int TimeLimitGraceMs { get; set; } = 2000;

    /// <summary>How long the child process may take to start and report its first case.</summary>
    public int StartupTimeoutMs { get; set; } = 20_000;

    public int CompileTimeoutMs { get; set; } = 30_000;

    /// <summary>Where each run's compiled files go. Defaults to a LeetCoach folder in the system temp directory.</summary>
    public string? WorkingDirectory { get; set; }
}
