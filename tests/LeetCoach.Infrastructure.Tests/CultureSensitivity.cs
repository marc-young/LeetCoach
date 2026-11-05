using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LeetCoach.Infrastructure.Tests;

/// <summary>
/// Finds culture-sensitive calls in a solution, and makes the culture-naive variants of a culture-safe one
/// (ADR 0009). Catalogue solutions must make none of the first, and every variant must fail a Test Case.
/// </summary>
internal static class CultureSensitivity
{
    private const string GlobalUsings = """
        global using System;
        global using System.Collections.Generic;
        global using System.Globalization;
        global using System.Linq;
        global using System.Text;
        """;

    private static readonly Lazy<List<MetadataReference>> References = new(() =>
    {
        var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        return (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(path => string.Equals(Path.GetDirectoryName(path), runtimeDirectory, StringComparison.OrdinalIgnoreCase))
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList();
    });

    /// <summary>Types whose default formatting and parsing differ between cultures in ways a Test Case can show.</summary>
    private static readonly HashSet<SpecialType> CultureFormatted =
        [SpecialType.System_Decimal, SpecialType.System_Double, SpecialType.System_Single, SpecialType.System_DateTime];

    private static readonly HashSet<string> OrderingMethods =
        ["OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending", "Order", "OrderDescending", "Min", "Max", "MinBy", "MaxBy", "Sort"];

    /// <summary>Culture-sensitive calls in <paramref name="code"/>, as "line: description".</summary>
    public static List<string> Find(string code, string? providedTypes)
    {
        var (tree, model) = Compile(code, providedTypes);
        var findings = new List<string>();
        void Add(SyntaxNode node, string what) =>
            findings.Add($"{node.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: {what}: {node.ToString().Split('\n')[0].Trim()}");

        foreach (var node in tree.GetRoot().DescendantNodes())
        {
            switch (node)
            {
                case InvocationExpressionSyntax invocation when model.GetSymbolInfo(invocation).Symbol is IMethodSymbol method:
                    if (Describe(method, invocation, model) is { } what)
                    {
                        Add(invocation, what);
                    }

                    break;

                // Query syntax: `orderby name` calls OrderBy with no way to pass a comparer.
                case OrderingSyntax ordering when model.GetSymbolInfo(ordering).Symbol is IMethodSymbol { TypeArguments: [_, var key] } && ContainsString(key):
                    Add(ordering, $"orderby on {key.ToDisplayString()} uses the current culture");
                    break;

                case InterpolationSyntax hole when model.GetTypeInfo(hole.Expression).Type is { } type
                    && (CultureFormatted.Contains(type.SpecialType) || (IsNumeric(type) && hole.FormatClause is not null))
                    && !IsInvariantInterpolation(hole, model):
                    Add(hole, $"interpolated {type.ToDisplayString()} uses the current culture");
                    break;

                case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } add
                    when model.GetTypeInfo(add).Type?.SpecialType == SpecialType.System_String
                    && (IsCultureFormatted(model.GetTypeInfo(add.Left).Type) || IsCultureFormatted(model.GetTypeInfo(add.Right).Type)):
                    Add(add, "string concatenation formats a number with the current culture");
                    break;

                case MemberAccessExpressionSyntax access
                    when model.GetSymbolInfo(access).Symbol is IPropertySymbol { Name: "CurrentCulture" or "CurrentCultureIgnoreCase" } property
                    && property.ContainingType.Name is "StringComparer" or "CultureInfo":
                    Add(access, "uses the current culture explicitly");
                    break;

                case MemberAccessExpressionSyntax access
                    when model.GetSymbolInfo(access).Symbol is IFieldSymbol { Name: "CurrentCulture" or "CurrentCultureIgnoreCase" } field
                    && field.ContainingType.Name == "StringComparison":
                    Add(access, "uses the current culture explicitly");
                    break;

                case MemberAccessExpressionSyntax access
                    when model.GetSymbolInfo(access).Symbol is IPropertySymbol { Name: "Default" } defaultComparer
                    && defaultComparer.ContainingType is { Name: "Comparer", TypeArguments: [var compared] }
                    && ContainsString(compared):
                    Add(access, "Comparer<string>.Default compares by culture");
                    break;
            }
        }

        return findings;
    }

