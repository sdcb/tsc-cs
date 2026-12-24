using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private static bool IsOptionalChainParticipant(ExpressionSyntax expression) => expression switch
    {
        PropertyAccessExpressionSyntax access => access.IsOptional || IsOptionalChainParticipant(access.Expression),
        ElementAccessExpressionSyntax element => element.IsOptional || IsOptionalChainParticipant(element.Expression),
        CallExpressionSyntax call => call.IsOptional || IsOptionalChainParticipant(call.Expression),
        InstantiationExpressionSyntax instantiation => IsOptionalChainParticipant(instantiation.Expression),
        _ => false,
    };

    private void WriteOptionalChainOperand(ExpressionSyntax expression, bool needsValue = true)
    {
        var wrap = !_options.IsTargetAtLeast(2020) &&
                   expression is not ParenthesizedExpressionSyntax &&
                   IsOptionalChainParticipant(expression);
        if (wrap) _writer.Write('(');
        WriteExpression(expression, needsValue);
        if (wrap) _writer.Write(')');
    }

    private void WriteLoweredOptionalPropertyAccess(PropertyAccessExpressionSyntax access)
    {
        if (IsSimpleCopiableExpression(access.Expression))
        {
            WriteOptionalNullCheck(access.Expression);
            WriteExpression(access.Expression);
            _writer.Write('.');
            WriteIdentifier(access.Name);
            return;
        }

        var receiver = AllocateUniqueName("_optionalReceiver");
        _writer.Write("((");
        _writer.Write(receiver);
        _writer.Write(") => ");
        _writer.Write(receiver);
        _writer.Write(" === null || ");
        _writer.Write(receiver);
        _writer.Write(" === void 0 ? void 0 : ");
        _writer.Write(receiver);
        _writer.Write('.');
        WriteIdentifier(access.Name);
        _writer.Write(")(");
        WriteExpression(access.Expression);
        _writer.Write(')');
    }

    private void WriteLoweredOptionalElementAccess(ElementAccessExpressionSyntax element)
    {
        if (IsSimpleCopiableExpression(element.Expression))
        {
            WriteOptionalNullCheck(element.Expression);
            WriteExpression(element.Expression);
            _writer.Write('[');
            WriteExpression(element.ArgumentExpression);
            _writer.Write(']');
            return;
        }

        var receiver = AllocateUniqueName("_optionalReceiver");
        _writer.Write("((");
        _writer.Write(receiver);
        _writer.Write(") => ");
        _writer.Write(receiver);
        _writer.Write(" === null || ");
        _writer.Write(receiver);
        _writer.Write(" === void 0 ? void 0 : ");
        _writer.Write(receiver);
        _writer.Write('[');
        WriteExpression(element.ArgumentExpression);
        _writer.Write("])(");
        WriteExpression(element.Expression);
        _writer.Write(')');
    }

    private void WriteLoweredOptionalCall(CallExpressionSyntax call)
    {
        WriteOptionalNullCheck(call.Expression);
        WriteExpression(call.Expression);
        _writer.Write('(');
        WriteExpressionList(call.Arguments);
        _writer.Write(')');
    }

    private void WriteOptionalNullCheck(ExpressionSyntax receiver)
    {
        WriteExpression(receiver);
        _writer.Write(" === null || ");
        WriteExpression(receiver);
        _writer.Write(" === void 0 ? void 0 : ");
    }
}
