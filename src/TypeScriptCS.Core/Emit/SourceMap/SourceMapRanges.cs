using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Emit.SourceMap;

internal static class SourceMapRanges
{
    public static int GetStart(SyntaxNode node) => node.Span.Start;

    public static int GetEnd(SyntaxNode node)
    {
        // Composite type spans can stop before a nested postfix array suffix because the parser
        // tracks loop suffixes with Take/NextToken; derive the end through the final constituent.
        return node switch
        {
            ArrayTypeSyntax arrayType => GetArrayTypeEnd(arrayType),
            UnionTypeSyntax union when union.Types.Count > 0 => Math.Max(union.Span.End, GetEnd(union.Types[^1])),
            IntersectionTypeSyntax intersection when intersection.Types.Count > 0 =>
                Math.Max(intersection.Span.End, GetEnd(intersection.Types[^1])),
            ParenthesizedTypeSyntax parenthesizedType => Math.Max(parenthesizedType.Span.End, GetEnd(parenthesizedType.Type)),
            KeyOfTypeSyntax keyOfType => Math.Max(keyOfType.Span.End, GetEnd(keyOfType.Type)),
            TypeOperatorSyntax typeOperator => Math.Max(typeOperator.Span.End, GetEnd(typeOperator.Type)),
            ConditionalTypeSyntax conditionalType => Math.Max(conditionalType.Span.End, GetEnd(conditionalType.FalseType)),
            AsExpressionSyntax asExpression => Math.Max(asExpression.Span.End, GetEnd(asExpression.Type)),
            PostfixUnaryExpressionSyntax postfix => GetPostfixEnd(postfix),
            SpreadElementSyntax spread => Math.Max(spread.Span.End, GetEnd(spread.Expression)),
            VariableDeclarationListSyntax list => GetVariableDeclarationListEnd(list),
            VariableDeclarationSyntax variable => GetVariableDeclarationEnd(variable),
            ParameterSyntax parameter => GetParameterEnd(parameter),
            PropertyDeclarationSyntax property => GetPropertyDeclarationEnd(property),
            BindingElementSyntax element => GetBindingElementEnd(element),
            TypeParameterSyntax typeParameter => GetTypeParameterEnd(typeParameter),
            PropertySignatureSyntax property => GetPropertySignatureEnd(property),
            MethodSignatureSyntax method => GetMethodSignatureEnd(method),
            CallSignatureSyntax call => GetSignatureEnd(call.Source, call.Parameters, call.ReturnType, call.Span.End),
            ConstructSignatureSyntax construct => GetSignatureEnd(construct.Source, construct.Parameters, construct.ReturnType, construct.Span.End),
            IndexSignatureSyntax index => IncludeTrailingSemicolon(index.Source, Math.Max(index.Span.End, GetEnd(index.ValueType))),
            ArrayBindingPatternSyntax pattern => IncludeClosingDelimiter(pattern.Source, pattern.Span.End, (byte)']'),
            ObjectBindingPatternSyntax pattern => IncludeClosingDelimiter(pattern.Source, pattern.Span.End, (byte)'}'),
            FunctionDeclarationSyntax function when function.Body is not null => Math.Max(function.Span.End, GetEnd(function.Body)),
            ConstructorDeclarationSyntax constructor when constructor.Body is not null => Math.Max(constructor.Span.End, GetEnd(constructor.Body)),
            MethodDeclarationSyntax method when method.Body is not null => Math.Max(method.Span.End, GetEnd(method.Body)),
            GetAccessorDeclarationSyntax getter when getter.Body is not null => Math.Max(getter.Span.End, GetEnd(getter.Body)),
            SetAccessorDeclarationSyntax setter when setter.Body is not null => Math.Max(setter.Span.End, GetEnd(setter.Body)),
            ArrowFunctionSyntax arrow => Math.Max(arrow.Span.End, GetEnd(arrow.Body)),
            BinaryExpressionSyntax binary => Math.Max(binary.Span.End, GetEnd(binary.Right)),
            AssignmentExpressionSyntax assignment => Math.Max(assignment.Span.End, GetEnd(assignment.Right)),
            ConditionalExpressionSyntax conditional => Math.Max(conditional.Span.End, GetEnd(conditional.WhenFalse)),
            ParenthesizedExpressionSyntax parenthesized => IncludeClosingDelimiter(parenthesized.Source, parenthesized.Span.End, (byte)')'),
            ModuleDeclarationSyntax module when module.ModuleBlock is not null => GetModuleEnd(module),
            _ => node.Span.End,
        };
    }

