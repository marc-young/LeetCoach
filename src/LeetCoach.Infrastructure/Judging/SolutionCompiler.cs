using System.Text;
using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;
using LeetCoach.Harness;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace LeetCoach.Infrastructure.Judging;

internal sealed record CompiledSolution(byte[] Assembly, byte[] Symbols, IReadOnlyDictionary<int, string> GeneratorNames);

internal sealed record CompileOutcome(CompiledSolution? Solution, IReadOnlyList<CompileDiagnostic> Diagnostics, string? InternalError);

/// <summary>
/// Compiles a solution with Roslyn, together with the Problem's test-data generators and its checker
/// (spec §7.2, step 1). The result is a library that the harness loads from bytes.
/// </summary>
internal sealed class SolutionCompiler
{
    public const string AssemblyName = "Solution";

    private const int MaxDiagnostics = 50;
    private const string GlobalUsingsFile = "GlobalUsings.g.cs";
    private const string GeneratorsFile = "Generators.g.cs";
    private const string CheckerFile = "Checker.g.cs";

    private const string GlobalUsings = """
        global using System;
        global using System.Collections.Generic;
        global using System.Linq;
        global using System.Text;
        """;

    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Latest);

    private static readonly CSharpCompilationOptions Options = new(
        OutputKind.DynamicallyLinkedLibrary,
        // Unoptimised code is the only way runtime errors report their exact line (optimised IL and JIT code both
        // blur statements). It's a constant-factor slowdown that can't flip a verdict: Time Limits come from the
        // Reference Solution compiled the same way, with a 10x margin (spec §7.3).
        optimizationLevel: OptimizationLevel.Debug,
        nullableContextOptions: NullableContextOptions.Enable,
        allowUnsafe: false,
        concurrentBuild: false);

    private readonly Lazy<List<MetadataReference>> _references = new(LoadReferences);

    public CompileOutcome Compile(RunRequest request, CancellationToken cancellationToken)
    {
        var generatorNames = request.Cases
            .Select((testCase, index) => (testCase, index))
            .Where(x => x.testCase.GeneratorCode is not null)
            .ToDictionary(x => x.index, x => $"Case{x.index}");

        var trees = new List<SyntaxTree>
        {
            Parse(request.UserCode, HarnessHost.SolutionFileName),
            Parse(GlobalUsings, GlobalUsingsFile),
            Parse(GeneratorsSource(request, generatorNames), GeneratorsFile),
        };

        if (request.Comparison == ComparisonMode.Checker && request.CheckerCode is { } checkerCode)
        {
            trees.Add(Parse($"namespace LeetCoach.ProblemChecker\n{{\nusing System.Text.Json;\n{checkerCode}\n}}\n", CheckerFile));
        }

        var compilation = CSharpCompilation.Create(AssemblyName, trees, _references.Value, Options);
        using var peStream = new MemoryStream();
        using var pdbStream = new MemoryStream();
        var emitResult = compilation.Emit(
            peStream,
            pdbStream,
            options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb),
            cancellationToken: cancellationToken);

        var errors = emitResult.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        var userErrors = errors.Where(IsInUserCode).Take(MaxDiagnostics).Select(ToDiagnostic).ToList();
        if (userErrors.Count > 0)
        {
            return new CompileOutcome(null, userErrors, null);
        }

        if (errors.Count > 0)
        {
            // Errors only in generated code: either the Problem's data is broken, or the solution clashes with
            // the global usings (e.g. by declaring a type named System). Explain both without a line number.
            var first = errors[0];
            return first.Location.SourceTree?.FilePath == GlobalUsingsFile
                ? new CompileOutcome(null, [new CompileDiagnostic(first.Id, first.GetMessage(System.Globalization.CultureInfo.InvariantCulture), 1, 1, 1, 1)], null)
                : new CompileOutcome(null, [], $"This problem's test data failed to compile: {first.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}");
        }

        var shapeErrors = CheckSolutionShape(compilation, request.Signature);
        if (shapeErrors.Count > 0)
        {
            return new CompileOutcome(null, shapeErrors, null);
        }

        // Answer Rules are checked only once the code compiles, so the first thing to fix is always a real compile error (spec §12.6).
        var brokenRules = AnswerRuleChecker.Check(trees[0], request.AnswerRules, cancellationToken);
        return brokenRules.Count > 0
            ? new CompileOutcome(null, brokenRules, null)
            : new CompileOutcome(new CompiledSolution(peStream.ToArray(), pdbStream.ToArray(), generatorNames), [], null);
    }

    /// <summary>Explains a missing Solution class or method in plain words, instead of a reflection error at run time.</summary>
    private static List<CompileDiagnostic> CheckSolutionShape(CSharpCompilation compilation, ProblemSignature signature)
    {
        var expected = $"public {signature.ReturnType} {signature.MethodName}({string.Join(", ", signature.Parameters.Select(p => $"{p.Type} {p.Name}"))})";
        var solution = compilation.GetTypeByMetadataName(HarnessHost.SolutionTypeName);
        if (solution is null)
        {
            return [new CompileDiagnostic("LC0001", "Your code must define a public class named Solution.", 1, 1, 1, 1)];
        }

        var hasMethod = solution.GetMembers(signature.MethodName)
            .OfType<IMethodSymbol>()
            .Any(m => m.DeclaredAccessibility == Accessibility.Public && m.Parameters.Length == signature.Parameters.Count);
        if (hasMethod)
        {
            return [];
        }

        var location = solution.Locations.FirstOrDefault(l => l.IsInSource)?.GetLineSpan();
        var line = (location?.StartLinePosition.Line ?? 0) + 1;
        return [new CompileDiagnostic("LC0002", $"Solution needs the method `{expected}`.", line, 1, line, 1)];
    }

    private static string GeneratorsSource(RunRequest request, IReadOnlyDictionary<int, string> generatorNames)
    {
        var source = new StringBuilder("""
            #nullable enable
            namespace LeetCoach.Generated
            {
                public static class Generators
                {

            """);

        foreach (var (index, name) in generatorNames)
        {
            source.Append("        public static object?[] ").Append(name).Append("(global::System.Random rng)\n        {\n")
                .Append(request.Cases[index].GeneratorCode)
                .Append("\n        }\n\n");
        }

        source.Append("    }\n}\n");
        return source.ToString();
    }

    private static SyntaxTree Parse(string source, string path) =>
        CSharpSyntaxTree.ParseText(source, ParseOptions, path, Encoding.UTF8);

    private static bool IsInUserCode(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree?.FilePath == HarnessHost.SolutionFileName;

    private static CompileDiagnostic ToDiagnostic(Diagnostic diagnostic)
    {
        var span = diagnostic.Location.GetLineSpan();
        return new CompileDiagnostic(
            diagnostic.Id,
            diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture),
            span.StartLinePosition.Line + 1,
            span.StartLinePosition.Character + 1,
            span.EndLinePosition.Line + 1,
            span.EndLinePosition.Character + 1);
    }

    /// <summary>The shared framework's assemblies (the ones this process runs on) plus the harness.</summary>
    private static List<MetadataReference> LoadReferences()
    {
        var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var trusted = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(path => string.Equals(Path.GetDirectoryName(path), runtimeDirectory, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (trusted.Count == 0)
        {
            throw new InvalidOperationException($"Couldn't find the .NET framework assemblies in {runtimeDirectory}.");
        }

        return trusted
            .Append(typeof(HarnessHost).Assembly.Location)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList();
    }
}
