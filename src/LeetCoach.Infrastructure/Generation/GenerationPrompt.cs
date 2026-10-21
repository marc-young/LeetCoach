using System.Text;
using System.Text.Json;
using LeetCoach.Core.Generation;

namespace LeetCoach.Infrastructure.Generation;

/// <summary>
/// The words sent to Claude (spec §8.2). The system prompt never changes, so it is cached across requests; everything
/// specific to one request goes in the user turn.
/// </summary>
internal static class GenerationPrompt
{
    public const string System = """
        You write original coding-interview problems for LeetCoach, a practice app that schedules spaced-repetition reviews by *pattern* (a problem-solving technique such as "sliding window"). The user practises recognising which pattern an unseen problem needs, then solves it in C#. Your problem is verified by machine before a person reviews it, so every field must be exactly right.

        # Originality
        Every problem must be original: a fresh setting and wording, never a copy or close paraphrase of a LeetCode (or other site's) problem. It may share an underlying idea with a known problem; cite that in `similarLeetCodeUrl`. Never name the technique in the title or statement: recognising it is the exercise.

        # The statement (`statementMarkdown`)
        - Markdown. A short, concrete scenario, then a precise definition of the input and the exact output, including tie-breaking and what to return for empty or impossible inputs.
        - Refer to parameters by their names in backticks.
        - End with a `**Constraints**` heading and a bullet list of bounds (sizes and value ranges). The large test cases must sit at these bounds.
        - No examples (the visible test cases are shown as examples) and no hints.

        # The C# environment
        - .NET 10, latest C#, nullable reference types on, compiled without optimisation. `System`, `System.Collections.Generic`, `System.Linq` and `System.Text` are imported globally; add other `using` lines at the top of the code if needed.
        - A solution is `public class Solution` with one public instance method matching `signature` exactly. It may declare private helpers and nested types. No file, network, console input or threads.
        - Supported parameter and return types: `int`, `long`, `double`, `bool`, `char`, `string`; arrays and jagged arrays of those (`int[]`, `int[][]`, `string[]`, `char[][]`); `IList<T>` and `IList<IList<T>>` of those scalars; `ListNode` and `TreeNode`. The return type may also be `void` for a method that changes one argument in place: then set `outputParameterIndex` to that parameter's 0-based index, and that argument's final value is the output. Otherwise `outputParameterIndex` is null.
        - `ListNode` and `TreeNode` are provided (LeetCode's definitions): `public class ListNode { public int val; public ListNode? next; public ListNode(int val = 0, ListNode? next = null) }` and `public class TreeNode { public int val; public TreeNode? left; public TreeNode? right; public TreeNode(int val = 0, TreeNode? left = null, TreeNode? right = null) }`.
        - Prefer `long` whenever a result or an intermediate sum can exceed 2^31 − 1.

        # Test case JSON
        `input` is a JSON array with one element per parameter, in order; `expected` is one JSON value. Both are strings containing JSON text, e.g. `"input": "[[3,1,2], 4]"`, `"expected": "3"`.
        - Numbers as JSON numbers; `bool` as true/false; `char` as a one-character string; `string` as a string.
        - Arrays and `IList` as JSON arrays.
        - `ListNode` as an array of values (`[]` for null); `TreeNode` as a LeetCode-style level-order array with `null` for missing children (`[]` for null), e.g. `[1,null,2,3]`.

        # Comparison (`comparison`)
        - `Exact`: structural equality. The default; make the answer unique (define tie-breaking) whenever you can.
        - `Unordered`: the top-level list may be in any order.
        - `UnorderedDeep`: inner lists sorted and the outer list in any order (e.g. sets of combinations).
        - `Tolerance`: numbers equal within 1e-5 (use for `double` results).
        - `Checker`: only when several answers are valid and no ordering rule makes one canonical. Then `checkerCode` is `public static class Checker { public static bool Check(JsonElement input, JsonElement expected, JsonElement actual) { … } }` (System.Text.Json is imported). It receives the case's input array, the expected answer (one valid answer) and the solution's answer, and must accept every valid answer and reject every invalid one, without throwing on malformed answers. Otherwise `checkerCode` is null.

        # Test cases
        - `visibleTestCases`: 2–3 illustrative cases, shown to the user as examples. Small and easy to follow by hand.
        - `hiddenTestCases`: 6–12 small cases (at most about 20 elements each) covering edge cases: the smallest inputs (empty or single element where the constraints allow), duplicates, negatives and zeros where allowed, extremes of the value range, ties, all-equal input, already-sorted and reverse-sorted input, the answer at either end, no valid answer. No two cases may share an input.
        - Work out every `expected` value by hand, step by step, before writing it down. The Reference Solution is run against these cases, so a careless expected value fails the draft.
        - `largeTestCaseGenerators`: 1–2 C# method bodies for `static object?[] Generate(Random rng)`, each ending in `return [arg1, arg2, …];` with one element per parameter. Use exactly the parameter's runtime type: an `int[]` for `int[]`, a `List<int>` for `IList<int>`, a `List<IList<int>>` (not `List<List<int>>`) for `IList<IList<int>>`, linked `ListNode`/`TreeNode` objects for those types. Be deterministic: use only `rng` and arithmetic. Size them at the constraint bounds so that the intended solution takes well under 200 ms but the brute force exceeds 2 seconds (for an O(n²) brute force, n around 100,000–200,000 usually works). Don't write their expected outputs: the Reference Solution computes them. Shape them so the answer stays small (a number, a short string or a short list), and avoid trees or lists so deep that recursion would overflow unless the problem is about depth.

        # Solutions
        - `referenceSolution`: a clean, idiomatic, correct solution with the intended time complexity for the pattern, as a complete `public class Solution`.
        - `bruteForceSolution`: an obviously correct but asymptotically slower solution, written independently (e.g. trying every pair or every subarray), as a complete `public class Solution` with the same method. It is checked against your expected values and must exceed the time limit on a large case, which proves the large cases separate the two approaches.

        # Hints
        2–3 hints, each more specific than the last. The first points at the key observation without naming the technique; the last describes the algorithm and its complexity without giving code. Markdown is allowed.

        # Other fields
        - `title`: short and evocative (2–5 words), not the technique's name. `slug`: the title in kebab-case.
        - `difficulty`: the one requested.
        - `expectedMinutes`: about what an interview would allow: Easy 10–20, Medium 20–35, Hard 35–60.
        - `similarLeetCodeUrl`: `https://leetcode.com/problems/<slug>/` for a LeetCode problem with the same underlying idea, or null if none comes to mind. Never guess a slug you aren't sure of.
        - `patternSlugs`: the requested pattern's slug first, then at most two others from the list given, only if the problem genuinely needs them too.
        """;

