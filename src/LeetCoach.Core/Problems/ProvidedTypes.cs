using System.Reflection;
using System.Text;

namespace LeetCoach.Core.Problems;

/// <summary>One member of a Provided Type: a positional record parameter.</summary>
public sealed record ProvidedMember(string Type, string Name);

/// <summary>A positional record a Problem declares for its signature (spec §12.4).</summary>
public sealed record ProvidedRecord(string Name, IReadOnlyList<ProvidedMember> Members);

/// <summary>The result of reading a Problem's <see cref="Problem.ProvidedTypes"/> source.</summary>
public sealed record ProvidedTypesParse(IReadOnlyList<ProvidedRecord> Records, IReadOnlyList<string> Errors)
{
    public IReadOnlySet<string> Names => Records.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
}

/// <summary>
/// Reads and checks Provided Types source (spec §12.4). Only positional records are allowed:
/// <c>public record Employee(string Name, string Department, decimal Salary);</c>, optionally <c>sealed</c>, with
/// <c>//</c> comments between declarations. Core has no compiler, so this is a small strict parser of its own: anything
/// it doesn't recognise is refused, rather than handed to Roslyn to fail later as "the test data didn't compile".
/// </summary>
public static class ProvidedTypes
{
    public const int MaxSourceLength = 4_000;
    public const int MaxRecords = 10;
    public const int MaxMembers = 12;

    /// <summary>Names the judge or the starter code already use.</summary>
    private static readonly HashSet<string> ReservedNames = new(StringComparer.Ordinal) { "Solution", "ListNode", "TreeNode" };

