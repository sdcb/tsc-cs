using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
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

    private TsType CheckPrefixUnaryOrChain(PrefixUnaryExpressionSyntax expression)
    {
        if (!IsSimplePrefixUnaryOperator(expression.OperatorToken))
        {
            return CheckPrefixUnary(expression);
        }

        var operators = new List<SyntaxKind>();
        ExpressionSyntax current = expression;
        while (current is PrefixUnaryExpressionSyntax prefix &&
               IsSimplePrefixUnaryOperator(prefix.OperatorToken))
        {
            operators.Add(prefix.OperatorToken);
            current = prefix.Operand;
        }

        var operand = current is PrefixUnaryExpressionSyntax inner
            ? CheckPrefixUnary(inner)
            : CheckExpression(current);
        for (var i = operators.Count - 1; i >= 0; i--)
        {
            operand = ApplySimplePrefixUnary(operators[i], operand);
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
                    PrimitiveType.Number),
            _ => PrimitiveType.Number,
        };
}
