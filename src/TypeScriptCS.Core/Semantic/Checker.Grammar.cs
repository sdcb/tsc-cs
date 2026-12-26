using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private const SyntaxModifiers ParameterPropertyModifiers =
        SyntaxModifiers.Public |
        SyntaxModifiers.Private |
        SyntaxModifiers.Protected |
        SyntaxModifiers.Readonly |
        SyntaxModifiers.Override;

    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
    // internal/checker/grammarchecks.go checkGrammarModifiers (TS1187) and
    // internal/ast/modifierflags.go ModifierFlagsParameterPropertyModifier. The
    // diagnostic is anchored on the parameter node, starting at its first modifier.
    private void ReportInvalidParameterPropertyBindingPattern(ParameterSyntax parameter)
    {
        if ((parameter.Modifiers & ParameterPropertyModifiers) == 0)
        {
            return;
        }

        if (parameter.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
        {
            Report(parameter.Span, 1187, DiagnosticMessages.Format(1187));
        }
        else if (parameter.IsRest)
        {
            Report(parameter.Span, 1317, DiagnosticMessages.Format(1317));
        }
    }

    // Provenance: pinned typescript-go internal/checker/checker.go checkParameter
    // (parameter properties, erasable syntax, and this parameters).
    private void ReportParameterModifierDiagnostics(
        ParameterSyntax parameter,
        bool isConstructor,
        bool isConstructorDeclaration,
        bool hasBody,
        bool isAccessor,
        bool isFirstParameter,
        bool isArrow)
    {
        if ((parameter.Modifiers & ParameterPropertyModifiers) != 0)
        {
            if (Options?.ErasableSyntaxOnly == true)
            {
                Report(parameter.Span, 1294, DiagnosticMessages.Format(1294));
            }

            if (!isConstructor || !hasBody)
            {
                Report(parameter.Span, 2369, DiagnosticMessages.Format(2369));
            }

            if (isConstructorDeclaration &&
                parameter.Name is IdentifierNameSyntax { Value: "constructor" })
            {
                Report(parameter.Name.Span, 2398, DiagnosticMessages.Format(2398));
            }
        }

        if (parameter.Name is IdentifierNameSyntax { Value: "this" or "new" } thisParameter)
        {
            if (!isFirstParameter)
            {
                Report(
                    parameter.Span,
                    2680,
                    DiagnosticMessages.Format(2680, thisParameter.Value));
            }

            if (isArrow)
            {
                Report(parameter.Span, 2730, DiagnosticMessages.Format(2730));
            }
            else if (isConstructor)
            {
                Report(parameter.Span, 2681, DiagnosticMessages.Format(2681));
            }
            else if (isAccessor)
            {
                Report(parameter.Span, 2784, DiagnosticMessages.Format(2784));
            }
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

        if (operatorToken == SyntaxKind.QuestionQuestionToken)
        {
            CheckNullishCoalesceOperandLeft(expression.Left);
        }
    }

    private void CheckNullishCoalesceOperandLeft(ExpressionSyntax left)
    {
        var target = SkipNullishOuterExpressions(left);
        var semantics = GetSyntacticNullishnessSemantics(target);
        if (semantics == NullishSemantics.Always)
        {
            Report(target.Span, 2871, DiagnosticMessages.Format(2871));
        }
        else if (semantics != NullishSemantics.Sometimes)
        {
            Report(target.Span, 2869, DiagnosticMessages.Format(2869));
        }
    }

    [Flags]
    private enum NullishSemantics
    {
        None = 0,
        Always = 1,
        Never = 2,
        Sometimes = Always | Never,
    }

    // Provenance: pinned typescript-go internal/checker/checker.go
    // getSyntacticNullishnessSemantics.
    private NullishSemantics GetSyntacticNullishnessSemantics(ExpressionSyntax expression)
    {
        expression = SkipNullishOuterExpressions(expression);
        switch (expression)
        {
            case LiteralExpressionSyntax { Kind: SyntaxKind.NullLiteralExpression }:
                return NullishSemantics.Always;
            case IdentifierExpressionSyntax { Value: "undefined" }:
                // Provenance: pinned typescript-go internal/checker/checker.go
                // getSyntacticNullishnessSemantics resolves the identifier and returns Always
                // only for the global undefined symbol; a shadowing binding is merely Maybe.
                return TryLookupValue("undefined", out _)
                    ? NullishSemantics.Sometimes
                    : NullishSemantics.Always;
            case IdentifierExpressionSyntax:
                return NullishSemantics.Sometimes;
            case PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.AwaitKeyword }:
            case CallExpressionSyntax:
            case TaggedTemplateExpressionSyntax:
            case ElementAccessExpressionSyntax:
            case MetaPropertySyntax:
            case NewExpressionSyntax:
            case PropertyAccessExpressionSyntax:
            case YieldExpressionSyntax:
            case ThisExpressionSyntax:
                return NullishSemantics.Sometimes;
            case ConditionalExpressionSyntax conditional:
                return GetSyntacticNullishnessSemantics(conditional.WhenTrue) |
                       GetSyntacticNullishnessSemantics(conditional.WhenFalse);
            case BinaryExpressionSyntax binary:
                return GetBinaryNullishSemantics(binary.OperatorToken, binary.Left, binary.Right);
            case AssignmentExpressionSyntax assignment:
                return GetBinaryNullishSemantics(assignment.OperatorToken, assignment.Left, assignment.Right);
            default:
                return NullishSemantics.Never;
        }
    }

    private NullishSemantics GetBinaryNullishSemantics(
        SyntaxKind operatorToken,
        ExpressionSyntax left,
        ExpressionSyntax right)
    {
        switch (operatorToken)
        {
            case SyntaxKind.BarBarToken:
            case SyntaxKind.BarBarEqualsToken:
            case SyntaxKind.AmpersandAmpersandToken:
            case SyntaxKind.AmpersandAmpersandEqualsToken:
                return NullishSemantics.Sometimes;
            case SyntaxKind.CommaToken:
            case SyntaxKind.EqualsToken:
                return GetSyntacticNullishnessSemantics(right);
            case SyntaxKind.QuestionQuestionToken:
            case SyntaxKind.QuestionQuestionEqualsToken:
            {
                var leftSemantics = GetSyntacticNullishnessSemantics(left);
                var result = leftSemantics & NullishSemantics.Never;
                if ((leftSemantics & NullishSemantics.Always) != 0)
                {
                    result |= GetSyntacticNullishnessSemantics(right);
                }

                return result;
            }
            default:
                return NullishSemantics.Never;
        }
    }

    private static ExpressionSyntax SkipNullishOuterExpressions(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    expression = parenthesized.Expression;
                    continue;
                case AsExpressionSyntax asExpression:
                    expression = asExpression.Expression;
                    continue;
                case TypeAssertionExpressionSyntax typeAssertion:
                    expression = typeAssertion.Expression;
                    continue;
                case NonNullExpressionSyntax nonNull:
                    expression = nonNull.Expression;
                    continue;
                case InstantiationExpressionSyntax instantiation:
                    // Pinned ast.SkipOuterExpressions(OEKAll) skips expressions with type
                    // arguments before classifying syntactic nullishness.
                    expression = instantiation.Expression;
                    continue;
            }

            return expression;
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