    /// <summary>Members a record already has, which a positional parameter of the same name would collide with.</summary>
    private static readonly HashSet<string> ReservedMembers = new(StringComparer.Ordinal)
    {
        "EqualityContract", "Equals", "GetHashCode", "ToString", "GetType", "Deconstruct", "PrintMembers", "MemberwiseClone", "Finalize",
    };

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
        "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
        "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
        "long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected",
        "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string",
        "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort",
        "using", "virtual", "void", "volatile", "while", "record", "var", "dynamic", "required", "init", "file", "scoped",
    };

    /// <summary>
    /// Public type names in the namespaces every solution imports (the compiler's global usings). A Provided Type of the
    /// same name would silently shadow the framework's for the user's whole file, so <c>Version</c> or <c>Range</c> is refused.
    /// </summary>
    private static readonly Lazy<HashSet<string>> FrameworkNames = new(() =>
    {
        string[] namespaces = ["System", "System.Collections.Generic", "System.Linq", "System.Text"];
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var assembly in new[] { typeof(object).Assembly, typeof(Enumerable).Assembly, typeof(List<>).Assembly, typeof(StringBuilder).Assembly, typeof(LinkedList<>).Assembly }.Distinct())
        {
            Type[] types;
            try
            {
                types = assembly.GetExportedTypes();
            }
            catch (Exception ex) when (ex is ReflectionTypeLoadException or NotSupportedException)
            {
                continue;
            }

            foreach (var type in types.Where(t => t.Namespace is { } ns && namespaces.Contains(ns)))
            {
                var tick = type.Name.IndexOf('`', StringComparison.Ordinal);
                names.Add(tick < 0 ? type.Name : type.Name[..tick]);
            }
        }

        return names;
    });

    /// <summary>Parses and checks the source. Null or blank source is no Provided Types at all, which is valid.</summary>
    public static ProvidedTypesParse Parse(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return new ProvidedTypesParse([], []);
        }

        if (source.Length > MaxSourceLength)
        {
            return new ProvidedTypesParse([], [$"Provided Types are limited to {MaxSourceLength:N0} characters."]);
        }

        var errors = new List<string>();
        var records = new List<ProvidedRecord>();
        if (Tokenize(source, errors) is { } tokens)
        {
            ParseRecords(tokens, records, errors);
        }

        if (errors.Count == 0)
        {
            Check(records, errors);
        }

        return new ProvidedTypesParse(errors.Count == 0 ? records : [], errors);
    }

    private static void Check(List<ProvidedRecord> records, List<string> errors)
    {
        if (records.Count == 0)
        {
            errors.Add("Provided Types must declare at least one record.");
            return;
        }

        if (records.Count > MaxRecords)
        {
            errors.Add($"A problem has at most {MaxRecords} Provided Types.");
        }

        var names = records.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var duplicate in records.GroupBy(r => r.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            errors.Add($"Provided Type `{duplicate.Key}` is declared more than once.");
        }

        foreach (var record in records)
        {
            if (ReservedNames.Contains(record.Name))
            {
                errors.Add($"Provided Type `{record.Name}` clashes with a type the judge provides.");
            }
            else if (FrameworkNames.Value.Contains(record.Name))
            {
                errors.Add($"Provided Type `{record.Name}` would hide .NET's own `{record.Name}` from the solution; choose another name.");
            }

            if (record.Members.Count == 0)
            {
                errors.Add($"Provided Type `{record.Name}` needs at least one member.");
            }

            if (record.Members.Count > MaxMembers)
            {
                errors.Add($"Provided Type `{record.Name}` has more than {MaxMembers} members.");
            }

            // Members become camelCase JSON properties, so `Name` and `name` would be the same property.
            foreach (var clash in record.Members.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                errors.Add($"Provided Type `{record.Name}` has more than one member called `{clash.Key}` (names are matched ignoring case).");
            }

            foreach (var member in record.Members)
            {
                if (member.Name == record.Name || ReservedMembers.Contains(member.Name))
                {
                    errors.Add($"`{record.Name}.{member.Name}` can't be used as a member name.");
                }

                if (!SignatureTypes.IsSupportedMember(member.Type, names))
                {
                    errors.Add($"`{record.Name}.{member.Name}` has type `{member.Type}`, which isn't supported.");
                }
            }
        }
    }

    // A token is an identifier or one punctuation character; comments and whitespace are dropped.
    private static List<string>? Tokenize(string source, List<string> errors)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                while (i < source.Length && source[i] != '\n')
                {
                    i++;
                }
            }
            else if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] == '_'))
                {
                    i++;
                }

                tokens.Add(source[start..i]);
            }
            // Braces are read so the parser can say "bodies aren't allowed", rather than "`{` isn't expected".
            else if ("()<>[],;?{}".Contains(c, StringComparison.Ordinal))
            {
                tokens.Add(c.ToString());
                i++;
            }
            else
            {
                errors.Add($"Provided Types may only contain positional record declarations; `{c}` isn't expected there.");
                return null;
            }
        }

        return tokens;
    }

    private static void ParseRecords(List<string> tokens, List<ProvidedRecord> records, List<string> errors)
    {
        var i = 0;
        while (i < tokens.Count && errors.Count == 0)
        {
            // `public` is required: Solution's public method takes and returns these types, and C# refuses a public method
            // with a less accessible parameter type (CS0051), which the user would see as an error in their own code.
            if (At(tokens, i) != "public")
            {
                errors.Add($"Expected `public record Name(...)`; found `{At(tokens, i)}`. Only public positional records are allowed.");
                return;
            }

            i++;
            if (At(tokens, i) == "sealed")
            {
                i++;
            }

            if (At(tokens, i) != "record")
            {
                errors.Add($"Expected `record` after `public`; found `{At(tokens, i) ?? "the end"}`. Only positional records are allowed.");
                return;
            }

            i++;
            var name = At(tokens, i);
            if (!IsName(name))
            {
                errors.Add($"Expected a record name after `record`, found `{name ?? "the end"}`.");
                return;
            }

            i++;
            if (At(tokens, i) != "(")
            {
                errors.Add($"Record `{name}` must be positional: `record {name}(Type Member, ...);`.");
                return;
            }

            i++;
            var members = new List<ProvidedMember>();
            while (At(tokens, i) != ")")
            {
                if (ParseMember(tokens, ref i, name!, errors) is not { } member)
                {
                    return;
                }

                members.Add(member);
                if (At(tokens, i) == ",")
                {
                    i++;
                    if (At(tokens, i) == ")")
                    {
                        errors.Add($"Record `{name}` has a member that isn't `Type Name` after its last `,`.");
                        return;
                    }
                }
                else if (At(tokens, i) != ")")
                {
                    errors.Add($"Record `{name}`: expected `,` or `)` after member `{member.Name}`.");
                    return;
                }
            }

            i++;
            if (At(tokens, i) != ";")
            {
                errors.Add($"Record `{name}` must end with `;` straight after its members: bodies aren't allowed.");
                return;
            }

            i++;
            records.Add(new ProvidedRecord(name!, members));
        }
    }

    /// <summary>Reads <c>Type Name</c>: every token up to a top-level <c>,</c> or <c>)</c>, the last one being the name.</summary>
    private static ProvidedMember? ParseMember(List<string> tokens, ref int i, string record, List<string> errors)
    {
        var parts = new List<string>();
        var depth = 0;
        while (At(tokens, i) is { } token && !(depth == 0 && token is "," or ")"))
        {
            if (token is ";" or "(" or "{" or "}")
            {
                break;
            }

            depth += token switch { "<" => 1, ">" => -1, _ => 0 };
            parts.Add(token);
            i++;
        }

        if (parts.Count < 2 || !IsName(parts[^1]) || depth != 0)
        {
            errors.Add($"Record `{record}` has a member that isn't `Type Name`.");
            return null;
        }

        var type = new StringBuilder();
        foreach (var part in parts.Take(parts.Count - 1))
        {
            type.Append(part);
            if (part == ",")
            {
                type.Append(' ');
            }
        }

        return new ProvidedMember(type.ToString(), parts[^1]);
    }

    private static string? At(List<string> tokens, int i) => i < tokens.Count ? tokens[i] : null;

    private static bool IsName(string? token) =>
        token is { Length: > 0 } && (char.IsLetter(token[0]) || token[0] == '_') && !Keywords.Contains(token);
}