    private static string? Describe(IMethodSymbol method, InvocationExpressionSyntax invocation, SemanticModel model)
    {
        var parameters = method.Parameters;
        bool Has(string typeName) => parameters.Any(p => p.Type.Name == typeName);
        var type = method.ContainingType;

        if (type.SpecialType == SpecialType.System_String)
        {
            switch (method.Name)
            {
                case "ToUpper" or "ToLower" when parameters.Length == 0:
                    return $"{method.Name}() uses the current culture";
                case "StartsWith" or "EndsWith" when parameters is [{ Type.SpecialType: SpecialType.System_String }]:
                case "IndexOf" or "LastIndexOf" when parameters is [{ Type.SpecialType: SpecialType.System_String }, ..] && !Has("StringComparison"):
                case "Compare" when !Has("StringComparison") && !Has("CultureInfo"):
                case "CompareTo":
                    return $"string.{method.Name} compares by culture";
                case "Format" when !Has("IFormatProvider"):
                    return "string.Format uses the current culture";
                case "Join" or "Concat" when method.IsGenericMethod && IsCultureFormatted(method.TypeArguments[0]):
                    return $"string.{method.Name} formats numbers with the current culture";
            }
        }

        if (type.SpecialType == SpecialType.System_Char && method.Name is "ToUpper" or "ToLower" && parameters.Length == 1)
        {
            return $"char.{method.Name} uses the current culture";
        }

        if (method.Name == "ToString" && IsNumericOrDate(type) && !Has("IFormatProvider")
            && (CultureFormatted.Contains(type.SpecialType) || parameters.Length > 0))
        {
            return $"{type.Name}.ToString formats with the current culture";
        }

        if (method.Name is "Parse" or "TryParse" && IsNumericOrDate(type) && !Has("IFormatProvider"))
        {
            return $"{type.Name}.{method.Name} parses with the current culture";
        }

        if (type.Name == "StringBuilder" && method.Name == "Append" && parameters is [{ Type: var appended }] && IsCultureFormatted(appended))
        {
            return "StringBuilder.Append formats a number with the current culture";
        }

        if (type.Name == "StringBuilder" && method.Name == "AppendFormat" && !Has("IFormatProvider"))
        {
            return "StringBuilder.AppendFormat uses the current culture";
        }

        if (type.Name == "Convert" && method.Name.StartsWith("To", StringComparison.Ordinal) && !Has("IFormatProvider")
            && parameters.Any(p => p.Type.SpecialType == SpecialType.System_String || IsCultureFormatted(p.Type)))
        {
            return $"Convert.{method.Name} uses the current culture";
        }

        // Ordering strings (or tuples holding strings) without a comparer uses Comparer<string>.Default: culture.
        if (OrderingMethods.Contains(method.Name) && !parameters.Any(p => p.Type.Name is "IComparer" or "Comparison"))
        {
            var reduced = method.ReducedFrom ?? method;
            var compared = method.Name switch
            {
                "Sort" => ElementTypeOf(model.GetTypeInfo(Receiver(invocation) ?? invocation).Type) ?? (method.Parameters.FirstOrDefault()?.Type as IArrayTypeSymbol)?.ElementType,
                "Order" or "OrderDescending" => method.TypeArguments.FirstOrDefault(),
                "Min" or "Max" when method.TypeArguments.Length == 0 => method.ReturnType,
                "Min" or "Max" => method.TypeArguments.Length == 2 ? method.TypeArguments[1] : method.TypeArguments[0],
                _ => method.TypeArguments.Length >= 2 ? method.TypeArguments[1] : null,
            };
            if (reduced.ContainingType.Name is "Enumerable" or "Queryable" or "List" or "Array" or "MemoryExtensions"
                && compared is not null && ContainsString(compared))
            {
                return $"{method.Name} on {compared.ToDisplayString()} without a comparer uses the current culture";
            }
        }

        return null;
    }

