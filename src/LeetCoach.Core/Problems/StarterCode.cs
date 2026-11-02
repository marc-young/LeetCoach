using System.Text;

namespace LeetCoach.Core.Problems;

/// <summary>Builds the code the editor starts with for a Problem.</summary>
public static class StarterCode
{
    private const string ListNodeComment = """
        // Provided for you:
        // public class ListNode {
        //     public int val;
        //     public ListNode? next;
        //     public ListNode(int val = 0, ListNode? next = null);
        // }

        """;

    private const string TreeNodeComment = """
        // Provided for you:
        // public class TreeNode {
        //     public int val;
        //     public TreeNode? left;
        //     public TreeNode? right;
        //     public TreeNode(int val = 0, TreeNode? left = null, TreeNode? right = null);
        // }

        """;

    public static string For(Problem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        return For(problem.Signature, problem.ProvidedTypes);
    }

    /// <param name="providedTypes">The Problem's Provided Types (spec §12.4), shown commented out above the stub, as
    /// <c>ListNode</c> is: they are compiled in by the judge, so declaring them again would be an error.</param>
    public static string For(ProblemSignature signature, string? providedTypes = null)
    {
        ArgumentNullException.ThrowIfNull(signature);
        var builder = new StringBuilder();
        var allTypes = signature.Parameters.Select(p => p.Type).Append(signature.ReturnType).ToList();

        if (allTypes.Any(t => t.Contains("ListNode", StringComparison.Ordinal)))
        {
            builder.AppendLine(ListNodeComment);
        }

        if (allTypes.Any(t => t.Contains("TreeNode", StringComparison.Ordinal)))
        {
            builder.AppendLine(TreeNodeComment);
        }

        if (!string.IsNullOrWhiteSpace(providedTypes))
        {
            builder.Append("// Provided for you:\n");
            foreach (var line in providedTypes.ReplaceLineEndings("\n").Trim('\n').Split('\n'))
            {
                var text = line.TrimEnd();
                builder.Append(text.Length == 0 || text.StartsWith("//", StringComparison.Ordinal) ? "//" + text.TrimStart('/') : "// " + text).Append('\n');
            }

            builder.Append('\n');
        }

        var parameters = string.Join(", ", signature.Parameters.Select(p => $"{p.Type} {p.Name}"));
        builder.Append("public class Solution\n{\n");
        builder.Append("    public ").Append(signature.ReturnType).Append(' ')
            .Append(signature.MethodName).Append('(').Append(parameters).Append(")\n");
        builder.Append("    {\n        // Your code here\n    }\n}\n");
        return builder.ToString();
    }
}
