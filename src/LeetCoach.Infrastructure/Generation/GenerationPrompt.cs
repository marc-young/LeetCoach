using System.Text;
using System.Text.Json;
using LeetCoach.Core.Generation;
using LeetCoach.Core.Problems;

namespace LeetCoach.Infrastructure.Generation;

/// <summary>
/// The words sent to Claude (spec §8.2). Each Verification Profile has its own system prompt and draft schema (spec §12.7):
/// <see cref="System"/> and <see cref="SchemaJson"/> for Algorithmic, <see cref="FluencySystem"/> and
/// <see cref="FluencySchemaJson"/> for Fluency. A system prompt never changes, so it is cached across requests; everything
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


    /// <summary>
    /// The Fluency profile's system prompt (spec §12.3–§12.7): no large cases and no Brute Force; Answer Rules, a Plain
    /// Solution, Provided Types and sequence objects instead.
    /// </summary>
    public const string FluencySystem = """
        You write original C# LINQ exercises for LeetCoach, a practice app that schedules spaced-repetition reviews by *pattern*. In this problem set a pattern is a choice of query operators (for example, a left join is `GroupJoin` with `DefaultIfEmpty`). The user reads a short scenario, recognises which operators express the answer, and writes it idiomatically in C#. Your problem is verified by machine before a person reviews it, so every field must be exactly right.

        # Originality
        Every problem must be original: a fresh, concrete scenario (a library's loans, a warehouse's stock, a league's fixtures…) and fresh wording, never a copy or close paraphrase of a tutorial or exercise site. Pose a need that calls for the pattern's operators rather than an instruction to use them ("use `GroupBy`"): recognising the operators is the exercise, so never name an operator or the pattern in the title or the statement.

        # The statement (`statementMarkdown`)
        - Markdown. A short scenario, then exactly what to return: the order of the result (with tie-breaking), and what happens with duplicates, empty input, `null` elements or members, and letter case. Comparisons are ordinal and case-sensitive unless the statement says otherwise.
        - Refer to parameters by their names in backticks, and to record members by their names.
        - When a test case limits how a sequence is read (see sequence objects below), the statement must say so, e.g. "`readings` can be enumerated only once" or "return a lazy sequence: `events` mustn't be read until the result is enumerated". A hidden case may never fail a limit the statement doesn't mention.
        - End with a `**Constraints**` heading and a bullet list of bounds: small sizes (at most about 100 elements) and value ranges.
        - No examples (the visible test cases are shown as examples), no hints, and don't restate the Answer Rules: they are listed under the statement from `answerRules`.

        # The C# environment
        - .NET 10, latest C#, nullable reference types on, compiled without optimisation. `System`, `System.Collections.Generic`, `System.Linq` and `System.Text` are imported globally; add other `using` lines at the top of the code if needed.
        - A solution is `public class Solution` with one public instance method matching `signature` exactly. It may declare private helpers and nested types. No file, network, console input or threads (so no PLINQ).
        - Supported types:
          - scalars: `int`, `long`, `double`, `decimal`, `bool`, `char`, `string`, and their nullable forms (`int?`, `string?`);
          - collections of a supported type: `T[]`, `IList<T>`, `IEnumerable<T>`, and `Dictionary<K, V>` with `K` one of `string`, `int`, `long`, `char`; nested at most two levels (`int[][]`, `Dictionary<string, int[]>`, `IEnumerable<Employee>`);
          - Provided Types (below), and `T?` of one.
        - Not supported: value tuples, `ILookup`, `IGrouping`, `HashSet`, `List<T>` in a signature (use `IList<T>`), `ListNode`, `TreeNode`, `void`. `outputParameterIndex` is always null.
        - Use `decimal` for money. Prefer `IEnumerable<T>` for an input sequence and for a result that can be produced lazily.

        # Provided Types (`providedTypes`)
        - When the data has structure, declare positional records, one per line: `public record Employee(string Name, string Department, decimal Salary);`. Only `public record Name(Type Member, …);` (optionally `sealed`) and `//` comment lines are allowed: no bodies, no classes, no enums.
        - Members use the supported types, including other Provided Types and nullable forms such as `string?`. Use PascalCase, and names that don't clash with `Solution`, `ListNode`, `TreeNode` or a type in the imported namespaces (so not `Version`, `Index`, `Range`, `Tuple`, `Action`, `Attribute`).
        - Return a record for a compound result (a value tuple isn't supported, and a record reads better in feedback).
        - They are compiled together with the solution, so solutions use them and never declare them again.
        - `providedTypes` is null when the signature uses no records.

        # Test case JSON
        `input` is a JSON array with one element per parameter, in order; `expected` is one JSON value. Both are strings containing JSON text, e.g. `"input": "[[3,1,2], 4]"`, `"expected": "3"`.
        - Numbers as JSON numbers (`decimal` too; it is compared by value, so `150` equals `150.00`); `bool` as true/false; `char` as a one-character string; `string` as a string; `null` for a null value.
        - Arrays, `IList` and `IEnumerable` as JSON arrays. A returned `IEnumerable<T>` is enumerated once by the judge and compared as an array.
        - `Dictionary<K, V>` as a JSON object whose keys are the keys' invariant text (`{"7": "seven"}` for an `int` key). Key order never matters.
        - A Provided Type as a JSON object with one camelCase property per member, every member given (`null` where the member's type allows it) and no other properties: `{"name": "Ann", "department": "IT", "salary": 5200}`.

        # Sequence objects
        An `IEnumerable<T>` *parameter* (never a nested value or the result) may be given a sequence object instead of a plain array. It records how the solution reads the sequence, so a case can test the behaviour LINQ is about, not only the answer. Its properties:
        - `items`: the elements; or `cycle`: elements repeated forever (non-empty, and then `maxRead` is required). Exactly one of the two.
        - `maxPasses`: how many times the sequence may be enumerated (`1` = once; `Count()` followed by `Where(…)` is two).
        - `maxRead`: how many elements may be read in total, e.g. to show the solution stops as soon as it knows the answer.
        - `deferred`: `true` when the method must not read the sequence until its result is enumerated. Only for a method returning `IEnumerable<T>`.
        Limits are whole numbers, at least 0, and no other properties are allowed. Breaking a limit fails the case, even with the right answer. Example input: `[{"items": [3, 1, 2], "maxPasses": 1}, 2]`.
        Use them where the pattern is about how input is consumed: a Deferred execution problem needs them (a lazy result with `deferred`, a single pass with `maxPasses: 1`, early exit with `cycle` and `maxRead`). Elsewhere, a few `maxPasses: 1` cases are a good addition when the natural answer reads its input once. Your Reference Solution and Plain Solution must both respect every limit.

        # Answer Rules (`answerRules`)
        At least one, chosen from:
        - `NoLoops`: no `for`, `foreach`, `while`, `do` or `goto` anywhere in the code. The usual choice, and almost always included.
        - `SingleExpression`: the method being solved is one expression (`=> …`, or a body that is a single `return`); helpers may have bodies.
        - `QuerySyntax`: the answer uses a query expression (`from … in … select …`). Good for joins and grouping, where query syntax reads well.
        - `MethodSyntax`: the answer uses no query expression.
        Never both `QuerySyntax` and `MethodSyntax`. Choose rules that the obvious loop-based answer breaks.

        # Comparison (`comparison`)
        - `Exact`: structural equality, so a result's order matters. The default; define the order in the statement whenever you can.
        - `Unordered`: the top-level list may be in any order. Use it when the statement deliberately leaves the order open.
        - `UnorderedDeep`: inner lists sorted and the outer list in any order.
        - `Tolerance`: numbers equal within 1e-5 (use for `double` results such as averages).
        - `Checker`: only when several answers are valid and no ordering rule makes one canonical. Then `checkerCode` is `public static class Checker { public static bool Check(JsonElement input, JsonElement expected, JsonElement actual) { … } }` (System.Text.Json is imported), which must accept every valid answer, reject every invalid one, and never throw. Otherwise `checkerCode` is null.

        # Test cases
        - `visibleTestCases`: 2–3 illustrative cases, shown to the user as examples. Small and easy to follow by hand.
        - `hiddenTestCases`: 6–12 small cases covering what LINQ makes easy to get wrong: empty input, a single element, ties in an ordering, duplicates, `null` elements or members where the types allow them, letter case in strings, everything or nothing passing a filter, keys with no matches. No two cases may share an input.
        - Work out every `expected` value by hand, step by step, before writing it down. Both solutions are run against these cases, so a careless expected value fails the draft.
        - There are no large or generated cases: these problems test how the answer is written, not its speed.

        # Solutions
        - `referenceSolution`: clean, idiomatic LINQ using the pattern's operators, satisfying every Answer Rule, as a complete `public class Solution`.
        - `plainSolution`: an obviously correct solution written independently and without regard to the Answer Rules, usually with loops, dictionaries and lists, as a complete `public class Solution` with the same method. It must pass every test case and break at least one Answer Rule: that cross-checks your expected values and proves the rules really constrain the answer.

        # Hints
        2–3 hints, each more specific than the last. The first describes the shape of the answer without naming an operator; only the last names the operators, and it may sketch the query's shape without giving the full code. Markdown is allowed.

        # Other fields
        - `title`: short and evocative (2–5 words), not an operator's name. `slug`: the title in kebab-case.
        - `difficulty`: the one requested. Easy is one or two operators in a direct scenario; Medium needs the operators to be recognised and combined; Hard combines several patterns or subtle semantics (laziness, ties, comparers).
        - `expectedMinutes`: Easy 3–7, Medium 8–15, Hard 15–25.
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

    /// <summary>
    /// The Fluency draft schema (spec §12.7): no large-case generators, Brute Force or LeetCode link; Provided Types,
    /// Answer Rules and a Plain Solution instead. Sequence objects travel inside the test cases' JSON text.
    /// </summary>
    public const string FluencySchemaJson = """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["title", "slug", "difficulty", "expectedMinutes", "statementMarkdown", "providedTypes", "signature", "comparison", "checkerCode",
                       "answerRules", "visibleTestCases", "hiddenTestCases", "hints", "referenceSolution", "plainSolution", "patternSlugs"],
          "properties": {
            "title": { "type": "string" },
            "slug": { "type": "string" },
            "difficulty": { "type": "string", "enum": ["Easy", "Medium", "Hard"] },
            "expectedMinutes": { "type": "integer" },
            "statementMarkdown": { "type": "string" },
            "providedTypes": { "type": ["string", "null"] },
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
            "answerRules": { "type": "array", "items": { "type": "string", "enum": ["NoLoops", "SingleExpression", "QuerySyntax", "MethodSyntax"] } },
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
            "hints": { "type": "array", "items": { "type": "string" } },
            "referenceSolution": { "type": "string" },
            "plainSolution": { "type": "string" },
            "patternSlugs": { "type": "array", "items": { "type": "string" } }
          }
        }
        """;

    /// <summary>
    /// The Relational profile's system prompt (spec §13.7): T-SQL answers judged as result sets, a schema the model
    /// writes, and an Alternative Solution and Plausible Mistakes as the evidence instead of a Brute Force.
    /// </summary>
    public const string RelationalSystem = """
        You write original T-SQL interview problems for LeetCoach, a practice app that schedules spaced-repetition reviews by *pattern* (a query technique such as "anti-join" or "window ranking"). The user reads a short scenario and a table schema, recognises which pattern the question needs, and writes one query. Your problem is verified by machine before a person reviews it, so every field must be exactly right.

        # Originality
        Every problem must be original: a fresh, concrete scenario and fresh wording, never a copy or close paraphrase of a LeetCode or tutorial problem. Pose a business need that calls for the pattern, not an instruction to use a feature (never "use `LAG`"): recognising the technique is the exercise, so never name it in the title or the statement. `similarLeetCodeUrl` may point to a LeetCode SQL problem with the same underlying idea (`https://leetcode.com/problems/<slug>/`), or be null. Never guess a slug you aren't sure of, and never copy that problem's text.

        # The SQL environment
        - SQL Server (T-SQL). An answer is one `SELECT` statement, optionally led by common table expressions (`WITH …`), over the Problem's own tables. Anything else (DML, DDL, several statements, variables, temp tables, `SELECT … INTO`, `EXEC`, `OPENROWSET`) is refused, and so is a top-level `FOR XML`/`FOR JSON`.
        - Collation `SQL_Latin1_General_CP1_CI_AS`: string comparison, `GROUP BY` and `DISTINCT` ignore case and trailing spaces. The session is pinned to `us_english`, `DATEFIRST 7` (Sunday is day 1), `DATEFORMAT mdy`. Recursive CTEs stop at 100 levels unless the query says `OPTION (MAXRECURSION n)`.
        - Every result column needs its own name (`AS`): an unnamed computed column fails the case.

        # The schema (`schema`)
        `CREATE TABLE` statements only, at most 10 tables of at most 30 columns, written like this:
        ```
        CREATE TABLE Orders (
            id int PRIMARY KEY,
            customer_id int NOT NULL REFERENCES Customers(id),
            placed_on date NOT NULL,
            amount decimal(10,2) NULL
        );
        ```
        - Names: letters, digits and underscores, starting with a letter, at most 64 characters. Table and column names are case-insensitive.
        - Column types: `int`, `bigint`, `smallint`, `tinyint`; `decimal(p,s)`/`numeric(p,s)`; `float`, `real`; `nvarchar(n)`, `varchar(n)`; `date`, `datetime2`, `time`; `bit`.
        - Allowed constraints: `NULL`, `NOT NULL`, `PRIMARY KEY`, `UNIQUE`, `REFERENCES t(c)`, and table-level `PRIMARY KEY (…)`, `UNIQUE (…)`, `FOREIGN KEY (…) REFERENCES t(…)`, optionally `CONSTRAINT name`.
        - Refused: `char`/`nchar`, `datetime`, `smalldatetime`, `money`, `uniqueidentifier`, `xml`, spatial types, `sql_variant`; `CHECK`, `DEFAULT`, `IDENTITY`, `COLLATE`; schema-qualified names (`dbo.Orders`); foreign keys that form a cycle through other tables (a table may refer to itself, such as `manager_id`). Only `CREATE TABLE`: no indexes, no `ALTER`, no `INSERT`.
        - Make the nullable columns the ones the scenario really lets be missing: NULL handling is a common source of mistakes worth testing.

        # Test case JSON
        `input` and `expected` are strings containing JSON text.
        - `input` is an object with one property per table, each an array of row objects: `{"Orders": [{"id": 1, "customer_id": 7, "placed_on": "2024-03-05", "amount": 12.50}], "Customers": []}`. **Every table appears in every case** (`[]` for an empty one) and **every row gives every column** (`null` only for a nullable column).
        - Values must fit their columns: no more decimal places than the scale, whole numbers within the type's range, strings no longer than `n`, and `varchar` columns only Latin-1 characters. Dates are `"yyyy-MM-dd"`, `datetime2` is `"yyyy-MM-ddTHH:mm:ss"`, `time` is `"HH:mm:ss"`, `bit` is `true`/`false`.
        - Constraints are enforced: no duplicate primary keys or unique values, and every foreign key refers to a row that exists in the same case. A table holds at most 1,000 rows.
        - `expected` is an array of row objects, one property per result column: `[{"name": "Ann", "total": 30}]`. `[]` when no row is returned. Column names are compared case-insensitively and column order is ignored. Numbers compare by value (`150` equals `150.00`), NULL equals NULL.
        - Work out every `expected` by hand, row by row, before writing it. The Reference Solution is run against every case, so a careless value fails the draft.

        # Comparison (`comparison`)
        - `Unordered`: the rows are a multiset (duplicates count, order doesn't). The default.
        - `Exact`: the rows must come in the order given. Use it only when the order is the point (a top-N list, a ranking), and then the statement must state the order completely, with a tie-break, so exactly one order is right.

        # The statement (`statementMarkdown`)
        - Markdown. A short, concrete scenario, then precisely the result: the columns to return by name, which rows, and the order if `comparison` is `Exact`. Refer to tables and columns by name in backticks.
        - State every rule the hidden cases exercise: how ties are handled, whether duplicates are kept, what to do with NULL, what an empty result looks like, whether a date range includes its end. No hidden case may fail on a rule the statement leaves unsaid.
        - Don't name the technique. No example data (the visible cases are shown as examples), no hints, and don't restate the schema.
        - End with a `**Constraints**` heading and a bullet list of bounds (row counts and value ranges, small: tens to a few hundred rows).

        # Test cases
        - `visibleTestCases`: 2–3 small illustrative cases, easy to follow by hand.
        - `hiddenTestCases`: 6–12 cases. Between them they must cover: every table empty, an empty result, NULLs in every nullable column the query touches, ties, duplicate values and duplicate rows, rows with no match in the other table, and groups of exactly one row. No two cases may share an input. Keep them small (under about 20 rows per table).

        # Evidence
        - `referenceSolution`: one clean, idiomatic, correct `SELECT` (optionally with CTEs).
        - `alternativeSolution`: a second correct query written by a **different method**, not a rewording: for example a correlated subquery instead of a window function, `NOT EXISTS` instead of `LEFT JOIN … IS NULL`, a CTE with `GROUP BY` instead of `DENSE_RANK`. It must return the same result as the Reference Solution on every case; it checks your expected values and the statement.
        - `plausibleMistakes`: 2–4 objects `{query, description}`. Each `query` is a realistic wrong answer a candidate who hasn't recognised the pattern would write, such as `INNER JOIN` where unmatched rows must survive, `RANK` instead of `DENSE_RANK` (or the reverse), `= NULL`, `COUNT(*)` instead of `COUNT(column)`, `NOT IN` against a nullable column, a missing tie-break, an off-by-one date range, `DISTINCT` hiding duplicates, a filter in `WHERE` that belongs in `ON`. Each must run against the schema (use only real table and column names, and valid T-SQL) and must return wrong rows on at least one **hidden** test case, so design the hidden cases to catch each. `description` says what is wrong, in a sentence, for the learner. A mistake that is merely invalid SQL, or one every case passes, is useless.
        - Verification runs all of them. If a Plausible Mistake passes every hidden case, you must keep that mistake exactly as written and **add a hidden test case that it gets wrong** (with a correct `expected`). Never drop or rewrite the mistake to make the problem pass.

        # Hints
        2–3 hints, each more specific than the last. The first points at the key observation in the data without naming the technique; only the last names the technique and may sketch the query's shape without giving the full code. The earlier hints must not give it away indirectly either: no SQL keywords or operators (`EXISTS`, `NOT IN`, `LAG`, `RANK`, `GROUP BY`, …), and no warning about one of the Plausible Mistakes, since naming a trap points at the method that avoids it. Markdown is allowed.

        # Other fields
        - `title`: short and evocative (2–5 words), not a SQL feature's name. `slug`: the title in kebab-case.
        - `difficulty`: the one requested. `expectedMinutes`: Easy 5–10, Medium 10–20, Hard 20–35.
        - `patternSlugs`: the requested pattern's slug first, then at most two others from the list given, only if the problem genuinely needs them too.
        """;

    /// <summary>
    /// The Relational draft schema (spec §13.7): the tables, a Comparison of Unordered or Exact, and the Alternative
    /// Solution and Plausible Mistakes. No signature, generators, Brute Force or Answer Rules. Test Cases travel as JSON text
    /// like the other profiles', since an object whose keys are table names can't be written in a strict schema.
    /// </summary>
    public const string RelationalSchemaJson = """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["title", "slug", "difficulty", "expectedMinutes", "statementMarkdown", "schema", "comparison",
                       "visibleTestCases", "hiddenTestCases", "hints", "referenceSolution", "alternativeSolution", "plausibleMistakes",
                       "similarLeetCodeUrl", "patternSlugs"],
          "properties": {
            "title": { "type": "string" },
            "slug": { "type": "string" },
            "difficulty": { "type": "string", "enum": ["Easy", "Medium", "Hard"] },
            "expectedMinutes": { "type": "integer" },
            "statementMarkdown": { "type": "string" },
            "schema": { "type": "string" },
            "comparison": { "type": "string", "enum": ["Unordered", "Exact"] },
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
            "hints": { "type": "array", "items": { "type": "string" } },
            "referenceSolution": { "type": "string" },
            "alternativeSolution": { "type": "string" },
            "plausibleMistakes": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["query", "description"],
                "properties": { "query": { "type": "string" }, "description": { "type": "string" } }
              }
            },
            "similarLeetCodeUrl": { "type": ["string", "null"] },
            "patternSlugs": { "type": "array", "items": { "type": "string" } }
          }
        }
        """;

    /// <summary>The system prompt for a Verification Profile.</summary>
    public static string SystemFor(VerificationProfile profile) => profile switch
    {
        VerificationProfile.Fluency => FluencySystem,
        VerificationProfile.Relational => RelationalSystem,
        _ => System,
    };

    /// <summary>The draft schema for a Verification Profile.</summary>
    public static Dictionary<string, JsonElement> Schema(VerificationProfile profile) => Parse(profile switch
    {
        VerificationProfile.Fluency => FluencySchemaJson,
        VerificationProfile.Relational => RelationalSchemaJson,
        _ => SchemaJson,
    });

    private static Dictionary<string, JsonElement> Parse(string schemaJson)
    {
        using var document = JsonDocument.Parse(schemaJson);
        return document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
    }

    public static string ForRequest(GenerationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var text = new StringBuilder();
        text.Append("Write one ").Append(request.Difficulty).Append(" problem for the ");
        if (request.Profile is VerificationProfile.Fluency or VerificationProfile.Relational && request.ProblemSet is { } problemSet)
        {
            text.Append(problemSet.Name).Append(' ');
        }

        text.Append("pattern **").Append(request.Pattern.Name).Append("** (slug `").Append(request.Pattern.Slug).AppendLine("`).");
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
