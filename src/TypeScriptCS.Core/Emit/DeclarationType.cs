using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

internal abstract record DeclaredType;

internal sealed record SyntaxDeclaredType(TypeSyntax Syntax, bool MapSource = true) : DeclaredType;

internal sealed record NamedDeclaredType(
    string Name,
    ClassDeclarationSyntax? ClassDeclaration = null,
    SourceFileSyntax? SourceFile = null,
    bool IsClassReference = false,
    TypeAliasDeclarationSyntax? TypeAlias = null,
    InterfaceDeclarationSyntax? Interface = null,
    IReadOnlyList<TypeSyntax>? TypeArguments = null) : DeclaredType;

internal sealed record ModuleNamespaceDeclaredType(SourceFileSyntax File) : DeclaredType;

internal sealed record KeywordDeclaredType(string Keyword) : DeclaredType;

internal sealed record ArrayDeclaredType(DeclaredType ElementType) : DeclaredType;

internal sealed record TupleDeclaredType(IReadOnlyList<DeclaredType> Types) : DeclaredType;

internal sealed record ObjectDeclaredType(IReadOnlyList<DeclaredProperty> Properties) : DeclaredType;

internal sealed record UnionDeclaredType(IReadOnlyList<DeclaredType> Types) : DeclaredType;

internal sealed record IntersectionDeclaredType(IReadOnlyList<DeclaredType> Types) : DeclaredType;

internal sealed record FunctionDeclaredType(
    IReadOnlyList<TypeParameterSyntax> TypeParameters,
    IReadOnlyList<ParameterSyntax> Parameters,
    DeclaredType ReturnType) : DeclaredType;

internal sealed record DeclaredProperty(string Name, bool Optional, DeclaredType Type, NameSyntax? NameNode = null);

internal sealed class DeclaredTypePrinter(
    CodeWriter writer,
    TypePrinter typePrinter,
    Func<NamedDeclaredType, string>? resolveNamedType = null)
{
    public void Print(DeclaredType type, TypePrintContext? context = null)
    {
        switch (type)
        {
            case SyntaxDeclaredType syntax:
                if (syntax.MapSource)
                {
                    typePrinter.Print(syntax.Syntax, context);
                }
                else
                {
                    typePrinter.PrintSynthesized(syntax.Syntax, context);
                }

                break;
            case NamedDeclaredType named:
                if (named.IsClassReference)
                {
                    writer.Write("typeof ");
                }

                writer.Write(resolveNamedType?.Invoke(named) ?? named.Name);
                if (named.TypeArguments is { Count: > 0 } typeArguments)
                {
                    writer.Write('<');
                    for (var i = 0; i < typeArguments.Count; i++)
                    {
                        if (i > 0)
                        {
                            writer.Write(", ");
                        }

                        typePrinter.Print(typeArguments[i], context);
                    }

                    writer.Write('>');
                }

                break;
            case KeywordDeclaredType keyword:
                writer.Write(keyword.Keyword);
                break;
            case ArrayDeclaredType array:
                if (array.ElementType is UnionDeclaredType or FunctionDeclaredType)
                {
                    writer.Write('(');
                    Print(array.ElementType, context);
                    writer.Write(')');
                }
                else
                {
                    Print(array.ElementType, context);
                }

                writer.Write("[]");
                break;
            case TupleDeclaredType tuple:
                writer.Write('[');
                for (var i = 0; i < tuple.Types.Count; i++)
                {
                    if (i > 0)
                    {
                        writer.Write(", ");
                    }

                    Print(tuple.Types[i], context);
                }

                writer.Write(']');
                break;
            case ObjectDeclaredType objectType:
                PrintObject(objectType, context);
                break;
            case UnionDeclaredType union:
                for (var i = 0; i < union.Types.Count; i++)
                {
                    if (i > 0)
                    {
                        writer.Write(" | ");
                    }

                    Print(union.Types[i], context);
                }

                break;
            case IntersectionDeclaredType intersection:
                for (var i = 0; i < intersection.Types.Count; i++)
                {
                    if (i > 0)
                    {
                        writer.Write(" & ");
                    }

                    var member = intersection.Types[i];
                    if (member is UnionDeclaredType or FunctionDeclaredType)
                    {
                        writer.Write('(');
                        Print(member, context);
                        writer.Write(')');
                    }
                    else
                    {
                        Print(member, context);
                    }
                }

                break;
            case FunctionDeclaredType function:
                var functionContext = typePrinter.PrintTypeParameters(function.TypeParameters, context);
                writer.Write('(');
                for (var i = 0; i < function.Parameters.Count; i++)
                {
                    if (i > 0)
                    {
                        writer.Write(", ");
                    }

                    var parameter = function.Parameters[i];
                    if (parameter.IsRest)
                    {
                        writer.Write("...");
                    }

                    writer.WriteUtf8(parameter.Name.Source.Slice(parameter.Name.Span));
                    if (parameter.IsOptional || parameter.Initializer is not null)
                    {
                        writer.Write('?');
                    }

                    writer.Write(": ");
                    if (parameter.Type is not null)
                    {
                        typePrinter.Print(parameter.Type, functionContext);
                    }
                    else
                    {
                        writer.Write("any");
                    }
                }

                writer.Write(") => ");
                Print(function.ReturnType, functionContext);
                break;
        }
    }

    private void PrintObject(ObjectDeclaredType objectType, TypePrintContext? context)
    {
        if (objectType.Properties.Count == 0)
        {
            writer.Write("{}");
            return;
        }

        writer.Write('{');
        writer.WriteLine();
        writer.Indent();
        foreach (var property in objectType.Properties)
        {
            if (property.NameNode is not null)
            {
                typePrinter.PrintSourceName(property.NameNode);
            }
            else
            {
                writer.Write(property.Name);
            }

            if (property.Optional)
            {
                writer.Write('?');
            }

            writer.Write(": ");
            Print(property.Type, context);
            writer.WriteLine(";");
        }

        writer.Unindent();
        writer.Write('}');
    }
}
