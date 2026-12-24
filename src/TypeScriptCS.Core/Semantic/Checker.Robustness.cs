using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private bool IsBlockScopedUsedBeforeDeclaration(ValueSymbol symbol, TextSpan useSpan)
    {
        if (symbol.DeclarationKind is not (
                SyntaxKind.LetKeyword or
                SyntaxKind.ConstKeyword or
                SyntaxKind.UsingKeyword or
                SyntaxKind.ClassKeyword) ||
            symbol.Span.Start <= useSpan.Start ||
            !_lexicalDeclarationScopes.TryGetValue(symbol, out var declarationScope))
        {
            return false;
        }

        foreach (var scope in _localScopes)
        {
            if (ReferenceEquals(scope, declarationScope))
            {
                return true;
            }

            if (_functionBodyValueScopes.Contains(scope))
            {
                return false;
            }
        }

        return false;
    }

    private void ReportRestrictedLexicalBindingNames(VariableDeclarationListSyntax list)
    {
        if (list.DeclarationKind is not (SyntaxKind.LetKeyword or SyntaxKind.ConstKeyword))
        {
            return;
        }

        foreach (var declaration in list.Declarations)
        {
            ReportRestrictedLexicalBindingName(declaration.Name);
        }
    }

    private void ReportRestrictedLexicalBindingName(NameSyntax name)
    {
        if (name is ObjectBindingPatternSyntax objectPattern)
        {
            foreach (var element in objectPattern.Elements)
            {
                ReportRestrictedLexicalBindingName(element.Name);
            }

            return;
        }

        if (name is ArrayBindingPatternSyntax arrayPattern)
        {
            foreach (var element in arrayPattern.Elements)
            {
                ReportRestrictedLexicalBindingName(element.Name);
            }

            return;
        }

        if (name is IdentifierNameSyntax { Value: "let" } identifier &&
            _reportedRestrictedLexicalNames.Add(identifier.Span.Start))
        {
            Report(identifier.Span, 1212, DiagnosticMessages.Format(1212, "let"));
            Report(identifier.Span, 2480, DiagnosticMessages.Format(2480));
        }
    }

    private bool ValidateReferenceExpression(ExpressionSyntax expression, int invalidCode, int optionalCode)
    {
        // Provenance: internal/checker/checker.go checkReferenceExpression. References are
        // identifiers, element/property accesses, and their parenthesized/asserted forms.
        // Optional-chain accesses are rejected with the dedicated optional message.
        var reportSpan = expression.Span;
        var target = expression;
        while (true)
        {
            target = target switch
            {
                ParenthesizedExpressionSyntax parenthesized => parenthesized.Expression,
                AsExpressionSyntax assertion when assertion.Kind == SyntaxKind.AsExpression => assertion.Expression,
                TypeAssertionExpressionSyntax assertion => assertion.Expression,
                NonNullExpressionSyntax nonNull => nonNull.Expression,
                _ => target,
            };
            if (ReferenceEquals(target, expression))
            {
                break;
            }

            expression = target;
        }

        if (target is not IdentifierExpressionSyntax and
            not PropertyAccessExpressionSyntax and
            not ElementAccessExpressionSyntax)
        {
            Report(reportSpan, invalidCode, DiagnosticMessages.Format(invalidCode));
            return false;
        }

        if (IsOptionalChainParticipant(target))
        {
            Report(reportSpan, optionalCode, DiagnosticMessages.Format(optionalCode));
            return false;
        }

        return true;
    }

    private TsType CheckPrefixUnaryOrChain(PrefixUnaryExpressionSyntax expression, TsType? contextualType = null)
    {
        if (!IsSimplePrefixUnaryOperator(expression.OperatorToken))
        {
            return CheckPrefixUnary(expression, contextualType);
        }

        var operators = new List<PrefixUnaryExpressionSyntax>();
        ExpressionSyntax current = expression;
        while (current is PrefixUnaryExpressionSyntax prefix &&
               IsSimplePrefixUnaryOperator(prefix.OperatorToken))
        {
            operators.Add(prefix);
            current = prefix.Operand;
        }

        var operand = current is PrefixUnaryExpressionSyntax inner
            ? CheckPrefixUnary(inner)
            : CheckExpression(current);
        for (var i = operators.Count - 1; i >= 0; i--)
        {
            var prefix = operators[i];
            if (prefix.OperatorToken == SyntaxKind.ExclamationToken)
            {
                ReportVoidTruthiness(operand, prefix.Operand);
            }

            operand = ApplySimplePrefixUnary(prefix.OperatorToken, operand);
        }

        return operand;
    }

    private static bool IsSimplePrefixUnaryOperator(SyntaxKind kind) =>
        kind is SyntaxKind.ExclamationToken or
            SyntaxKind.PlusToken or
            SyntaxKind.MinusToken or
            SyntaxKind.TildeToken or
            SyntaxKind.TypeOfKeyword or
            SyntaxKind.VoidKeyword;

    private static TsType ApplySimplePrefixUnary(SyntaxKind operatorToken, TsType operand) =>
        operatorToken switch
        {
            SyntaxKind.ExclamationToken => PrimitiveType.Boolean,
            SyntaxKind.TypeOfKeyword => PrimitiveType.String,
            SyntaxKind.VoidKeyword => PrimitiveType.Undefined,
            SyntaxKind.MinusToken when TypeRelations.Materialize(operand) is
                LiteralType { BaseType.DisplayName: "number", Value: var numericValue } =>
                new LiteralType(
                    new ExpressionSyntaxValue(numericValue.StartsWith('-') ? numericValue[1..] : "-" + numericValue),
                    PrimitiveType.Number,
                    isFresh: true),
            _ => PrimitiveType.Number,
        };
}
