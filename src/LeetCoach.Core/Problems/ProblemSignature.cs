namespace LeetCoach.Core.Problems;

public sealed record SignatureParameter(string Name, string Type);

/// <summary>The method a solution implements on <c>public class Solution</c>.</summary>
public sealed record ProblemSignature
{
    /// <summary>
    /// The signature every SQL Problem stores (spec §13.1). A SQL answer is a query, not a method, so there is nothing to
    /// describe; a fixed value keeps <see cref="Problem.Signature"/> required for the C# Problem Sets.
    /// </summary>
    public static ProblemSignature SqlQuery { get; } = new() { MethodName = "Query", ReturnType = "table", Parameters = [] };

    public required string MethodName { get; init; }

    /// <summary>A supported type (see <see cref="SignatureTypes"/>) or <c>void</c>.</summary>
    public required string ReturnType { get; init; }

    public required IReadOnlyList<SignatureParameter> Parameters { get; init; }

    /// <summary>For a <c>void</c> method that modifies an argument in place: the index of that argument.</summary>
    public int? OutputParameterIndex { get; init; }

    public bool Equals(ProblemSignature? other) =>
        other is not null
        && MethodName == other.MethodName
        && ReturnType == other.ReturnType
        && OutputParameterIndex == other.OutputParameterIndex
        && Parameters.SequenceEqual(other.Parameters);

    public override int GetHashCode() => HashCode.Combine(MethodName, ReturnType, OutputParameterIndex, Parameters.Count);

    /// <summary>Returns what is wrong with this signature, or an empty list when it is valid.</summary>
    public IReadOnlyList<string> Validate() => Validate(new HashSet<string>());

    /// <param name="providedTypes">The names of the Problem's Provided Types, which the signature may use (spec §12.4).</param>
    public IReadOnlyList<string> Validate(IReadOnlySet<string> providedTypes)
    {
        ArgumentNullException.ThrowIfNull(providedTypes);
        var errors = new List<string>();
        if (!IsIdentifier(MethodName))
        {
            errors.Add($"'{MethodName}' is not a valid method name.");
        }

        if (ReturnType != "void" && !SignatureTypes.IsSupported(ReturnType, providedTypes))
        {
            errors.Add($"Return type '{ReturnType}' is not supported.");
        }

        foreach (var parameter in Parameters)
        {
            if (!IsIdentifier(parameter.Name))
            {
                errors.Add($"'{parameter.Name}' is not a valid parameter name.");
            }

            if (!SignatureTypes.IsSupported(parameter.Type, providedTypes))
            {
                errors.Add($"Parameter type '{parameter.Type}' is not supported.");
            }
        }

        if (ReturnType == "void")
        {
            if (OutputParameterIndex is not { } index || index < 0 || index >= Parameters.Count)
            {
                errors.Add("A void method must name the parameter it modifies (OutputParameterIndex).");
            }
        }
        else if (OutputParameterIndex is not null)
        {
            errors.Add("OutputParameterIndex is only allowed for void methods.");
        }

        if (Parameters.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != Parameters.Count)
        {
            errors.Add("Parameter names must be unique.");
        }

        return errors;
    }

    private static bool IsIdentifier(string value) =>
        value.Length > 0
        && (char.IsLetter(value[0]) || value[0] == '_')
        && value.All(c => char.IsLetterOrDigit(c) || c == '_');
}
