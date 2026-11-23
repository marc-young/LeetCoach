using LeetCoach.Core.Problems;

namespace LeetCoach.Web.Services;

/// <summary>How a Draft Problem's Test Cases are described, shared by its view and its edit form.</summary>
public static class TestCaseText
{
    /// <summary>The Test Case's kind as the Drafts UI names it: Large, Hidden or Visible.</summary>
    public static string KindOf(TestCase testCase) => testCase.IsLarge ? "Large" : testCase.IsHidden ? "Hidden" : "Visible";

    /// <summary>The text cut to its first 300 characters, so a long JSON value doesn't swamp the page.</summary>
    public static string Truncate(string? text) =>
        text is null ? "" : text.Length <= 300 ? text : string.Concat(text.AsSpan(0, 300), "…");
}
