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
    IReadOnlyList<TypeSyntax>? TypeArguments = null,
    ModuleDeclarationSyntax? Module = null) : DeclaredType;

internal sealed record ModuleNamespaceDeclaredType(SourceFileSyntax File) : DeclaredType;

internal sealed record UniqueSymbolDeclaredType(
    string SymbolName,
    SourceFileSyntax? SourceFile = null) : DeclaredType;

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

internal sealed record DeclaredProperty(
    string Name,
    bool Optional,
    DeclaredType Type,
    NameSyntax? NameNode = null,
    bool ReuseTypeAnnotation = false,
    string? NonSerializablePropertyName = null,
    TypeSyntax? AnnotationSyntax = null,
    bool MapNameNode = true);

internal static class DeclaredBindingPattern
{
    public static bool IsOmittedArrayElement(BindingElementSyntax element)
    {
        if (element.PropertyName is not null || element.Initializer is not null || element.IsRest)
        {
            return false;
        }

        if (element.Name.Span.Length == 0)
        {
            return true;
        }

        // The parser represents an elision in an array binding pattern as a synthetic
        // identifier spanning the consumed comma (for example `[, , z]`).
        return element.Name is IdentifierNameSyntax &&
               element.Name.Span.Length == 1 &&
               element.Name.Source.Bytes[element.Name.Span.Start] == (byte)',';
    }

    public static void Write(CodeWriter writer, NameSyntax name)
    {
        switch (name)
        {
            case ObjectBindingPatternSyntax objectPattern:
                if (objectPattern.Elements.Count == 0)
                {
                    writer.Write("{}");
                    break;
                }

                writer.Write("{ ");
                for (var i = 0; i < objectPattern.Elements.Count; i++)
                {
                    if (i > 0)
                    {
                        writer.Write(", ");
                    }

                    var element = objectPattern.Elements[i];
                    if (element.IsRest)
                    {
                        writer.Write("...");
                    }

                    if (element.PropertyName is not null)
                    {
                        Write(writer, element.PropertyName);
                        writer.Write(": ");
                    }

                    Write(writer, element.Name);
                }

                writer.Write(" }");
                break;
            case ArrayBindingPatternSyntax arrayPattern:
                writer.Write('[');
                for (var i = 0; i < arrayPattern.Elements.Count; i++)
                {
                    if (i > 0)
                    {
                        writer.Write(", ");
                    }

                    var element = arrayPattern.Elements[i];
                    if (IsOmittedArrayElement(element))
                    {
                        continue;
                    }

                    if (element.IsRest)
                    {
                        writer.Write("...");
                    }

                    Write(writer, element.Name);
                }

                writer.Write(']');
                break;
            default:
                writer.WriteUtf8(name.Source.Slice(name.Span));
                break;
        }
    }

    public static DeclaredType InferType(NameSyntax name)
    {
        if (name is ObjectBindingPatternSyntax objectPattern)
        {
            var properties = new List<DeclaredProperty>();
            foreach (var element in objectPattern.Elements)
            {
                if (element.IsRest)
                {
                    continue;
                }

                var propertyName = element.PropertyName ?? (element.Name is IdentifierNameSyntax ? element.Name : null);
                var propertyType = element.Initializer is not null
                    ? InferInitializerType(element.Initializer)
                    : element.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax
                        ? InferType(element.Name)
                        : new KeywordDeclaredType("any");
                properties.Add(new DeclaredProperty(
                    propertyName is null ? element.Name.Text : propertyName.Text,
                    element.Initializer is not null,
                    propertyType,
                    propertyName));
            }

            return new ObjectDeclaredType(properties);
        }

        if (name is ArrayBindingPatternSyntax arrayPattern)
        {
            var types = new List<DeclaredType>();
            foreach (var element in arrayPattern.Elements)
            {
                if (IsOmittedArrayElement(element))
                {
                    types.Add(new KeywordDeclaredType("any"));
                }
                else if (element.Initializer is not null)
                {
                    types.Add(InferInitializerType(element.Initializer));
                }
                else if (element.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
                {
                    types.Add(InferType(element.Name));
                }
                else
                {
                    types.Add(new KeywordDeclaredType("any"));
                }
            }

            return new TupleDeclaredType(types);
        }

        return new KeywordDeclaredType("any");
    }

    private static DeclaredType InferInitializerType(ExpressionSyntax initializer) => initializer switch
    {
        LiteralExpressionSyntax literal => literal.Kind switch
        {
            SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral => new KeywordDeclaredType("string"),
            SyntaxKind.NumericLiteralExpression => new KeywordDeclaredType("number"),
            SyntaxKind.TrueLiteralExpression or SyntaxKind.FalseLiteralExpression => new KeywordDeclaredType("boolean"),
            SyntaxKind.BigIntLiteralExpression => new KeywordDeclaredType("bigint"),
            _ => new KeywordDeclaredType("any"),
        },
        PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.PlusToken or SyntaxKind.MinusToken, Operand: LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression } } =>
            new KeywordDeclaredType("number"),
        _ => new KeywordDeclaredType("any"),
    };
}

internal sealed class DeclaredTypePrinter(
    CodeWriter writer,
    TypePrinter typePrinter,
    Func<NamedDeclaredType, string>? resolveNamedType = null)
{
    public void Print(TypeSyntax syntax, TypePrintContext? context = null) => typePrinter.Print(syntax, context);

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
            case UniqueSymbolDeclaredType:
                // Inferred unique-symbol values widen to `symbol` during declaration serialization
                // when the declaration itself is not the unique-symbol declaration.
                writer.Write("symbol");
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

                    DeclaredBindingPattern.Write(writer, parameter.Name);
                    if (parameter.IsOptional || parameter.Initializer is not null)
                    {
                        writer.Write('?');
                    }

                    writer.Write(": ");
                    if (parameter.Type is not null)
                    {
                        typePrinter.Print(parameter.Type, functionContext);
                    }
                    else if (parameter.Initializer is null &&
                             parameter.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
                    {
                        Print(DeclaredBindingPattern.InferType(parameter.Name), functionContext);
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
            if (property.NameNode is not null && property.MapNameNode)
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
            if (property.AnnotationSyntax is not null)
            {
                typePrinter.PrintSynthesized(property.AnnotationSyntax, context);
            }
            else
            {
                Print(property.Type, context);
            }

            writer.WriteLine(";");
        }

        writer.Unindent();
        writer.Write('}');
    }
}
