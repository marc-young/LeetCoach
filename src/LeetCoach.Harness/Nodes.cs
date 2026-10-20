// ListNode and TreeNode match LeetCode's C# definitions (global namespace, lowercase public fields),
// so solutions written for LeetCode compile unchanged.
#pragma warning disable CA1050 // Declare types in namespaces
#pragma warning disable CA1051 // Do not declare visible instance fields
#pragma warning disable IDE1006 // Naming styles

public class ListNode
{
    public int val;
    public ListNode? next;

    public ListNode(int val = 0, ListNode? next = null)
    {
        this.val = val;
        this.next = next;
    }
}

public class TreeNode
{
    public int val;
    public TreeNode? left;
    public TreeNode? right;

    public TreeNode(int val = 0, TreeNode? left = null, TreeNode? right = null)
    {
        this.val = val;
        this.left = left;
        this.right = right;
    }
}