    public static int SkipTrivia(SourceText source, int position, int? limit = null)
    {
        var bytes = source.Bytes;
        var end = Math.Clamp(limit ?? bytes.Length, position, bytes.Length);
        while (position < end)
        {
            var current = bytes[position];
            if (current is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or (byte)'\v')
            {
                position++;
                continue;
            }

            if (current == (byte)'/' && position + 1 < end)
            {
                var next = bytes[position + 1];
                if (next == (byte)'/')
                {
                    position += 2;
                    while (position < end && bytes[position] is not (byte)'\r' and not (byte)'\n')
                    {
                        position++;
                    }

                    continue;
                }

                if (next == (byte)'*')
                {
                    position += 2;
                    while (position + 1 < end && !(bytes[position] == (byte)'*' && bytes[position + 1] == (byte)'/'))
                    {
                        position++;
                    }

                    position = Math.Min(end, position + 2);
                    continue;
                }
            }

            break;
        }

        return position;
    }

    public static int FindFirstToken(SourceText source, int start, int end, string token)
    {
        var position = SkipTrivia(source, Math.Max(0, start), Math.Min(source.Bytes.Length, end));
        return Matches(source, position, end, token) ? position : -1;
    }

    public static int FindToken(SourceText source, int start, int end, string token)
    {
        var bytes = source.Bytes;
        var upper = Math.Min(end, bytes.Length);
        for (var position = Math.Max(0, start); position + token.Length <= upper; position++)
        {
            if (bytes[position] == (byte)'/' && position + 1 < upper)
            {
                if (bytes[position + 1] == (byte)'/')
                {
                    position += 2;
                    while (position < upper && bytes[position] is not (byte)'\r' and not (byte)'\n')
                    {
                        position++;
                    }

                    continue;
                }

                if (bytes[position + 1] == (byte)'*')
                {
                    position += 2;
                    while (position + 1 < upper && !(bytes[position] == (byte)'*' && bytes[position + 1] == (byte)'/'))
                    {
                        position++;
                    }

                    position++;
                    continue;
                }
            }

            if (bytes[position] is (byte)'\'' or (byte)'"' or (byte)'`')
            {
                var quote = bytes[position++];
                while (position < upper)
                {
                    if (bytes[position] == (byte)'\\')
                    {
                        position += 2;
                        continue;
                    }

                    if (bytes[position++] == quote)
                    {
                        break;
                    }
                }

                continue;
            }

            if (Matches(source, position, upper, token))
            {
                return position;
            }
        }

        return -1;
    }

    public static int FindByteForward(SourceText source, int start, int end, byte value)
    {
        var bytes = source.Bytes;
        var limit = Math.Min(end, bytes.Length);
        for (var position = Math.Max(0, start); position < limit; position++)
        {
            if (bytes[position] == value)
            {
                return position;
            }
        }

        return -1;
    }

    public static int FindText(SourceText source, int start, int end, string text)
    {
        var haystack = source.Bytes;
        var needle = System.Text.Encoding.UTF8.GetBytes(text);
        var last = Math.Min(end, haystack.Length) - needle.Length;
        for (var position = Math.Max(0, start); position <= last; position++)
        {
            var match = true;
            for (var i = 0; i < needle.Length; i++)
            {
                if (haystack[position + i] != needle[i])
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                return position;
            }
        }

        return -1;
    }

    public static int GetUtf8ByteLength(string text) => System.Text.Encoding.UTF8.GetByteCount(text);

    public static int FindLastByte(SourceText source, int start, int end, byte value)
    {
        var bytes = source.Bytes;
        var lower = Math.Max(0, start);
        var upper = Math.Min(end, bytes.Length);
        for (var position = upper - 1; position >= lower; position--)
        {
            if (bytes[position] == value)
            {
                return position;
            }
        }

        return -1;
    }

    public static bool Matches(SourceText source, int position, int end, string token)
    {
        var bytes = source.Bytes;
        if (position < 0 || position + token.Length > Math.Min(end, bytes.Length))
        {
            return false;
        }

        for (var i = 0; i < token.Length; i++)
        {
            if (bytes[position + i] != (byte)token[i])
            {
                return false;
            }
        }

        return true;
    }

    private static int GetArrayTypeEnd(ArrayTypeSyntax arrayType)
    {
        var source = arrayType.Source;
        var bytes = source.Bytes;
        var position = SkipTrivia(source, GetEnd(arrayType.ElementType));
        if (position < bytes.Length && bytes[position] == (byte)'[')
        {
            position = SkipTrivia(source, position + 1);
            if (position < bytes.Length && bytes[position] == (byte)']')
            {
                return position + 1;
            }
        }

        return arrayType.Span.End;
    }

    private static int GetPostfixEnd(PostfixUnaryExpressionSyntax postfix)
    {
        var source = postfix.Source;
        var operandEnd = GetEnd(postfix.Operand);
        var operatorText = postfix.OperatorToken.GetText();
        var operatorPos = FindFirstToken(source, operandEnd, source.Bytes.Length, operatorText);
        return operatorPos >= 0 ? operatorPos + operatorText.Length : operandEnd + operatorText.Length;
    }

