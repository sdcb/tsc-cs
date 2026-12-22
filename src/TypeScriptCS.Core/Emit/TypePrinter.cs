using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed class TypePrinter(CodeWriter writer)
{
    public void Print(TypeSyntax type)
    {
        switch (type)
        {
            case KeywordTypeSyntax keyword:
                writer.Write(keyword.Keyword.GetText());
                break;
            case LiteralTypeSyntax literal:
                writer.WriteUtf8(literal.Literal.Source.Slice(literal.Literal.Span));
                break;
            case TypeReferenceSyntax reference:
                WriteIdentifier(reference.TypeName);
                PrintTypeArguments(reference.TypeArguments);
                break;
            case ArrayTypeSyntax array:
                Print(array.ElementType);
                writer.Write("[]");
                break;
            case TupleTypeSyntax tuple:
                writer.Write('[');
                for (var i = 0; i < tuple.Elements.Count; i++)
                {
                    if (i > 0)
                    {
                        writer.Write(", ");
                    }

                    Print(tuple.Elements[i]);
                }

                writer.Write(']');
                break;
            case UnionTypeSyntax union:
                PrintSeparated(union.Types, " | ");
                break;
            case IntersectionTypeSyntax intersection:
                PrintSeparated(intersection.Types, " & ");
                break;
            case ParenthesizedTypeSyntax parenthesized:
                writer.Write('(');
                Print(parenthesized.Type);
                writer.Write(')');
                break;
            case ObjectTypeSyntax objectType:
                PrintObjectType(objectType.Members);
                break;
            case ConditionalTypeSyntax conditional:
                Print(conditional.CheckType);
                writer.Write(" extends ");
                Print(conditional.ExtendsType);
                writer.Write(" ? ");
                Print(conditional.TrueType);
                writer.Write(" : ");
                Print(conditional.FalseType);
                break;
            case InferTypeSyntax infer:
                writer.Write("infer ");
                WriteIdentifier(infer.Name);
                if (infer.Constraint is not null)
                {
                    writer.Write(" extends ");
                    Print(infer.Constraint);
                }

                break;
            case MappedTypeSyntax mapped:
                PrintMappedType(mapped);
                break;
            case IndexedAccessTypeSyntax indexed:
                Print(indexed.ObjectType);
                writer.Write('[');
                Print(indexed.IndexType);
                writer.Write(']');
                break;
            case KeyOfTypeSyntax keyOf:
                writer.Write("keyof ");
                Print(keyOf.Type);
                break;
            case TypeOperatorSyntax typeOperator:
                writer.Write(typeOperator.OperatorToken.GetText());
                writer.Write(' ');
                Print(typeOperator.Type);
                break;
            case TypeQuerySyntax query:
                writer.Write("typeof ");
                WriteIdentifier(query.ExpressionName);
                PrintTypeArguments(query.TypeArguments);
                break;
            case ThisTypeSyntax:
                writer.Write("this");
                break;
            case RestTypeSyntax rest:
                writer.Write("...");
                Print(rest.Type);
                break;
            case OptionalTypeSyntax optional:
                Print(optional.Type);
                writer.Write('?');
                break;
            case NamedTupleMemberSyntax named:
                if (named.IsRest)
                {
                    writer.Write("...");
                }

                WriteIdentifier(named.Name);
                if (named.IsOptional)
                {
                    writer.Write('?');
                }

                writer.Write(": ");
                Print(named.Type);
                break;
            case TypePredicateSyntax predicate:
                if (predicate.IsAsserts)
                {
                    writer.Write("asserts ");
                }

                WriteIdentifier(predicate.ParameterName);
                if (predicate.Type is not null)
                {
                    writer.Write(" is ");
                    Print(predicate.Type);
                }

                break;
            case ImportTypeSyntax importType:
                if (importType.IsTypeOf)
                {
                    writer.Write("typeof ");
                }

                writer.Write("import(");
                Print(importType.Argument);
                if (importType.Attributes is not null)
                {
                    writer.Write(", ");
                    Print(importType.Attributes);
                }

                writer.Write(')');
                if (importType.Qualifier is not null)
                {
                    writer.Write('.');
                    WriteIdentifier(importType.Qualifier);
                }

                PrintTypeArguments(importType.TypeArguments);
                break;
            case TemplateLiteralTypeSyntax template:
                writer.WriteUtf8(template.Head.Source.Slice(template.Head.Span));
                foreach (var templateSpan in template.Spans)
                {
                    Print(templateSpan.Type);
                    writer.WriteUtf8(templateSpan.Literal.Source.Slice(templateSpan.Literal.Span));
                }

                break;
            case FunctionTypeSyntax function:
                if (function.IsConstructor)
                {
                    writer.Write("new ");
                }

                PrintTypeParameters(function.TypeParameters);
                writer.Write('(');
                for (var i = 0; i < function.Parameters.Count; i++)
                {
                    if (i > 0)
                    {
                        writer.Write(", ");
                    }

                    PrintParameter(function.Parameters[i]);
                }

                writer.Write(") => ");
                if (function.ReturnType is null)
                {
                    writer.Write("void");
                }
                else
                {
                    Print(function.ReturnType);
                }

                break;
            default:
                writer.Write(type.Text);
                break;
        }
    }

    public void PrintTypeParameters(IReadOnlyList<TypeParameterSyntax> typeParameters)
    {
        if (typeParameters.Count == 0)
        {
            return;
        }

        writer.Write('<');
        for (var i = 0; i < typeParameters.Count; i++)
        {
            if (i > 0)
            {
                writer.Write(", ");
            }

            var parameter = typeParameters[i];
            WriteIdentifier(parameter.Name);
            if (parameter.Constraint is not null)
            {
                writer.Write(" extends ");
                Print(parameter.Constraint);
            }

            if (parameter.Default is not null)
            {
                writer.Write(" = ");
                Print(parameter.Default);
            }
        }

        writer.Write('>');
    }

    public void PrintParameter(ParameterSyntax parameter, bool includeParameterProperties = false)
    {
        if (includeParameterProperties)
        {
            if ((parameter.Modifiers & SyntaxModifiers.Public) != 0) writer.Write("public ");
            if ((parameter.Modifiers & SyntaxModifiers.Private) != 0) writer.Write("private ");
            if ((parameter.Modifiers & SyntaxModifiers.Protected) != 0) writer.Write("protected ");
            if ((parameter.Modifiers & SyntaxModifiers.Readonly) != 0) writer.Write("readonly ");
        }

        if (parameter.IsRest)
        {
            writer.Write("...");
        }

        WriteIdentifier(parameter.Name);
        if (parameter.IsOptional)
        {
            writer.Write('?');
        }

        if (parameter.Type is not null)
        {
            writer.Write(": ");
            Print(parameter.Type);
        }
    }

    public void PrintTypeArguments(IReadOnlyList<TypeSyntax> typeArguments)
    {
        if (typeArguments.Count == 0)
        {
            return;
        }

        writer.Write('<');
        PrintSeparated(typeArguments, ", ");
        writer.Write('>');
    }

    private void PrintSeparated(IReadOnlyList<TypeSyntax> types, string separator)
    {
        for (var i = 0; i < types.Count; i++)
        {
            if (i > 0)
            {
                writer.Write(separator);
            }

            Print(types[i]);
        }
    }

    private void PrintObjectType(IReadOnlyList<TypeElementSyntax> members)
    {
        writer.Write('{');
        writer.WriteLine();
        writer.Indent();
        foreach (var member in members)
        {
            PrintTypeElement(member);
            writer.WriteLine();
        }

        writer.Unindent();
        writer.Write('}');
    }

    private void PrintMappedType(MappedTypeSyntax mapped)
    {
        writer.Write('{');
        writer.WriteLine();
        writer.Indent();
        if ((mapped.Modifiers & SyntaxModifiers.Readonly) != 0)
        {
            writer.Write("readonly ");
        }

        writer.Write('[');
        WriteIdentifier(mapped.TypeParameterName);
        writer.Write(" in ");
        Print(mapped.Constraint);
        if (mapped.NameType is not null)
        {
            writer.Write(" as ");
            Print(mapped.NameType);
        }

        writer.Write(']');
        if (mapped.QuestionToken is not null)
        {
            writer.Write('?');
        }

        if (mapped.Type is not null)
        {
            writer.Write(": ");
            Print(mapped.Type);
        }

        writer.Write(';');
        writer.WriteLine();
        writer.Unindent();
        writer.Write('}');
    }

    public void PrintTypeElement(TypeElementSyntax member)
    {
        switch (member)
        {
            case PropertySignatureSyntax property:
                if ((property.Modifiers & SyntaxModifiers.Readonly) != 0)
                {
                    writer.Write("readonly ");
                }

                WriteIdentifier(property.Name);
                if (property.IsOptional)
                {
                    writer.Write('?');
                }

                if (property.Type is not null)
                {
                    writer.Write(": ");
                    Print(property.Type);
                }

                writer.Write(';');
                break;
            case IndexSignatureSyntax index:
                if ((index.Modifiers & SyntaxModifiers.Readonly) != 0)
                {
                    writer.Write("readonly ");
                }

                writer.Write('[');
                WriteIdentifier(index.ParameterName);
                writer.Write(": ");
                Print(index.KeyType);
                writer.Write("]: ");
                Print(index.ValueType);
                writer.Write(';');
                break;
            case MethodSignatureSyntax method:
                if ((method.Modifiers & SyntaxModifiers.Readonly) != 0)
                {
                    writer.Write("readonly ");
                }

                if (method.AccessorKind == AccessorKind.Get)
                {
                    writer.Write("get ");
                }
                else if (method.AccessorKind == AccessorKind.Set)
                {
                    writer.Write("set ");
                }

                WriteIdentifier(method.Name);
                if (method.IsOptional)
                {
                    writer.Write('?');
                }

                PrintTypeParameters(method.TypeParameters);
                writer.Write('(');
                for (var i = 0; i < method.Parameters.Count; i++)
                {
                    if (i > 0)
                    {
                        writer.Write(", ");
                    }

                    PrintParameter(method.Parameters[i]);
                }

                writer.Write(')');
                if (method.ReturnType is not null)
                {
                    writer.Write(": ");
                    Print(method.ReturnType);
                }

                writer.Write(';');
                break;
            case CallSignatureSyntax call:
                PrintSignature(call.TypeParameters, call.Parameters, call.ReturnType, isConstruct: false);
                break;
            case ConstructSignatureSyntax construct:
                PrintSignature(construct.TypeParameters, construct.Parameters, construct.ReturnType, isConstruct: true);
                break;
        }
    }

    private void PrintSignature(
        IReadOnlyList<TypeParameterSyntax> typeParameters,
        IReadOnlyList<ParameterSyntax> parameters,
        TypeSyntax? returnType,
        bool isConstruct)
    {
        if (isConstruct)
        {
            writer.Write("new ");
        }

        PrintTypeParameters(typeParameters);
        writer.Write('(');
        for (var i = 0; i < parameters.Count; i++)
        {
            if (i > 0)
            {
                writer.Write(", ");
            }

            PrintParameter(parameters[i]);
        }

        writer.Write(')');
        if (returnType is not null)
        {
            writer.Write(": ");
            Print(returnType);
        }

        writer.Write(';');
    }

    private void WriteIdentifier(SyntaxNode identifier) => writer.WriteUtf8(identifier.Source.Slice(identifier.Span));
}
