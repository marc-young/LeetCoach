using System.Text.Json;
using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;

namespace LeetCoach.Core.Tests;

public sealed class AnswerComparerTests
{
    [Theory]
    [InlineData("1", "1", true)]
    [InlineData("1", "1.0", true)]
    [InlineData("1", "2", false)]
    [InlineData("[1,2,3]", "[1,2,3]", true)]
    [InlineData("[1,2,3]", "[3,2,1]", false)]
    [InlineData("[1,2]", "[1,2,3]", false)]
    [InlineData("\"abc\"", "\"abc\"", true)]
    [InlineData("\"abc\"", "\"ABC\"", false)]
    [InlineData("true", "false", false)]
    [InlineData("null", "[]", false)]
    [InlineData("[[1,2],[3]]", "[[1,2],[3]]", true)]
    [InlineData("9007199254740993", "9007199254740992", false)]
    public void Exact(string expected, string actual, bool equal) =>
        Assert.Equal(equal, Compare(ComparisonMode.Exact, expected, actual));

    [Theory]
    [InlineData("[1,2,3]", "[3,1,2]", true)]
    [InlineData("[1,1,2]", "[1,2,2]", false)]
    [InlineData("[[1,2],[3,4]]", "[[3,4],[1,2]]", true)]
    [InlineData("[[1,2],[3,4]]", "[[4,3],[1,2]]", false)]
    [InlineData("[1,2]", "[1,2,3]", false)]
    public void Unordered_ignores_only_the_outer_order(string expected, string actual, bool equal) =>
        Assert.Equal(equal, Compare(ComparisonMode.Unordered, expected, actual));

    [Theory]
    [InlineData("[[1,2],[3,4]]", "[[4,3],[2,1]]", true)]
    [InlineData("[[1,2],[3,4]]", "[[4,3],[2,2]]", false)]
    [InlineData("[[1,1,2]]", "[[1,2,2]]", false)]
    public void UnorderedDeep_ignores_inner_and_outer_order(string expected, string actual, bool equal) =>
        Assert.Equal(equal, Compare(ComparisonMode.UnorderedDeep, expected, actual));

    [Theory]
    [InlineData("0.1", "0.100001", true)]
    [InlineData("0.1", "0.1001", false)]
    [InlineData("[1.0, 2.0]", "[1.000001, 1.999999]", true)]
    [InlineData("1000000", "1000001", true)]
    public void Tolerance_allows_tiny_numeric_differences(string expected, string actual, bool equal) =>
        Assert.Equal(equal, Compare(ComparisonMode.Tolerance, expected, actual));

    [Fact]
    public void Checker_comparisons_are_not_decided_here() =>
        Assert.Throws<ArgumentException>(() => Compare(ComparisonMode.Checker, "1", "1"));

    private static bool Compare(ComparisonMode mode, string expected, string actual)
    {
        using var e = JsonDocument.Parse(expected);
        using var a = JsonDocument.Parse(actual);
        return AnswerComparer.AreEqual(mode, e.RootElement, a.RootElement);
    }
}
