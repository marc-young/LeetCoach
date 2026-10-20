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

    public static string For(ProblemSignature signature)
    {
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

        var parameters = string.Join(", ", signature.Parameters.Select(p => $"{p.Type} {p.Name}"));
        builder.Append("public class Solution\n{\n");
        builder.Append("    public ").Append(signature.ReturnType).Append(' ')
            .Append(signature.MethodName).Append('(').Append(parameters).Append(")\n");
        builder.Append("    {\n        // Your code here\n    }\n}\n");
        return builder.ToString();
    }
}
