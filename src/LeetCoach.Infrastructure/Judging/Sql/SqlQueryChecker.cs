using LeetCoach.Core.Judging;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace LeetCoach.Infrastructure.Judging.Sql;

/// <summary>
/// Checks a SQL answer before anything runs (spec §13.3): it must parse as T-SQL and be exactly one query, a
/// <c>SELECT</c> optionally led by <c>WITH</c> CTEs. A parse error keeps SQL Server's message number (<c>SQL46010</c>);
/// anything else that isn't one query is <c>LC0201</c> at the offending statement, reported like a compile error with an
/// inline marker. This is what keeps the judge's rollback honest: one query can't write, commit or change the session.
/// It is not a sandbox (ADR 0006).
/// </summary>
internal static class SqlQueryChecker
{
    public const string NotOneQueryId = "LC0201";

    public const int MaxQueryLength = 20_000;

    private const int MaxDiagnostics = 10;

    public static IReadOnlyList<CompileDiagnostic> Check(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return [new CompileDiagnostic(NotOneQueryId, "Write a query: a SELECT, optionally led by WITH.", 1, 1, 1, 2)];
        }

        if (code.Length > MaxQueryLength)
        {
            return [new CompileDiagnostic(NotOneQueryId, $"The query is longer than {MaxQueryLength:N0} characters.", 1, 1, 1, 2)];
        }

        var parser = new TSql170Parser(initialQuotedIdentifiers: true);
        TSqlFragment fragment;
        IList<ParseError> errors;
        using (var reader = new StringReader(code))
        {
            fragment = parser.Parse(reader, out errors);
        }

        if (errors.Count > 0)
        {
            return errors.Take(MaxDiagnostics).Select(e => ToDiagnostic(e, code)).ToList();
        }

        if (fragment is not TSqlScript script)
        {
            return [new CompileDiagnostic(NotOneQueryId, "The code isn't a T-SQL script.", 1, 1, 1, 2)];
        }

        var statements = script.Batches.SelectMany(b => b.Statements).ToList();
        if (statements.Count == 0)
        {
            return [new CompileDiagnostic(NotOneQueryId, "Write a query: a SELECT, optionally led by WITH. The code has only comments.", 1, 1, 1, 2)];
        }

        var diagnostics = new List<CompileDiagnostic>();
        if (script.Batches.Count > 1)
        {
            var separator = script.ScriptTokenStream.FirstOrDefault(t => t.TokenType == TSqlTokenType.Go);
            diagnostics.Add(separator is null
                ? At(script.Batches[1].Statements.FirstOrDefault() ?? (TSqlFragment)script.Batches[1], script, "Write one query. GO splits the code into separate batches.")
                : Token(separator, "Write one query. GO splits the code into separate batches."));
        }

        var first = statements[0];
        if (first is not SelectStatement select)
        {
            diagnostics.Add(At(first, script, $"Only a query is allowed here, not {Keyword(first, script)}. Write a SELECT, optionally led by WITH."));
        }
        else
        {
            if (select.Into is not null)
            {
                diagnostics.Add(At(select.Into, script, "SELECT … INTO creates a table. Return the rows instead: remove the INTO clause."));
            }

            var assignments = new AssignmentFinder();
            select.Accept(assignments);
            diagnostics.AddRange(assignments.Found.Take(3).Select(a => At(a, script, "This assigns a variable. Return the value as a column instead.")));
        }

        diagnostics.AddRange(statements.Skip(1).Take(3).Select(s =>
            At(s, script, $"Write one query: this is a second statement ({Keyword(s, script)}). Combine the steps with WITH (a CTE) or a subquery.")));

        return diagnostics.Take(MaxDiagnostics).ToList();
    }

    private sealed class AssignmentFinder : TSqlFragmentVisitor
    {
        public List<SelectSetVariable> Found { get; } = [];

        public override void Visit(SelectSetVariable node) => Found.Add(node);
    }

    /// <summary>The statement's first keyword, upper case, e.g. <c>DELETE</c>.</summary>
    private static string Keyword(TSqlFragment statement, TSqlScript script)
    {
        var tokens = script.ScriptTokenStream;
        return statement.FirstTokenIndex >= 0 && statement.FirstTokenIndex < tokens.Count
            ? tokens[statement.FirstTokenIndex].Text.ToUpperInvariant()
            : "another statement";
    }

    /// <summary>A marker over a fragment's first token: enough to point at it without covering the whole query.</summary>
    private static CompileDiagnostic At(TSqlFragment fragment, TSqlScript script, string message)
    {
        var tokens = script.ScriptTokenStream;
        return fragment.FirstTokenIndex >= 0 && fragment.FirstTokenIndex < tokens.Count
            ? Token(tokens[fragment.FirstTokenIndex], message)
            : new CompileDiagnostic(NotOneQueryId, message, Math.Max(1, fragment.StartLine), Math.Max(1, fragment.StartColumn), Math.Max(1, fragment.StartLine), Math.Max(1, fragment.StartColumn) + 1);
    }

    private static CompileDiagnostic Token(TSqlParserToken token, string message)
    {
        var length = Math.Max(1, (token.Text ?? "").Split('\n')[0].TrimEnd('\r').Length);
        return new CompileDiagnostic(NotOneQueryId, message, Math.Max(1, token.Line), Math.Max(1, token.Column), Math.Max(1, token.Line), Math.Max(1, token.Column) + length);
    }

    /// <summary>A parse error, marked over the word it was found at (to the end of the line if it is at the end).</summary>
    private static CompileDiagnostic ToDiagnostic(ParseError error, string code)
    {
        var line = Math.Max(1, error.Line);
        var column = Math.Max(1, error.Column);
        var lines = code.Split('\n');
        var text = line <= lines.Length ? lines[line - 1].TrimEnd('\r') : "";
        var end = column;
        while (end - 1 < text.Length && !char.IsWhiteSpace(text[end - 1]))
        {
            end++;
        }

        return new CompileDiagnostic($"SQL{error.Number}", error.Message, line, column, line, Math.Max(end, column + 1));
    }
}
