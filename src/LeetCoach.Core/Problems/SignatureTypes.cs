namespace LeetCoach.Core.Problems;

/// <summary>The parameter and return types a Problem signature may use (spec §6.1).</summary>
public static class SignatureTypes
{
    private static readonly HashSet<string> Scalars = new(StringComparer.Ordinal)
    {
        "int", "long", "double", "bool", "char", "string",
    };

    public static bool IsSupported(string type)
    {
        type = type.Replace(" ", "", StringComparison.Ordinal);
        if (type is "ListNode" or "TreeNode")
        {
            return true;
        }

        if (type.EndsWith("[][]", StringComparison.Ordinal))
        {
            return Scalars.Contains(type[..^4]);
        }

        if (type.EndsWith("[]", StringComparison.Ordinal))
        {
            return Scalars.Contains(type[..^2]);
        }

        if (TryUnwrapList(type, out var inner))
        {
            return Scalars.Contains(inner) || (TryUnwrapList(inner, out var innermost) && Scalars.Contains(innermost));
        }

        return Scalars.Contains(type);
    }

    private static bool TryUnwrapList(string type, out string inner)
    {
        const string prefix = "IList<";
        if (type.StartsWith(prefix, StringComparison.Ordinal) && type.EndsWith('>'))
        {
            inner = type[prefix.Length..^1];
            return true;
        }

        inner = "";
        return false;
    }
}