    private static ExpressionSyntax? Receiver(InvocationExpressionSyntax invocation) =>
        (invocation.Expression as MemberAccessExpressionSyntax)?.Expression;

    private static ITypeSymbol? ElementTypeOf(ITypeSymbol? type) =>
        type switch
        {
            IArrayTypeSymbol array => array.ElementType,
            INamedTypeSymbol { TypeArguments: [var element] } => element,
            _ => null,
        };

    private static bool ContainsString(ITypeSymbol type) =>
        type.SpecialType == SpecialType.System_String
        || (type is INamedTypeSymbol { IsTupleType: true } tuple && tuple.TupleElements.Any(e => ContainsString(e.Type)));

    private static bool IsNumeric(ITypeSymbol type) =>
        type.SpecialType is >= SpecialType.System_SByte and <= SpecialType.System_Double;

    private static bool IsNumericOrDate(ITypeSymbol type) =>
        IsNumeric(type) || type.SpecialType == SpecialType.System_DateTime || type.Name is "DateOnly" or "TimeOnly" or "TimeSpan" or "DateTimeOffset";

    private static bool IsCultureFormatted(ITypeSymbol? type) =>
        type is not null && (CultureFormatted.Contains(type.SpecialType)
            || (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var inner] } && CultureFormatted.Contains(inner.SpecialType)));

    /// <summary>FormattableString.Invariant($"…") and string.Create(CultureInfo.InvariantCulture, $"…") are safe.</summary>
    private static bool IsInvariantInterpolation(InterpolationSyntax hole, SemanticModel model)
    {
        var interpolated = hole.FirstAncestorOrSelf<InterpolatedStringExpressionSyntax>();
        if (interpolated?.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax call } }
            && model.GetSymbolInfo(call).Symbol is IMethodSymbol method)
        {
            return (method.Name == "Invariant" && method.ContainingType.Name == "FormattableString")
                || method.Parameters.Any(p => p.Type.Name == "IFormatProvider");
        }

        return false;
    }

    /// <summary>
    /// The culture-naive versions of a culture-safe solution, one per site, as (description, code). Each is what a
    /// solver who didn't think about culture would plausibly write. Equality comparers are left alone: string
    /// equality is ordinal by default, so dropping <c>StringComparer.Ordinal</c> there is not a bug.
    /// </summary>
    public static List<(string Description, string Code)> Variants(string code)
    {
        var root = CSharpSyntaxTree.ParseText(code).GetRoot();
        var variants = new List<(string, string)>();
        void Add(SyntaxNode node, SyntaxNode replacement, string what)
        {
            var line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            variants.Add(($"line {line}: {what}", root.ReplaceNode(node, replacement.WithTriviaFrom(node)).ToFullString()));
        }

        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case IdentifierNameSyntax { Identifier.Text: "ToUpperInvariant" or "ToLowerInvariant" } name:
                    Add(name, SyntaxFactory.IdentifierName(name.Identifier.Text.Replace("Invariant", "", StringComparison.Ordinal)), $"{name} → culture casing");
                    break;

                case MemberAccessExpressionSyntax { Name.Identifier.Text: "OrdinalIgnoreCase" } access
                    when access.Expression.ToString() is "StringComparer" or "StringComparison":
                    Add(access, SyntaxFactory.ParseExpression($"{access.Expression}.CurrentCultureIgnoreCase"), $"{access} → CurrentCultureIgnoreCase");
                    break;

                case MemberAccessExpressionSyntax { Name.Identifier.Text: "InvariantCulture" } access when access.Expression.ToString() == "CultureInfo"
                    || access.Expression.ToString().EndsWith(".CultureInfo", StringComparison.Ordinal):
                    Add(access, SyntaxFactory.ParseExpression($"{access.Expression}.CurrentCulture"), "InvariantCulture → CurrentCulture");
                    break;

                case MemberAccessExpressionSyntax { Name.Identifier.Text: "InvariantInfo" } access when access.Expression.ToString().EndsWith("NumberFormatInfo", StringComparison.Ordinal):
                    Add(access, SyntaxFactory.ParseExpression($"{access.Expression}.CurrentInfo"), "InvariantInfo → CurrentInfo");
                    break;

                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Invariant", Expression: var target }, ArgumentList.Arguments: [var only] } invariant
                    when target.ToString().EndsWith("FormattableString", StringComparison.Ordinal):
                    Add(invariant, only.Expression, "FormattableString.Invariant → plain interpolation");
                    break;

                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "CompareOrdinal" } compare } ordinal:
                    Add(ordinal, ordinal.WithExpression(compare.WithName(SyntaxFactory.IdentifierName("Compare"))), "string.CompareOrdinal → string.Compare");
                    break;

                case MemberAccessExpressionSyntax { Name.Identifier.Text: "Compare", Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Ordinal", Expression: var comparerType } } comparerCompare
                    when comparerType.ToString() == "StringComparer":
                    Add(comparerCompare, SyntaxFactory.ParseExpression("string.Compare"), "StringComparer.Ordinal.Compare → string.Compare");
                    break;

                case ArgumentSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Ordinal" } ordinalArgument } argument
                    when ordinalArgument.Expression.ToString() is "StringComparer" or "StringComparison"
                    && argument.Parent is ArgumentListSyntax { Parent: InvocationExpressionSyntax call } list
                    && DropsToCulture(call, ordinalArgument.Expression.ToString()):
                    Add(list, list.WithArguments(list.Arguments.Remove(argument)), $"drop {ordinalArgument} from {CalleeName(call)}");
                    break;

                case ArgumentSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Ordinal" } ordinalArgument } argument
                    when ordinalArgument.Expression.ToString() == "StringComparer"
                    && argument.Parent is ArgumentListSyntax { Parent: ObjectCreationExpressionSyntax or ImplicitObjectCreationExpressionSyntax } list
                    && list.Parent!.ToString().Contains("Sorted", StringComparison.Ordinal):
                    Add(list, list.WithArguments(list.Arguments.Remove(argument)), "drop StringComparer.Ordinal from a sorted collection");
                    break;
            }
        }

        return variants;
    }

    /// <summary>Does leaving out the Ordinal argument of this call fall back to a culture-sensitive comparison?</summary>
    private static bool DropsToCulture(InvocationExpressionSyntax call, string kind) =>
        (CalleeName(call), kind) switch
        {
            ("StartsWith" or "EndsWith" or "IndexOf" or "LastIndexOf" or "Compare", "StringComparison") => true,
            (var name, "StringComparer") => OrderingMethods.Contains(name) || name is "ToImmutableSortedSet" or "ToImmutableSortedDictionary",
            _ => false,
        };

    private static string CalleeName(InvocationExpressionSyntax call) =>
        call.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name.Identifier.Text,
            IdentifierNameSyntax name => name.Identifier.Text,
            _ => call.Expression.ToString(),
        };

    private static (SyntaxTree Tree, SemanticModel Model) Compile(string code, string? providedTypes)
    {
        var options = new CSharpParseOptions(LanguageVersion.Latest);
        var tree = CSharpSyntaxTree.ParseText(code, options);
        var trees = new List<SyntaxTree> { tree, CSharpSyntaxTree.ParseText(GlobalUsings, options) };
        if (!string.IsNullOrWhiteSpace(providedTypes))
        {
            trees.Add(CSharpSyntaxTree.ParseText("#nullable enable\n" + providedTypes, options));
        }

        var compilation = CSharpCompilation.Create(
            "Scan", trees, References.Value, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        if (errors.Count > 0)
        {
            throw new InvalidOperationException("The solution doesn't compile: " + string.Join("; ", errors.Take(3)));
        }

        return (tree, compilation.GetSemanticModel(tree));
    }
}
