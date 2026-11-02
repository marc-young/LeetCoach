using LeetCoach.Core.Judging;
using LeetCoach.Core.Problems;
using LeetCoach.Harness;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LeetCoach.Infrastructure.Judging;

/// <summary>
/// Checks a solution's syntax against a Problem's Answer Rules (spec §12.6). Every broken rule becomes a diagnostic with the
/// rule's id at the offending line, so the workspace shows it like a compile error. <c>NoLoops</c> and the syntax rules look
/// at the whole of the user's code, helper methods included; <c>SingleExpression</c> only at the method being solved.
/// Syntax checks can be gamed (recursion in place of a loop, a helper doing the work); ADR 0008 accepts that.
/// </summary>
internal static class AnswerRuleChecker
{
    /// <summary>Enough to show the pattern without flooding the list.</summary>
    private const int MaxPerRule = 10;

    public static IReadOnlyList<CompileDiagnostic> Check(SyntaxTree userCode, AnswerRules rules, ProblemSignature signature, CancellationToken cancellationToken)
    {
        var diagnostics = new List<CompileDiagnostic>();
        var root = userCode.GetRoot(cancellationToken);
        foreach (var rule in AnswerRuleCatalog.In(rules))
        {
            var offending = rule.Rule switch
            {
                AnswerRules.NoLoops => root.DescendantNodes().Where(IsLoop).Select(node => Marker(LoopKeyword(node))),
                AnswerRules.SingleExpression => SolvedMethods(root, signature).Where(m => !IsSingleExpression(m)).Select(m => Marker(m.Identifier, "the method has more than one statement")),
                AnswerRules.QuerySyntax => root.DescendantNodes().OfType<QueryExpressionSyntax>().Any()
                    ? []
                    : SolvedMethods(root, signature).Select(m => m.Identifier).DefaultIfEmpty(root.GetFirstToken()).Take(1)
                        .Select(token => Marker(token, "the answer has no query expression")),
                AnswerRules.MethodSyntax => root.DescendantNodes().OfType<QueryExpressionSyntax>().Select(q => Marker(q.FromClause.FromKeyword)),
                _ => [],
            };

            diagnostics.AddRange(offending.Take(MaxPerRule).Select(marker => ToDiagnostic(rule, marker)));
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

    /// <summary>The declarations of the method the harness calls: on <c>Solution</c>, with the signature's name and arity.</summary>
    private static IEnumerable<MethodDeclarationSyntax> SolvedMethods(SyntaxNode root, ProblemSignature signature) =>
        root.DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .Where(c => c.Identifier.ValueText == HarnessHost.SolutionTypeName && c.Parent is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
            .SelectMany(c => c.Members.OfType<MethodDeclarationSyntax>())
            .Where(m => m.Identifier.ValueText == signature.MethodName && m.ParameterList.Parameters.Count == signature.Parameters.Count);

    /// <summary><c>=> expression</c>, or a block holding only <c>return expression;</c>.</summary>
    private static bool IsSingleExpression(MethodDeclarationSyntax method) =>
        method.ExpressionBody is not null
        || method.Body is { Statements: [ReturnStatementSyntax { Expression: not null }] };

    private static (SyntaxToken Token, string? Reason) Marker(SyntaxToken token, string? reason = null) => (token, reason);

    private static CompileDiagnostic ToDiagnostic(AnswerRuleInfo rule, (SyntaxToken Token, string? Reason) marker)
    {
        var span = marker.Token.GetLocation().GetLineSpan();
        var what = marker.Reason ?? $"`{marker.Token.ValueText}` isn't allowed in this problem";
        return new CompileDiagnostic(
            rule.DiagnosticId,
            $"Answer Rule “{rule.Title}”: {what}. {rule.Description}",
            span.StartLinePosition.Line + 1,
            span.StartLinePosition.Character + 1,
            span.EndLinePosition.Line + 1,
            span.EndLinePosition.Character + 1);
    }
}
