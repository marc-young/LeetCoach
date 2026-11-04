using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace LeetCoach.Harness;

/// <summary>
/// The judge's half that runs inside the child process. <see cref="Run"/> reads a <see cref="HarnessJob"/>
/// from stdin, runs each case on a thread with a large stack and a time limit, and reports results on a
/// private channel.
/// </summary>
public static class HarnessHost
{
    public const string SolutionTypeName = "Solution";
    public const string GeneratorsTypeName = "LeetCoach.Generated.Generators";
    public const string CheckerTypeName = "LeetCoach.ProblemChecker.Checker";
    public const string SolutionFileName = "Solution.cs";

    private const int ConsoleLimitChars = 16 * 1024;
    private const int DisplayLimitChars = 2_000;
    private const int MaxOutputBytes = 8 * 1024 * 1024;
    private const int SolutionStackBytes = 256 * 1024 * 1024;

    /// <summary>
    /// The culture every solution runs under, whatever the machine's own (ADR 0009). Turkish exposes the common
    /// culture bugs: <c>"i".ToUpper()</c> is <c>"İ"</c>, the default string sort isn't ordinal, and the decimal
    /// separator is a comma. The harness's own reading and writing of values passes the invariant culture explicitly.
    /// </summary>
    public const string JudgeCultureName = "tr-TR";

    private static readonly Lock Gate = new();
    private static StreamWriter? _channel;
    private static string _nonce = "";
    private static int _currentCase = -1;

    // The current case's instrumented sequences (spec §12.5), for the handlers that report a case the process can't finish.
    private static volatile SequenceProbe[] _probes = [];

