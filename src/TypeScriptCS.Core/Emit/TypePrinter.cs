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
            case FunctionTypeSyntax function:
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

    public void PrintParameter(ParameterSyntax parameter)
    {
        if ((parameter.Modifiers & (SyntaxModifiers.Public | SyntaxModifiers.Private | SyntaxModifiers.Protected | SyntaxModifiers.Readonly)) != 0)
        {
            // Structurally typed declarations do not include constructor parameter modifiers in function types.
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

    private void PrintTypeArguments(IReadOnlyList<TypeSyntax> typeArguments)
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

    private void PrintTypeElement(TypeElementSyntax member)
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
        }
    }

    private void WriteIdentifier(SyntaxNode identifier) => writer.WriteUtf8(identifier.Source.Slice(identifier.Span));
}