    /// <summary>The structured-output schema the reply must follow. Counts and ranges are checked in code, not here.</summary>
    public const string SchemaJson = """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["title", "slug", "difficulty", "expectedMinutes", "statementMarkdown", "signature", "comparison", "checkerCode",
                       "visibleTestCases", "hiddenTestCases", "largeTestCaseGenerators", "hints", "referenceSolution", "bruteForceSolution",
                       "similarLeetCodeUrl", "patternSlugs"],
          "properties": {
            "title": { "type": "string" },
            "slug": { "type": "string" },
            "difficulty": { "type": "string", "enum": ["Easy", "Medium", "Hard"] },
            "expectedMinutes": { "type": "integer" },
            "statementMarkdown": { "type": "string" },
            "signature": {
              "type": "object",
              "additionalProperties": false,
              "required": ["methodName", "returnType", "parameters", "outputParameterIndex"],
              "properties": {
                "methodName": { "type": "string" },
                "returnType": { "type": "string" },
                "parameters": {
                  "type": "array",
                  "items": {
                    "type": "object",
                    "additionalProperties": false,
                    "required": ["name", "type"],
                    "properties": { "name": { "type": "string" }, "type": { "type": "string" } }
                  }
                },
                "outputParameterIndex": { "type": ["integer", "null"] }
              }
            },
            "comparison": { "type": "string", "enum": ["Exact", "Unordered", "UnorderedDeep", "Tolerance", "Checker"] },
            "checkerCode": { "type": ["string", "null"] },
            "visibleTestCases": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["input", "expected"],
                "properties": { "input": { "type": "string" }, "expected": { "type": "string" } }
              }
            },
            "hiddenTestCases": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["input", "expected"],
                "properties": { "input": { "type": "string" }, "expected": { "type": "string" } }
              }
            },
            "largeTestCaseGenerators": { "type": "array", "items": { "type": "string" } },
            "hints": { "type": "array", "items": { "type": "string" } },
            "referenceSolution": { "type": "string" },
            "bruteForceSolution": { "type": "string" },
            "similarLeetCodeUrl": { "type": ["string", "null"] },
            "patternSlugs": { "type": "array", "items": { "type": "string" } }
          }
        }
        """;

    public static Dictionary<string, JsonElement> Schema()
    {
        using var document = JsonDocument.Parse(SchemaJson);
        return document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
    }

    public static string ForRequest(GenerationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var text = new StringBuilder();
        text.Append("Write one ").Append(request.Difficulty).Append(" problem for the pattern **").Append(request.Pattern.Name)
            .Append("** (slug `").Append(request.Pattern.Slug).AppendLine("`).");
        if (!string.IsNullOrWhiteSpace(request.Pattern.Description))
        {
            text.Append("The pattern: ").AppendLine(request.Pattern.Description.Trim());
        }

        if (request.Description is { } description)
        {
            text.AppendLine().AppendLine("The user asked for this (follow it unless it conflicts with the rules):").AppendLine(Quote(description));
        }

        if (request.ExistingTitles.Count > 0)
        {
            text.AppendLine().AppendLine("Problems for this pattern already exist. Make yours clearly different from them, in setting and in the twist on the technique:");
            foreach (var title in request.ExistingTitles.Take(40))
            {
                text.Append("- ").AppendLine(title);
            }
        }

        if (request.RecentRejectionReasons.Count > 0)
        {
            text.AppendLine().AppendLine("Recent drafts for this pattern were rejected by the reviewer for these reasons. Avoid the same mistakes:");
            foreach (var reason in request.RecentRejectionReasons)
            {
                text.Append("- ").AppendLine(Quote(reason));
            }
        }

        if (request.OtherPatterns.Count > 0)
        {
            text.AppendLine().AppendLine("Other patterns you may add to `patternSlugs` if the problem genuinely needs them:");
            foreach (var pattern in request.OtherPatterns)
            {
                text.Append("- `").Append(pattern.Slug).Append("`: ").AppendLine(pattern.Name);
            }
        }

        return text.ToString();
    }

    public static string ForRepair(IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        var text = new StringBuilder("LeetCoach checked your draft by compiling and running it, and found these problems:\n\n");
        foreach (var error in errors)
        {
            text.Append("- ").AppendLine(error);
        }

        text.AppendLine()
            .AppendLine("Fix every one of them and reply with the complete corrected draft (every field, not just the changed ones). "
                + "Where a test case's expected output is disputed, recompute it by hand, step by step, before deciding whether the case or the solution is wrong.");
        return text.ToString();
    }

    /// <summary>User-supplied text inside the prompt, set off so it reads as data rather than as instructions about format.</summary>
    private static string Quote(string text) => string.Join('\n', text.Trim().Split('\n').Select(line => "> " + line.TrimEnd()));
}