    public static int Run(Assembly assembly)
    {
        _channel = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false), 1 << 16) { NewLine = "\n" };

        HarnessJob job;
        try
        {
            job = JsonSerializer.Deserialize<HarnessJob>(Console.In.ReadToEnd(), HarnessJson.Options)
                ?? throw new InvalidDataException("The job was empty.");
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
        {
            Console.Error.WriteLine($"LeetCoach harness: couldn't read the job: {ex.Message}");
            return HarnessExitCodes.Fatal;
        }

        _nonce = job.Nonce;

        // Set before any case thread starts: new threads take the default culture, the current thread doesn't.
        var judgeCulture = CultureInfo.GetCultureInfo(JudgeCultureName);
        CultureInfo.DefaultThreadCurrentCulture = judgeCulture;
        CultureInfo.DefaultThreadCurrentUICulture = judgeCulture;
        CultureInfo.CurrentCulture = judgeCulture;
        CultureInfo.CurrentUICulture = judgeCulture;

        var capture = new BoundedTextWriter(ConsoleLimitChars);
        Console.SetOut(capture);
        Console.SetError(capture);
        Console.SetIn(TextReader.Null);
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

        try
        {
            var solutionType = assembly.GetType(SolutionTypeName);
            var method = solutionType?
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .FirstOrDefault(m => m.Name == job.MethodName && m.GetParameters().Length == job.ParameterCount);
            if (solutionType is null || method is null)
            {
                return Fatal($"Couldn't find a public method {job.MethodName} on class Solution.");
            }

            if (method.ContainsGenericParameters)
            {
                // Its arguments couldn't be built (what would T be?), so say why rather than failing inside reflection.
                return Fatal($"{job.MethodName} must not be generic: declare it with the Problem's own parameter types.");
            }

            MethodInfo? checker = null;
            if (job.UseChecker)
            {
                checker = assembly.GetType(CheckerTypeName)?.GetMethod("Check", BindingFlags.Public | BindingFlags.Static);
                if (checker is null)
                {
                    return Fatal("This problem's checker is missing.");
                }
            }

            var generators = assembly.GetType(GeneratorsTypeName);
            foreach (var testCase in job.Cases)
            {
                Volatile.Write(ref _currentCase, testCase.Index);
                Emit(new HarnessMessage { Kind = MessageKinds.Start, Index = testCase.Index });
                Emit(RunCase(job, testCase, solutionType, method, generators, checker, capture));
            }

            Volatile.Write(ref _currentCase, -1);
            return HarnessExitCodes.Success;
        }
        catch (Exception ex)
        {
            return Fatal($"The judge failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static HarnessMessage RunCase(
        HarnessJob job,
        HarnessCase testCase,
        Type solutionType,
        MethodInfo method,
        Type? generators,
        MethodInfo? checker,
        BoundedTextWriter capture)
    {
        var parameters = method.GetParameters();
        object?[] arguments;
        string? inputDisplay = null;
        string? originalInputJson = testCase.InputJson;
        try
        {
            if (testCase.GeneratorName is { } generatorName)
            {
                arguments = Generate(generators, generatorName, testCase.Index, parameters);
                originalInputJson = job.UseChecker ? ValueConverter.ToJson(arguments, MaxOutputBytes) : null;
                inputDisplay = Describe(job, parameters, arguments);
            }
            else
            {
                arguments = ValueConverter.ArgumentsFromJson(testCase.InputJson ?? "[]", parameters);
            }
        }
        catch (Exception ex) when (ex is HarnessInputException or HarnessOutputException)
        {
            return Result(testCase, CaseStatuses.InvalidInput, errorMessage: ex.Message);
        }

        var probes = arguments.OfType<SequenceProbe>().ToArray();
        for (var i = 0; i < arguments.Length; i++)
        {
            if (arguments[i] is SequenceProbe probe && i < job.ParameterNames.Count)
            {
                probe.Name = job.ParameterNames[i];
            }
        }

        _probes = probes;

        capture.Take();
        object? returned = null;
        Exception? error = null;
        HarnessMessage? written = null;
        var elapsed = 0.0;
        var writeOnSolutionThread = !ValueConverter.IsBuiltOnReturn(OutputOf(job, method, arguments, null).Type);
        var thread = new Thread(
            () =>
            {
                var stopwatch = Stopwatch.StartNew();
                try
                {
                    var instance = method.IsStatic ? null : Activator.CreateInstance(solutionType);
                    returned = method.Invoke(instance, BindingFlags.DoNotWrapExceptions, null, arguments, CultureInfo.InvariantCulture);

                    // From here on, reading a deferred sequence is the result being enumerated, which is allowed.
                    foreach (var probe in probes)
                    {
                        probe.MethodReturned();
                    }

                    // A lazy result runs the solution's lambdas as it is read, so it is read here, timed and under the
                    // Time Limit, and an exception from inside it is reported against this case and line (spec §12.4).
                    if (writeOnSolutionThread)
                    {
                        written = Written(testCase, OutputOf(job, method, arguments, returned).Value, onSolutionThread: true);
                    }
                }
                catch (Exception ex)
                {
                    error = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
                }
                finally
                {
                    elapsed = stopwatch.Elapsed.TotalMilliseconds;
                }
            },
            SolutionStackBytes)
        {
            IsBackground = true,
            Name = "Solution",
        };

        thread.Start();
        if (!thread.Join(testCase.TimeLimitMs))
        {
            var (partialConsole, partialTruncated) = capture.Take();

            // A solution that caught the misuse and kept going: the misuse is the better explanation of the two.
            var timeout = Misused(testCase, probes, testCase.TimeLimitMs)
                ?? Result(testCase, CaseStatuses.TimeLimitExceeded, elapsedMs: testCase.TimeLimitMs, inputDisplay: inputDisplay);
            timeout.InputDisplay = inputDisplay;
            timeout.Console = partialConsole;
            timeout.ConsoleTruncated = partialTruncated;
            Emit(timeout);

            // The solution's thread can't be stopped, so the process ends; the runner restarts it for any later cases.
            Environment.Exit(HarnessExitCodes.TimeLimitExceeded);
        }

        var (console, truncated) = capture.Take();
        HarnessMessage message;
        if (error is not null)
        {
            message = error is OutOfMemoryException
                ? Result(testCase, CaseStatuses.MemoryLimitExceeded, elapsed, errorType: error.GetType().Name, errorMessage: error.Message)
                : Result(testCase, CaseStatuses.Exception, elapsed, errorType: error.GetType().Name, errorMessage: error.Message, errorLine: SolutionLine(error));
        }
        else
        {
            message = Output(job, testCase, method, arguments, returned, elapsed, checker, originalInputJson, written);
        }

        // Checked last, so it wins over whatever the misuse led to: the exception it threw, or an answer from a solution
        // that caught it. Even a right answer fails, since the case is about how the input was consumed.
        message = Misused(testCase, probes, elapsed) ?? message;
        _probes = [];
        message.InputDisplay = inputDisplay;
        message.Console = console;
        message.ConsoleTruncated = truncated;
        return message;
    }

    private static HarnessMessage Output(
        HarnessJob job,
        HarnessCase testCase,
        MethodInfo method,
        object?[] arguments,
        object? returned,
        double elapsed,
        MethodInfo? checker,
        string? inputJson,
        HarnessMessage? written)
    {
        var message = written ?? Written(testCase, OutputOf(job, method, arguments, returned).Value, onSolutionThread: false);
        message.ElapsedMs = elapsed;
        if (message.Status != CaseStatuses.Ok)
        {
            return message;
        }

        var actualJson = message.ActualJson!;
        // No expected output means there's nothing to check against: verification is computing it (spec §8.2).
        if (checker is not null && testCase.ExpectedJson is not null)
        {
            try
            {
                using var input = JsonDocument.Parse(inputJson ?? "[]");
                using var expected = JsonDocument.Parse(testCase.ExpectedJson);
                using var actual = JsonDocument.Parse(actualJson);
                message.CheckerPassed = checker.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [input.RootElement, expected.RootElement, actual.RootElement], CultureInfo.InvariantCulture) is true;
            }
            catch (Exception ex)
            {
                // The Problem's checker is at fault, not the solution; say so rather than ending the run.
                return Result(testCase, CaseStatuses.Exception, elapsed, errorType: "CheckerError", errorMessage: $"This problem's checker failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        return message;
    }

    /// <summary>The value the case is judged on, and its declared type: the result, or the argument a void method modifies.</summary>
    private static (object? Value, Type Type) OutputOf(HarnessJob job, MethodInfo method, object?[] arguments, object? returned)
    {
        var (output, outputType) = method.ReturnType == typeof(void) && job.OutputParameterIndex is { } index && index >= 0 && index < arguments.Length
            ? (arguments[index], method.GetParameters()[index].ParameterType)
            : (returned, method.ReturnType);

        // LeetCode writes an empty linked list or tree as [], not null.
        if (output is null && (outputType == typeof(ListNode) || outputType == typeof(TreeNode)))
        {
            output = Array.Empty<int>();
        }

        return (output, outputType);
    }

    /// <summary>Writes the output as JSON: an Ok result carrying it, or the reason it couldn't be written.</summary>
    private static HarnessMessage Written(HarnessCase testCase, object? output, bool onSolutionThread)
    {
        try
        {
            var message = Result(testCase, CaseStatuses.Ok);
            message.ActualJson = ValueConverter.ToJson(output, MaxOutputBytes);
            return message;
        }
        catch (HarnessOutputException ex)
        {
            return Result(testCase, CaseStatuses.Exception, errorType: "InvalidOutput", errorMessage: ex.Message);
        }
        // On the solution thread, running out of memory is left to its handler, which reports Memory Limit Exceeded.
        catch (Exception ex) when (ex is not OutOfMemoryException || !onSolutionThread)
        {
            // The solution returned a lazy sequence that threw while being read.
            return Result(testCase, CaseStatuses.Exception, errorType: ex.GetType().Name, errorMessage: ex.Message, errorLine: SolutionLine(ex));
        }
    }

    private static object?[] Generate(Type? generators, string name, int index, ParameterInfo[] parameters)
    {
        var generate = generators?.GetMethod(name, BindingFlags.Public | BindingFlags.Static)
            ?? throw new HarnessInputException($"The test data generator {name} is missing.");

        object?[] arguments;
        try
        {
            arguments = (object?[])generate.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [new Random(17 + index)], CultureInfo.InvariantCulture)!;
        }
        catch (Exception ex)
        {
            throw new HarnessInputException($"The test data generator failed: {ex.GetType().Name}: {ex.Message}");
        }

        if (arguments is null || arguments.Length != parameters.Length)
        {
            throw new HarnessInputException($"The test data generator must return {parameters.Length} argument(s).");
        }

        for (var i = 0; i < parameters.Length; i++)
        {
            var type = parameters[i].ParameterType;
            if (arguments[i] is { } argument ? !type.IsInstanceOfType(argument) : type.IsValueType)
            {
                throw new HarnessInputException($"The test data generator's argument {i} doesn't match parameter '{parameters[i].Name}'.");
            }
        }

        return arguments;
    }

    /// <summary>The Sequence Misuse result for the first limit a case broke, or null if it broke none.</summary>
    private static HarnessMessage? Misused(HarnessCase testCase, SequenceProbe[] probes, double elapsed)
    {
        var first = probes.Where(p => p.Violation is not null).MinBy(p => p.ViolationOrder);
        return first is null
            ? null
            : Result(testCase, CaseStatuses.SequenceMisuse, elapsed, errorType: "SequenceMisuse", errorMessage: first.Violation, errorLine: first.ViolationLine);
    }

    /// <summary>The line in the solution's own file where the exception was thrown, if known.</summary>
    private static int? SolutionLine(Exception exception) => SolutionLine(new StackTrace(exception, fNeedFileInfo: true));

    /// <summary>The innermost line of the solution's own file on a stack, if any.</summary>
    internal static int? SolutionLine(StackTrace trace)
    {
        var frames = trace.GetFrames();
        foreach (var frame in frames)
        {
            var file = frame.GetFileName();
            if (file is not null && Path.GetFileName(file) == SolutionFileName && frame.GetFileLineNumber() > 0)
            {
                return frame.GetFileLineNumber();
            }
        }

        return null;
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        // An exception on a thread the solution started: the process is about to end, so report it first.
        var index = Volatile.Read(ref _currentCase);
        var exception = e.ExceptionObject as Exception;
        if (index < 0)
        {
            return;
        }

        if (Misused(new HarnessCase { Index = index }, _probes, 0) is { } misuse)
        {
            Emit(misuse);
            return;
        }

        Emit(new HarnessMessage
        {
            Kind = MessageKinds.Result,
            Index = index,
            Status = exception is OutOfMemoryException ? CaseStatuses.MemoryLimitExceeded : CaseStatuses.Exception,
            ErrorType = exception?.GetType().Name ?? "Exception",
            ErrorMessage = exception?.Message ?? "An exception was thrown on another thread.",
            ErrorLine = exception is null ? null : SolutionLine(exception),
        });
    }

    private static HarnessMessage Result(
        HarnessCase testCase,
        string status,
        double elapsedMs = 0,
        string? errorType = null,
        string? errorMessage = null,
        int? errorLine = null,
        string? inputDisplay = null) => new()
        {
            Kind = MessageKinds.Result,
            Index = testCase.Index,
            Status = status,
            ElapsedMs = elapsedMs,
            ErrorType = errorType,
            ErrorMessage = errorMessage,
            ErrorLine = errorLine,
            InputDisplay = inputDisplay,
        };

    private static int Fatal(string message)
    {
        Emit(new HarnessMessage { Kind = MessageKinds.Fatal, ErrorMessage = message });
        return HarnessExitCodes.Fatal;
    }

    private static void Emit(HarnessMessage message)
    {
        lock (Gate)
        {
            if (_channel is null)
            {
                return;
            }

            _channel.Write(_nonce);
            _channel.Write(' ');
            _channel.Write(JsonSerializer.Serialize(message, HarnessJson.Options));
            _channel.Write('\n');
            _channel.Flush();
        }
    }

    private static string Describe(HarnessJob job, ParameterInfo[] parameters, object?[] arguments) =>
        string.Join("\n", arguments.Select((argument, i) =>
            $"{(i < job.ParameterNames.Count ? job.ParameterNames[i] : parameters[i].Name)} = {Truncate(ValueConverter.Summarize(argument))}"));

    private static string Truncate(string text) =>
        text.Length <= DisplayLimitChars ? text : string.Concat(text.AsSpan(0, DisplayLimitChars), "…");
}
