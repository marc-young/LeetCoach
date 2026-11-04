using System.Globalization;
using Microsoft.Extensions.Logging;

namespace LeetCoach.Infrastructure.Judging;

/// <summary>
/// A temporary folder holding one run's compiled solution (as data files, never a .dll) and the runtime config
/// that sets its memory limit.
/// </summary>
internal sealed partial class RunDirectory : IDisposable
{
    private readonly ILogger _logger;

    private RunDirectory(string path, ILogger logger)
    {
        Path = path;
        _logger = logger;
    }

    public string Path { get; }

    public string SolutionPath => System.IO.Path.Combine(Path, "solution.bin");

    public string SymbolsPath => System.IO.Path.Combine(Path, "solution.pdb");

    public string RuntimeConfigPath => System.IO.Path.Combine(Path, "harness.runtimeconfig.json");

    public static string Root(RunnerOptions options) =>
        options.WorkingDirectory ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "LeetCoach", "runs");

    public static RunDirectory Create(RunnerOptions options, CompiledSolution solution, int memoryLimitMb, ILogger logger)
    {
        var path = System.IO.Path.Combine(Root(options), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        var directory = new RunDirectory(path, logger);
        File.WriteAllBytes(directory.SolutionPath, solution.Assembly);
        File.WriteAllBytes(directory.SymbolsPath, solution.Symbols);
        File.WriteAllText(directory.RuntimeConfigPath, RuntimeConfig(memoryLimitMb));
        return directory;
    }

    /// <summary>Deletes run folders left behind by a crash or a locked file, older than <paramref name="age"/>.</summary>
    public static int DeleteStale(RunnerOptions options, TimeSpan age, ILogger logger)
    {
        var root = Root(options);
        if (!Directory.Exists(root))
        {
            return 0;
        }

        var deleted = 0;
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            try
            {
                if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(directory) > age)
                {
                    Directory.Delete(directory, recursive: true);
                    deleted++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogStaleNotDeleted(logger, ex, directory);
            }
        }

        return deleted;
    }

    public void Dispose()
    {
        // A killed process can hold its files for a moment after it exits.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Directory.Delete(Path, recursive: true);
                return;
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50 * (attempt + 1));
            }
        }

        LogNotDeleted(_logger, Path);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Couldn't delete stale run folder {Directory}")]
    private static partial void LogStaleNotDeleted(ILogger logger, Exception exception, string directory);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't delete run folder {Directory}; it will be cleaned up on the next start")]
    private static partial void LogNotDeleted(ILogger logger, string directory);

    private static string RuntimeConfig(int memoryLimitMb)
    {
        var version = Environment.Version;
        var heapLimit = (long)memoryLimitMb * 1024 * 1024;

        // Cultural data stays on so culture-sensitive code behaves as it would on a real machine; invariant mode
        // made every comparison ordinal and hid those bugs. The harness then picks the culture itself (ADR 0009).
        return string.Create(CultureInfo.InvariantCulture, $$"""
            {
              "runtimeOptions": {
                "tfm": "net{{version.Major}}.{{version.Minor}}",
                "framework": { "name": "Microsoft.NETCore.App", "version": "{{version.Major}}.{{version.Minor}}.0" },
                "configProperties": {
                  "System.GC.HeapHardLimit": {{heapLimit}},
                  "System.GC.Concurrent": false,
                  "System.GC.Server": false,
                  "System.Globalization.Invariant": false
                }
              }
            }
            """);
    }
}
