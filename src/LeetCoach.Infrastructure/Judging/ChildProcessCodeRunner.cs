using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;
using LeetCoach.Harness;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LeetCoach.Infrastructure.Judging;

/// <summary>
/// Runs solutions out of process (spec §7.2, ADR 0006). The solution is compiled once, then executed by the
/// harness in a child process. If the process dies or times out mid-case, that case gets the verdict and,
/// in Run mode, a fresh process carries on from the next case.
/// </summary>
/// <param name="gate">The gate shared with the SQL runner; a runner made without one (as in tests) has its own.</param>
internal sealed partial class ChildProcessCodeRunner(
    SolutionCompiler compiler,
    IOptions<RunnerOptions> options,
    ILogger<ChildProcessCodeRunner> logger,
    JudgeGate? gate = null) : ICodeRunner, IDisposable
{
    private const int MaxMessageChars = 24 * 1024 * 1024;
    private const int MaxStderrChars = 16 * 1024;
    private const int DisplayLimitChars = 2_000;

    // One run at a time: timings stay meaningful, and a burst of clicks queues instead of piling up processes.
    private readonly JudgeGate _gate = gate ?? new JudgeGate();
    private readonly bool _ownsGate = gate is null;
    private readonly RunnerOptions _options = options.Value;
    private readonly Lazy<string> _dotnet = new(DotnetHost.Find);

    private static string HarnessPath => typeof(HarnessHost).Assembly.Location;

    public async Task<RunResult> RunAsync(RunRequest request, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        if (!await _gate.EnterAsync(cancellationToken))
        {
            return RunResult.Internal("The run was cancelled.", request.Cases.Count, stopwatch.Elapsed);
        }

        try
        {
            return await RunCoreAsync(request, stopwatch, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return RunResult.Internal("The run was cancelled.", request.Cases.Count, stopwatch.Elapsed);
        }
        catch (Exception ex)
        {
            LogRunFailed(ex);
            return RunResult.Internal($"The judge failed unexpectedly ({ex.GetType().Name}). Your code wasn't at fault; try again.", request.Cases.Count, stopwatch.Elapsed);
        }
        finally
        {
            _gate.Exit();
        }
    }

    public void Dispose()
    {
        if (_ownsGate)
        {
            _gate.Dispose();
        }
    }

    private async Task<RunResult> RunCoreAsync(RunRequest request, Stopwatch stopwatch, CancellationToken cancellationToken)
    {
        var total = request.Cases.Count;
        using var compileTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        compileTimeout.CancelAfter(_options.CompileTimeoutMs);
        CompileOutcome compiled;
        try
        {
            compiled = await Task.Run(() => compiler.Compile(request, compileTimeout.Token), compileTimeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return RunResult.CompileFailed(
                [new CompileDiagnostic("LC0003", $"Compiling took longer than {_options.CompileTimeoutMs / 1000} seconds.", 1, 1, 1, 1)],
                total,
                stopwatch.Elapsed);
        }

        if (compiled.InternalError is { } compileProblem)
        {
            return RunResult.Internal(compileProblem, total, stopwatch.Elapsed);
        }

        if (compiled.Solution is null)
        {
            return RunResult.CompileFailed(compiled.Diagnostics, total, stopwatch.Elapsed);
        }

        using var directory = RunDirectory.Create(_options, compiled.Solution, _options.MemoryLimitMb, logger);
        var results = new List<CaseResult>(total);
        var next = 0;
        while (next < total)
        {
            var batch = await ExecuteAsync(directory, request, compiled.Solution, next, cancellationToken);
            if (batch.InternalError is { } problem)
            {
                return RunResult.Internal(problem, total, stopwatch.Elapsed);
            }

            results.AddRange(batch.Results);
            if (batch.Results.Count == 0)
            {
                return RunResult.Internal("The judge stopped without running any cases.", total, stopwatch.Elapsed);
            }

            if (request.Mode == RunMode.Submit && batch.Results.Any(r => r.IsFailure))
            {
                break;
            }

            next = batch.Results[^1].Index + 1;
        }

        return new RunResult(RunStatus.Completed, [], results, total, null, stopwatch.Elapsed);
    }

    private sealed record Batch(List<CaseResult> Results, string? InternalError);

    /// <summary>Runs cases from <paramref name="start"/> in one child process until they finish, it dies, or a Submit fails.</summary>
    private async Task<Batch> ExecuteAsync(
        RunDirectory directory, RunRequest request, CompiledSolution solution, int start, CancellationToken cancellationToken)
    {
        var job = new HarnessJob
        {
            Nonce = Guid.NewGuid().ToString("N"),
            MethodName = request.Signature.MethodName,
            ParameterCount = request.Signature.Parameters.Count,
            ParameterNames = request.Signature.Parameters.Select(p => p.Name).ToList(),
            OutputParameterIndex = request.Signature.OutputParameterIndex,
            UseChecker = request.Comparison == ComparisonMode.Checker,
            Cases = request.Cases.Skip(start).Select((testCase, offset) => new HarnessCase
            {
                Index = start + offset,
                InputJson = testCase.InputJson,
                GeneratorName = solution.GeneratorNames.GetValueOrDefault(start + offset),
                ExpectedJson = request.Comparison == ComparisonMode.Checker ? testCase.ExpectedJson : null,
                TimeLimitMs = request.TimeLimitMs,
            }).ToList(),
        };

        using var process = new Process { StartInfo = StartInfo(directory) };
        using var jobObject = OperatingSystem.IsWindows() ? CreateJobObject() : null;
        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            LogStartFailed(ex, _dotnet.Value);
            return new Batch([], $"Couldn't start the .NET runtime to run your code ({ex.Message}).");
        }

        if (OperatingSystem.IsWindows() && jobObject is not null && !jobObject.TryAssign(process, out var assignError))
        {
            LogJobAssignFailed(assignError);
        }

        var messages = Channel.CreateUnbounded<HarnessMessage>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var prefix = job.Nonce + " ";
        var stdout = Task.Run(
            async () =>
            {
                try
                {
                    await BoundedReader.ReadLinesAsync(process.StandardOutput, MaxMessageChars, line => Accept(line, prefix, messages.Writer), CancellationToken.None);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    // The process was killed mid-write.
                }
                finally
                {
                    messages.Writer.TryComplete();
                }
            },
            CancellationToken.None);
        var stderr = Task.Run(() => BoundedReader.ReadHeadAsync(process.StandardError, MaxStderrChars, CancellationToken.None), CancellationToken.None);

        try
        {
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(job, HarnessJson.Options).AsMemory(), cancellationToken);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The process died before reading its job; its exit is handled below.
        }

        var results = new List<CaseResult>();
        int? running = null;
        var runningSince = Stopwatch.StartNew();
        var sinceLastMessage = Stopwatch.StartNew();
        string? fatal = null;
        try
        {
            while (true)
            {
                var budget = running is not null
                    ? TimeSpan.FromMilliseconds(request.TimeLimitMs + _options.TimeLimitGraceMs) - runningSince.Elapsed
                    : TimeSpan.FromMilliseconds(_options.StartupTimeoutMs) - sinceLastMessage.Elapsed;

                var (message, ended) = await NextMessageAsync(messages.Reader, budget, cancellationToken);
                if (ended)
                {
                    break;
                }

                if (message is null)
                {
                    // The watchdog: the harness didn't enforce the Time Limit itself (or never started).
                    Kill(process);
                    if (running is { } stuck)
                    {
                        results.Add(Verdict(request, stuck, CaseVerdict.TimeLimitExceeded, request.TimeLimitMs, message: $"Exceeded the time limit of {request.TimeLimitMs} ms."));
                        running = null;
                    }
                    else
                    {
                        fatal ??= "The judge stopped responding.";
                    }

                    break;
                }

                sinceLastMessage.Restart();
                switch (message.Kind)
                {
                    case MessageKinds.Start when message.Index >= 0 && message.Index < request.Cases.Count:
                        running = message.Index;
                        runningSince.Restart();
                        break;

                    case MessageKinds.Result when message.Index == running:
                        running = null;
                        var result = ToCaseResult(request, message);
                        results.Add(result);
                        if (request.Mode == RunMode.Submit && result.IsFailure)
                        {
                            Kill(process);
                            return new Batch(results, null);
                        }

                        break;

                    case MessageKinds.Fatal:
                        fatal = message.ErrorMessage ?? "The judge failed.";
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            throw;
        }

        if (!await WaitForExitAsync(process))
        {
            Kill(process);
        }

        var errorOutput = await stderr;
        await stdout;

        if (fatal is not null)
        {
            return new Batch(results, fatal);
        }

        if (running is { } crashed)
        {
            results.Add(Crash(request, crashed, process, errorOutput));
        }
        else if (results.Count == 0)
        {
            LogNoResults(SafeExitCode(process), errorOutput);
            return new Batch(results, "The judge exited before running any cases." + (errorOutput.Length > 0 ? $" {FirstLine(errorOutput)}" : ""));
        }

        return new Batch(results, null);
    }

    private static void Accept(string line, string prefix, ChannelWriter<HarnessMessage> writer)
    {
        // Anything without this run's nonce came from the solution writing straight to stdout: ignore it.
        if (!line.StartsWith(prefix, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            if (JsonSerializer.Deserialize<HarnessMessage>(line.AsSpan(prefix.Length), HarnessJson.Options) is { } message)
            {
                writer.TryWrite(message);
            }
        }
        catch (JsonException)
        {
            // A corrupted line; the case will be reported by the watchdog or the exit handling.
        }
    }

    private static async Task<(HarnessMessage? Message, bool Ended)> NextMessageAsync(
        ChannelReader<HarnessMessage> reader, TimeSpan budget, CancellationToken cancellationToken)
    {
        if (reader.TryRead(out var ready))
        {
            return (ready, false);
        }

        if (budget <= TimeSpan.Zero)
        {
            return (null, false);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(budget);
        try
        {
            return await reader.WaitToReadAsync(timeout.Token)
                ? (reader.TryRead(out var message) ? message : null, false)
                : (null, true);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, false);
        }
    }

    private CaseResult ToCaseResult(RunRequest request, HarnessMessage message)
    {
        var testCase = request.Cases[message.Index];
        var inputDisplay = message.InputDisplay ?? InputDisplay(request.Signature, testCase.InputJson);
        var expectedDisplay = testCase.ExpectedJson is null ? null : Truncate(testCase.ExpectedJson);
        var actualDisplay = message.ActualJson is null ? null : Truncate(message.ActualJson);

        CaseResult Make(CaseVerdict verdict, RuntimeErrorInfo? error = null, string? text = null) => new(
            message.Index,
            testCase.Label,
            testCase.IsHidden,
            testCase.IsCustom,
            verdict,
            inputDisplay,
            expectedDisplay,
            actualDisplay,
            message.Console ?? "",
            message.ConsoleTruncated,
            message.ElapsedMs,
            error,
            text,
            message.ActualJson);

        switch (message.Status)
        {
            case CaseStatuses.Ok:
                if (testCase.IsCustom || testCase.ExpectedJson is null)
                {
                    return Make(CaseVerdict.Executed);
                }

                if (request.Comparison == ComparisonMode.Checker)
                {
                    return Make(message.CheckerPassed == true ? CaseVerdict.Passed : CaseVerdict.WrongAnswer);
                }

                return Make(Matches(request.Comparison, testCase.ExpectedJson, message.ActualJson) ? CaseVerdict.Passed : CaseVerdict.WrongAnswer);

            case CaseStatuses.Exception:
                return Make(
                    CaseVerdict.RuntimeError,
                    new RuntimeErrorInfo(message.ErrorType ?? "Exception", message.ErrorMessage ?? "", message.ErrorLine));

            case CaseStatuses.MemoryLimitExceeded:
                return Make(
                    CaseVerdict.MemoryLimitExceeded,
                    new RuntimeErrorInfo(message.ErrorType ?? "OutOfMemoryException", $"Used more than the memory limit of {_options.MemoryLimitMb} MB.", null));

            case CaseStatuses.TimeLimitExceeded:
                return Make(CaseVerdict.TimeLimitExceeded, text: $"Exceeded the time limit of {request.TimeLimitMs} ms.");

            case CaseStatuses.SequenceMisuse:
                // Reported like a wrong answer (spec §12.5), but with the line that broke the limit, for an inline marker.
                return Make(
                    CaseVerdict.SequenceMisuse,
                    new RuntimeErrorInfo(message.ErrorType ?? "SequenceMisuse", message.ErrorMessage ?? "The input sequence was used in a way this case doesn't allow.", message.ErrorLine));

            case CaseStatuses.InvalidInput:
                return testCase.IsCustom
                    ? Make(CaseVerdict.InvalidInput, text: message.ErrorMessage)
                    : Make(CaseVerdict.RuntimeError, new RuntimeErrorInfo("InvalidTestData", $"This problem's test data is broken: {message.ErrorMessage}", null));

            default:
                return Make(CaseVerdict.RuntimeError, new RuntimeErrorInfo("JudgeError", $"Unknown result status '{message.Status}'.", null));
        }
    }

    private static bool Matches(ComparisonMode mode, string expectedJson, string? actualJson)
    {
        if (actualJson is null)
        {
            return false;
        }

        try
        {
            using var expected = JsonDocument.Parse(expectedJson);
            using var actual = JsonDocument.Parse(actualJson);
            return AnswerComparer.AreEqual(mode, expected.RootElement, actual.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>A case whose process died without reporting: a stack overflow, an exit call, or the OS memory limit.</summary>
    private CaseResult Crash(RunRequest request, int index, Process process, string errorOutput)
    {
        var exitCode = SafeExitCode(process);
        RuntimeErrorInfo error;
        var verdict = CaseVerdict.RuntimeError;
        if (errorOutput.Contains("Stack overflow", StringComparison.OrdinalIgnoreCase) || exitCode == unchecked((int)0xC00000FD))
        {
            error = new RuntimeErrorInfo("StackOverflowException", "Stack overflow. Check for recursion that never stops (or goes very deep).", null);
        }
        else if (errorOutput.Contains("OutOfMemory", StringComparison.OrdinalIgnoreCase) || exitCode == unchecked((int)0xC0000017))
        {
            verdict = CaseVerdict.MemoryLimitExceeded;
            error = new RuntimeErrorInfo("OutOfMemoryException", $"Used more than the memory limit of {_options.MemoryLimitMb} MB.", null);
        }
        else
        {
            var detail = FirstLine(errorOutput);
            error = new RuntimeErrorInfo(
                "ProcessExited",
                $"Your code ended the process (exit code {exitCode})." + (detail.Length > 0 ? $" {detail}" : ""),
                null);
        }

        return Verdict(request, index, verdict, 0, error);
    }

    private static CaseResult Verdict(RunRequest request, int index, CaseVerdict verdict, double elapsedMs, RuntimeErrorInfo? error = null, string? message = null)
    {
        var testCase = request.Cases[index];
        return new CaseResult(
            index,
            testCase.Label,
            testCase.IsHidden,
            testCase.IsCustom,
            verdict,
            InputDisplay(request.Signature, testCase.InputJson) ?? (testCase.GeneratorCode is null ? null : "(large generated input)"),
            testCase.ExpectedJson is null ? null : Truncate(testCase.ExpectedJson),
            null,
            "",
            false,
            elapsedMs,
            error,
            message);
    }

    /// <summary>Shows a JSON argument list as <c>name = value</c> lines, with sequence objects described (spec §12.5).</summary>
    private static string? InputDisplay(ProblemSignature signature, string? inputJson)
    {
        if (inputJson is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(inputJson);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return Truncate(inputJson);
            }

            var lines = document.RootElement.EnumerateArray().Select((value, i) =>
            {
                var name = i < signature.Parameters.Count ? signature.Parameters[i].Name : $"arg{i}";
                return $"{name} = {Truncate(SequenceInputs.DescribeArgument(signature, i, value))}";
            });
            return string.Join('\n', lines);
        }
        catch (JsonException)
        {
            return Truncate(inputJson);
        }
    }

    private ProcessStartInfo StartInfo(RunDirectory directory)
    {
        var startInfo = new ProcessStartInfo(_dotnet.Value)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = directory.Path,
        };
        // The harness runs from LeetCoach's own build output; the solution reaches it as bytes (see Harness.Program).
        foreach (var argument in new[] { "exec", "--runtimeconfig", directory.RuntimeConfigPath, HarnessPath, directory.SolutionPath, directory.SymbolsPath })
        {
            startInfo.ArgumentList.Add(argument);
        }

        // Pass only what the runtime needs, so secrets in this process's environment (API keys) don't reach the solution.
        var inherited = startInfo.Environment.ToDictionary(StringComparer.OrdinalIgnoreCase);
        startInfo.Environment.Clear();
        foreach (var name in new[] { "SystemRoot", "windir", "TEMP", "TMP", "PATH", "DOTNET_ROOT", "HOME", "USERPROFILE" })
        {
            if (inherited.TryGetValue(name, out var value) && value is not null)
            {
                startInfo.Environment[name] = value;
            }
        }

        startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        startInfo.Environment["DOTNET_DbgEnableMiniDump"] = "0";
        startInfo.Environment["DOTNET_EnableCrashReport"] = "0";
        return startInfo;
    }

    private WindowsJobObject? CreateJobObject()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var job = WindowsJobObject.TryCreate((long)_options.ProcessMemoryLimitMb * 1024 * 1024, out var error);
        if (job is null)
        {
            LogJobCreateFailed(error);
        }

        return job;
    }

    private static async Task<bool> WaitForExitAsync(Process process)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Already exited.
        }
    }

    private static int SafeExitCode(Process process)
    {
        try
        {
            return process.HasExited ? process.ExitCode : -1;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }

    private static string FirstLine(string text)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        return line.Length > 300 ? line[..300] + "…" : line;
    }

    private static string Truncate(string text) =>
        text.Length <= DisplayLimitChars ? text : string.Concat(text.AsSpan(0, DisplayLimitChars), "…");

    [LoggerMessage(Level = LogLevel.Error, Message = "The judge failed while running a solution")]
    private partial void LogRunFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Couldn't start the solution process with {Dotnet}")]
    private partial void LogStartFailed(Exception exception, string dotnet);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't create a job object for the solution process (Win32 error {Error})")]
    private partial void LogJobCreateFailed(int error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't put the solution process in its job object (Win32 error {Error})")]
    private partial void LogJobAssignFailed(int error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The judge exited with code {ExitCode} before running any cases: {Stderr}")]
    private partial void LogNoResults(int exitCode, string stderr);
}