    private static int GetVariableDeclarationEnd(VariableDeclarationSyntax variable)
    {
        var source = variable.Source;
        var end = GetEnd(variable.Name);
        if (variable.HasExclamation)
        {
            var position = SkipTrivia(source, end);
            if (position < source.Bytes.Length && source.Bytes[position] == (byte)'!')
            {
                end = position + 1;
            }
        }

        if (variable.Type is not null)
        {
            end = Math.Max(end, GetEnd(variable.Type));
        }

        if (variable.Initializer is not null)
        {
            end = Math.Max(end, GetEnd(variable.Initializer));
        }

        return Math.Max(end, variable.Span.End);
    }

    private static int GetVariableDeclarationListEnd(VariableDeclarationListSyntax list)
    {
        var end = list.Span.End;
        foreach (var declaration in list.Declarations)
        {
            end = Math.Max(end, GetEnd(declaration));
        }

        return end;
    }

    private static int GetParameterEnd(ParameterSyntax parameter)
    {
        var source = parameter.Source;
        var end = GetEnd(parameter.Name);
        if (parameter.IsOptional)
        {
            var position = SkipTrivia(source, end);
            if (position < source.Bytes.Length && source.Bytes[position] == (byte)'?')
            {
                end = position + 1;
            }
        }

        if (parameter.Type is not null)
        {
            end = Math.Max(end, GetEnd(parameter.Type));
        }

        if (parameter.Initializer is not null)
        {
            end = Math.Max(end, GetEnd(parameter.Initializer));
        }

        return Math.Max(end, parameter.Span.End);
    }

    private static int GetPropertyDeclarationEnd(PropertyDeclarationSyntax property)
    {
        var source = property.Source;
        var end = Math.Max(GetEnd(property.Name), property.Span.End);
        if (property.Type is not null)
        {
            end = Math.Max(end, GetEnd(property.Type));
        }

        if (property.Initializer is not null)
        {
            end = Math.Max(end, GetEnd(property.Initializer));
        }

        return IncludeTrailingSemicolon(source, end);
    }

    private static int GetBindingElementEnd(BindingElementSyntax element)
    {
        var end = GetEnd(element.Name);
        if (element.PropertyName is not null)
        {
            end = Math.Max(end, GetEnd(element.PropertyName));
        }

        if (element.Initializer is not null)
        {
            end = Math.Max(end, GetEnd(element.Initializer));
        }

        return Math.Max(end, element.Span.End);
    }

    private static int GetTypeParameterEnd(TypeParameterSyntax parameter)
    {
        var end = Math.Max(GetEnd(parameter.Name), parameter.Span.End);
        if (parameter.Constraint is not null)
        {
            end = Math.Max(end, GetEnd(parameter.Constraint));
        }

        if (parameter.Default is not null)
        {
            end = Math.Max(end, GetEnd(parameter.Default));
        }

        return end;
    }

    private static int GetPropertySignatureEnd(PropertySignatureSyntax property)
    {
        var end = Math.Max(GetEnd(property.Name), property.Span.End);
        if (property.Type is not null)
        {
            end = Math.Max(end, GetEnd(property.Type));
        }

        return IncludeTrailingSemicolon(property.Source, end);
    }

    private static int GetMethodSignatureEnd(MethodSignatureSyntax method)
    {
        var end = Math.Max(GetEnd(method.Name), method.Span.End);
        foreach (var parameter in method.Parameters)
        {
            end = Math.Max(end, GetParameterEnd(parameter));
        }

        if (method.ReturnType is not null)
        {
            end = Math.Max(end, GetEnd(method.ReturnType));
        }

        return IncludeTrailingSemicolon(method.Source, end);
    }

    private static int GetSignatureEnd(SourceText source, IReadOnlyList<ParameterSyntax> parameters, TypeSyntax? returnType, int spanEnd)
    {
        var end = spanEnd;
        foreach (var parameter in parameters)
        {
            end = Math.Max(end, GetParameterEnd(parameter));
        }

        if (returnType is not null)
        {
            end = Math.Max(end, GetEnd(returnType));
        }

        return IncludeTrailingSemicolon(source, end);
    }

    private static int IncludeTrailingSemicolon(SourceText source, int end)
    {
        var position = end;
        while (position < source.Bytes.Length && source.Bytes[position] is (byte)' ' or (byte)'\t')
        {
            position++;
        }

        return position < source.Bytes.Length && source.Bytes[position] == (byte)';'
            ? position + 1
            : end;
    }

    private static int IncludeClosingDelimiter(SourceText source, int end, byte delimiter)
    {
        if (end > 0 && end <= source.Bytes.Length && source.Bytes[end - 1] == delimiter)
        {
            return end;
        }

        var position = SkipTrivia(source, end);
        return position < source.Bytes.Length && source.Bytes[position] == delimiter ? position + 1 : end;
    }

    private static int GetModuleEnd(ModuleDeclarationSyntax module)
    {
        var closeBrace = FindLastByte(module.Source, module.Span.Start, module.Span.End, (byte)'}');
        return closeBrace >= 0 ? Math.Max(module.Span.End, closeBrace + 1) : module.Span.End;
    }
}
