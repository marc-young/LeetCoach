using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LeetCoach.Infrastructure.Judging;

/// <summary>
/// Checks a solution's syntax against a Problem's Answer Rules (spec §12.6). Every broken rule becomes a diagnostic with the
/// rule's id at the offending line, so the workspace shows it like a compile error. The whole of the user's code counts,
/// helper methods included. Syntax checks can be gamed (recursion in place of a loop); ADR 0008 accepts that.
/// </summary>
internal static class AnswerRuleChecker
{
    /// <summary>Enough to show the pattern without flooding the list.</summary>
    private const int MaxPerRule = 10;

    public static IReadOnlyList<CompileDiagnostic> Check(SyntaxTree userCode, AnswerRules rules, CancellationToken cancellationToken)
    {
        var diagnostics = new List<CompileDiagnostic>();
        var root = userCode.GetRoot(cancellationToken);
        foreach (var rule in AnswerRuleCatalog.In(rules))
        {
            var offending = rule.Rule switch
            {
                AnswerRules.NoLoops => root.DescendantNodes().Where(IsLoop).Select(LoopKeyword),
                _ => [],
            };

            diagnostics.AddRange(offending.Take(MaxPerRule).Select(token => ToDiagnostic(rule, token)));
        }

        return diagnostics;
    }

    private static bool IsLoop(SyntaxNode node) =>
        node is ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax or GotoStatementSyntax;

    /// <summary>The keyword that starts the loop, so the marker sits on <c>for</c> rather than spanning the whole body.</summary>
    private static SyntaxToken LoopKeyword(SyntaxNode node) => node switch
    {
        ForStatementSyntax loop => loop.ForKeyword,
        CommonForEachStatementSyntax loop => loop.ForEachKeyword,
        WhileStatementSyntax loop => loop.WhileKeyword,
        DoStatementSyntax loop => loop.DoKeyword,
        GotoStatementSyntax jump => jump.GotoKeyword,
        _ => node.GetFirstToken(),
    };

    private static CompileDiagnostic ToDiagnostic(AnswerRuleInfo rule, SyntaxToken token)
    {
        var span = token.GetLocation().GetLineSpan();
        return new CompileDiagnostic(
            rule.DiagnosticId,
            $"Answer Rule “{rule.Title}”: `{token.ValueText}` isn't allowed in this problem. {rule.Description}",
            span.StartLinePosition.Line + 1,
            span.StartLinePosition.Character + 1,
            span.EndLinePosition.Line + 1,
            span.EndLinePosition.Character + 1);
    }
}
