namespace LeetCoach.Core.Problems;

/// <summary>
/// The parameter and return types a Problem signature may use (spec §6.1, widened by §12.4). The grammar is:
/// <code>
/// type   := scalar | scalar? | Provided | Provided? | ListNode | TreeNode | type[] | IList&lt;type&gt;
///         | IEnumerable&lt;type&gt; | Dictionary&lt;key, type&gt;
/// scalar := int | long | double | decimal | bool | char | string
/// key    := string | int | long | char
/// </code>
/// <c>ListNode</c> and <c>TreeNode</c> only stand alone, as in v1, and at most <see cref="MaxNesting"/> collections nest.
/// <c>Provided</c> is the name of one of the Problem's Provided Types.
/// </summary>
public static class SignatureTypes
{
    /// <summary>
    /// Two levels, as v1 allowed (<c>int[][]</c>, <c>IList&lt;IList&lt;int&gt;&gt;</c>): enough for
    /// <c>Dictionary&lt;string, int[]&gt;</c> or <c>IEnumerable&lt;Order[]&gt;</c>; deeper shapes are hard to read in a Test Case.
    /// </summary>
    public const int MaxNesting = 2;

    private static readonly HashSet<string> Scalars = new(StringComparer.Ordinal)
    {
        "int", "long", "double", "decimal", "bool", "char", "string",
    };

    private static readonly HashSet<string> Keys = new(StringComparer.Ordinal) { "string", "int", "long", "char" };

    private static readonly IReadOnlySet<string> NoProvidedTypes = new HashSet<string>();

    public static bool IsSupported(string type) => IsSupported(type, NoProvidedTypes);

    /// <param name="providedTypes">The names of the Problem's Provided Types (spec §12.4).</param>
    public static bool IsSupported(string type, IReadOnlySet<string> providedTypes)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(providedTypes);
        type = type.Replace(" ", "", StringComparison.Ordinal);
        return type is "ListNode" or "TreeNode" || IsValue(type, providedTypes, MaxNesting);
    }

    /// <summary>A type a Provided Type's member may have: anything supported except the linked list and tree.</summary>
    public static bool IsSupportedMember(string type, IReadOnlySet<string> providedTypes)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(providedTypes);
        return IsValue(type.Replace(" ", "", StringComparison.Ordinal), providedTypes, MaxNesting);
    }

    /// <summary>Whether the type mentions one of the Provided Types, so the starter code should show them.</summary>
    public static bool Mentions(string type, IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(names);
        var tokens = type.Split(['<', '>', ',', '[', ']', '?', ' '], StringSplitOptions.RemoveEmptyEntries);
        return names.Any(name => tokens.Contains(name, StringComparer.Ordinal));
    }

    private static bool IsValue(string type, IReadOnlySet<string> provided, int depth)
    {
        if (type.Length == 0 || depth < 0)
        {
            return false;
        }

        if (type.EndsWith('?'))
        {
            // Only a leaf can be nullable; `int[]?` adds nothing a null array doesn't already say.
            var inner = type[..^1];
            return Scalars.Contains(inner) || provided.Contains(inner);
        }

        if (Scalars.Contains(type) || provided.Contains(type))
        {
            return true;
        }

        if (type.EndsWith("[]", StringComparison.Ordinal))
        {
            return IsValue(type[..^2], provided, depth - 1);
        }

        if (TryUnwrap(type, "IList<", out var arguments) || TryUnwrap(type, "IEnumerable<", out arguments))
        {
            return arguments is [var item] && IsValue(item, provided, depth - 1);
        }

        if (TryUnwrap(type, "Dictionary<", out arguments))
        {
            return arguments is [var key, var value] && Keys.Contains(key) && IsValue(value, provided, depth - 1);
        }

        return false;
    }

    /// <summary>Splits <c>Name&lt;A, B&gt;</c> into its type arguments, respecting nested angle brackets.</summary>
    private static bool TryUnwrap(string type, string prefix, out List<string> arguments)
    {
        arguments = [];
        if (!type.StartsWith(prefix, StringComparison.Ordinal) || !type.EndsWith('>'))
        {
            return false;
        }

        var body = type[prefix.Length..^1];
        var depth = 0;
        var start = 0;
        for (var i = 0; i < body.Length; i++)
        {
            switch (body[i])
            {
                case '<':
                    depth++;
                    break;
                case '>':
                    if (--depth < 0)
                    {
                        return false;
                    }

                    break;
                case ',' when depth == 0:
                    arguments.Add(body[start..i]);
                    start = i + 1;
                    break;
            }
        }

        if (depth != 0)
        {
            return false;
        }

        arguments.Add(body[start..]);
        return true;
    }
}
