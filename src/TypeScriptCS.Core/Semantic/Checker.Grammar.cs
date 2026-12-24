using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/grammarchecks.go checkGrammarModifiers (TS1187) and
    // internal/ast/modifierflags.go ModifierFlagsParameterPropertyModifier. The
    // diagnostic is anchored on the parameter node, starting at its first modifier.
    private void ReportInvalidParameterPropertyBindingPattern(ParameterSyntax parameter)
    {
        const SyntaxModifiers parameterPropertyModifiers =
            SyntaxModifiers.Public |
            SyntaxModifiers.Private |
            SyntaxModifiers.Protected |
            SyntaxModifiers.Readonly |
            SyntaxModifiers.Override;

        if ((parameter.Modifiers & parameterPropertyModifiers) != 0 &&
            parameter.Name is (ObjectBindingPatternSyntax or ArrayBindingPatternSyntax))
        {
            Report(parameter.Span, 1187, DiagnosticMessages.Format(1187));
        }
    }

    // Provenance: pinned typescript-go internal/checker/checker.go
    // checkNullishCoalesceOperands. The C# AST has no parent pointers, so the equivalent
    // parent/child relationship is detected while visiting each logical binary expression.
    private void CheckNullishCoalescingParentheses(BinaryExpressionSyntax expression)
    {
        var operatorToken = expression.OperatorToken;
        if (operatorToken is not (
                SyntaxKind.AmpersandAmpersandToken or
                SyntaxKind.BarBarToken or
                SyntaxKind.QuestionQuestionToken))
        {
            return;
        }

        if (expression.Left is BinaryExpressionSyntax left &&
            AreMixedNullishLogicalOperators(left.OperatorToken, operatorToken))
        {
            ReportNullishCoalescingMix(left.Span, left.OperatorToken, operatorToken);
        }

        if (expression.Right is BinaryExpressionSyntax right &&
            operatorToken == SyntaxKind.QuestionQuestionToken &&
            right.OperatorToken is SyntaxKind.BarBarToken or SyntaxKind.AmpersandAmpersandToken)
        {
            var span = right.OperatorToken == SyntaxKind.BarBarToken ? expression.Span : right.Span;
            ReportNullishCoalescingMix(span, operatorToken, right.OperatorToken);
        }
    }

    private static bool AreMixedNullishLogicalOperators(SyntaxKind left, SyntaxKind parent) =>
        (left == SyntaxKind.QuestionQuestionToken &&
         parent is SyntaxKind.BarBarToken or SyntaxKind.AmpersandAmpersandToken) ||
        (parent == SyntaxKind.QuestionQuestionToken &&
         left is SyntaxKind.BarBarToken or SyntaxKind.AmpersandAmpersandToken);

    private void ReportNullishCoalescingMix(TextSpan span, SyntaxKind left, SyntaxKind right)
    {
        Report(
            span,
            5076,
            DiagnosticMessages.Format(
                5076,
                LogicalOperatorText(left),
                LogicalOperatorText(right)));
    }

    private static string LogicalOperatorText(SyntaxKind kind) => kind switch
    {
        SyntaxKind.AmpersandAmpersandToken => "&&",
        SyntaxKind.BarBarToken => "||",
        SyntaxKind.QuestionQuestionToken => "??",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Expected a logical binary operator."),
    };

    // Provenance: pinned typescript-go internal/checker/checker.go
    // checkTruthinessOfType. Void is rejected before evaluating syntactic truthiness facts.
    private void ReportVoidTruthiness(TsType type, ExpressionSyntax operand)
    {
        if (TypeRelations.Materialize(type) is PrimitiveType { DisplayName: "void" })
        {
            Report(operand.Span, 1345, DiagnosticMessages.Format(1345));
        }
    }

    // Provenance: pinned typescript-go internal/checker/checker.go
    // reportObjectPossiblyNullOrUndefinedError. Literal null and the global-named undefined
    // identifier use the dedicated single-value diagnostic instead of the variable wording.
    private bool TryReportNullishLiteralOperand(ExpressionSyntax operand)
    {
        if (operand is LiteralExpressionSyntax { Kind: SyntaxKind.NullLiteralExpression })
        {
            Report(operand.Span, 18050, DiagnosticMessages.Format(18050, "null"));
            return true;
        }

        if (operand is IdentifierExpressionSyntax { Value: "undefined" })
        {
            Report(operand.Span, 18050, DiagnosticMessages.Format(18050, "undefined"));
            return true;
        }

        return false;
    }
}
