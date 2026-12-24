using TypeScriptCS.Syntax;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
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
