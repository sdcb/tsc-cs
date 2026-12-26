using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

internal abstract record DeclaredType;

internal sealed record SyntaxDeclaredType(
    TypeSyntax Syntax,
    bool MapSource = true,
    IReadOnlyDictionary<string, string>? Renames = null) : DeclaredType;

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

internal sealed record PromiseDeclaredType(DeclaredType ElementType) : DeclaredType;

internal sealed record UniqueSymbolDeclaredType(
    string SymbolName,
    SourceFileSyntax? SourceFile = null) : DeclaredType;

internal sealed record KeywordDeclaredType(string Keyword) : DeclaredType;

internal sealed record LiteralDeclaredType(string Text, string? KeyName = null, bool IsNumeric = false) : DeclaredType;

internal sealed record ArrayDeclaredType(DeclaredType ElementType, bool IsReadonly = false) : DeclaredType;

internal sealed record TupleDeclaredType(
    IReadOnlyList<DeclaredType> Types,
    IReadOnlyList<bool>? OptionalElements = null) : DeclaredType;

internal sealed record ObjectDeclaredType(IReadOnlyList<DeclaredProperty> Properties) : DeclaredType;

internal sealed record UnionDeclaredType(IReadOnlyList<DeclaredType> Types) : DeclaredType;

internal sealed record IntersectionDeclaredType(IReadOnlyList<DeclaredType> Types) : DeclaredType;

internal sealed record FunctionDeclaredType(
    IReadOnlyList<TypeParameterSyntax> TypeParameters,
    IReadOnlyList<ParameterSyntax> Parameters,
    DeclaredType ReturnType,
    bool IsConstructor = false,
    bool IsAbstract = false,
    IReadOnlyList<DeclaredType?>? ParameterTypes = null,
    IReadOnlyDictionary<string, string>? TypeParameterRenames = null) : DeclaredType;

internal sealed record OverloadedFunctionDeclaredType(
    IReadOnlyList<FunctionDeclaredType> Signatures) : DeclaredType;

internal sealed record DeclaredProperty(
    string Name,
    bool Optional,
    DeclaredType Type,
    NameSyntax? NameNode = null,
    bool ReuseTypeAnnotation = false,
    string? NonSerializablePropertyName = null,
    TypeSyntax? AnnotationSyntax = null,
    bool MapNameNode = true,
    bool IsMethod = false,
    bool IsReadonly = false);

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

                if (DeclarationEmitter.HasTrailingCommaBeforeClosing(
                        objectPattern.Source,
                        objectPattern.Elements[^1].Span,
                        objectPattern.Span,
                        '}'))
                {
                    writer.Write(',');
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

                if (arrayPattern.Elements.Count > 0 &&
                    DeclarationEmitter.HasTrailingCommaBeforeClosing(
                        arrayPattern.Source,
                        arrayPattern.Elements[^1].Span,
                        arrayPattern.Span,
                        ']'))
                {
                    writer.Write(',');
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
    Func<NamedDeclaredType, string>? resolveNamedType = null,
    Func<ModuleNamespaceDeclaredType, string>? resolveModuleNamespaceType = null)
{
    public void Print(TypeSyntax syntax, TypePrintContext? context = null) => typePrinter.Print(syntax, context);

    public void Print(DeclaredType type, TypePrintContext? context = null)
    {
        switch (type)
        {
            case SyntaxDeclaredType syntax:
                var syntaxContext = syntax.Renames is { Count: > 0 }
                    ? (context is null
                        ? new TypePrintContext { Renames = new Dictionary<string, string>(syntax.Renames, StringComparer.Ordinal) }
                        : context.WithRenames(syntax.Renames))
                    : context;
                if (syntax.MapSource)
                {
                    typePrinter.Print(syntax.Syntax, syntaxContext);
                }
                else
                {
                    typePrinter.PrintSynthesized(syntax.Syntax, syntaxContext);
                }

                break;
            case NamedDeclaredType named:
                if (named.IsClassReference)
                {
                    writer.Write("typeof ");
                }

                var resolvedName = resolveNamedType?.Invoke(named) ?? named.Name;
                if (named.SourceFile is null &&
                    context?.Renames.TryGetValue(named.Name, out var renamedName) == true)
                {
                    resolvedName = renamedName;
                }

                writer.Write(resolvedName);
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
            case ModuleNamespaceDeclaredType moduleNamespace:
                writer.Write(resolveModuleNamespaceType?.Invoke(moduleNamespace) ?? "typeof import(\"\")");
                break;
            case PromiseDeclaredType promise:
                writer.Write("Promise<");
                Print(promise.ElementType, context);
                writer.Write('>');
                break;
            case UniqueSymbolDeclaredType:
                // Inferred unique-symbol values widen to `symbol` during declaration serialization
                // when the declaration itself is not the unique-symbol declaration.
                writer.Write("symbol");
                break;
            case KeywordDeclaredType keyword:
                writer.Write(keyword.Keyword);
                break;
            case LiteralDeclaredType literal:
                writer.Write(literal.Text);
                break;
            case ArrayDeclaredType array:
                if (array.IsReadonly)
                {
                    writer.Write("readonly ");
                }

                if (NeedsParenthesesInArrayElement(array.ElementType))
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

                    var optional = tuple.OptionalElements is { } optionalElements &&
                        i < optionalElements.Count &&
                        optionalElements[i];
                    if (optional && NeedsParenthesesInOptionalTupleElement(tuple.Types[i]))
                    {
                        writer.Write('(');
                        Print(tuple.Types[i], context);
                        writer.Write(')');
                    }
                    else
                    {
                        Print(tuple.Types[i], context);
                    }

                    if (optional)
                    {
                        writer.Write('?');
                    }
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

                    var member = union.Types[i];
                    if (NeedsParenthesesInUnion(member))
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
            case IntersectionDeclaredType intersection:
                for (var i = 0; i < intersection.Types.Count; i++)
                {
                    if (i > 0)
                    {
                        writer.Write(" & ");
                    }

                    var member = intersection.Types[i];
                    if (NeedsParenthesesInIntersection(member))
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
                if (function.IsConstructor)
                {
                    if (function.IsAbstract)
                    {
                        writer.Write("abstract ");
                    }

                    writer.Write("new ");
                }

                var typeParameterContext = function.TypeParameterRenames is { Count: > 0 }
                    ? (context ?? new TypePrintContext()).WithRenames(function.TypeParameterRenames)
                    : context;
                var functionContext = typePrinter.PrintTypeParameters(function.TypeParameters, typeParameterContext);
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
                    if (function.ParameterTypes is { } parameterTypes &&
                        i < parameterTypes.Count &&
                        parameterTypes[i] is { } convertedParameterType)
                    {
                        Print(convertedParameterType, functionContext);
                    }
                    else if (parameter.Type is not null)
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

    private static bool NeedsParenthesesInArrayElement(DeclaredType type) =>
        type is UnionDeclaredType or IntersectionDeclaredType or FunctionDeclaredType or
        SyntaxDeclaredType
        {
            Syntax: UnionTypeSyntax or IntersectionTypeSyntax or FunctionTypeSyntax or ConditionalTypeSyntax,
        };

    private static bool NeedsParenthesesInOptionalTupleElement(DeclaredType type) =>
        type is UnionDeclaredType or IntersectionDeclaredType or FunctionDeclaredType or
        SyntaxDeclaredType
        {
            Syntax: UnionTypeSyntax or IntersectionTypeSyntax or FunctionTypeSyntax or ConditionalTypeSyntax,
        };

    private static bool NeedsParenthesesInUnion(DeclaredType type) =>
        type is FunctionDeclaredType or
        SyntaxDeclaredType
        {
            Syntax: FunctionTypeSyntax or ConditionalTypeSyntax,
        };

    private static bool NeedsParenthesesInIntersection(DeclaredType type) =>
        type is UnionDeclaredType or FunctionDeclaredType or
        SyntaxDeclaredType
        {
            Syntax: UnionTypeSyntax or FunctionTypeSyntax or ConditionalTypeSyntax,
        };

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
            if (property.IsReadonly)
            {
                writer.Write("readonly ");
            }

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

            if (property.IsMethod && property.Type is FunctionDeclaredType methodType)
            {
                var methodContext = typePrinter.PrintTypeParameters(methodType.TypeParameters, context);
                writer.Write('(');
                for (var i = 0; i < methodType.Parameters.Count; i++)
                {
                    if (i > 0)
                    {
                        writer.Write(", ");
                    }

                    var parameter = methodType.Parameters[i];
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
                    if (methodType.ParameterTypes is { } methodParameterTypes &&
                        i < methodParameterTypes.Count &&
                        methodParameterTypes[i] is { } convertedMethodParameterType)
                    {
                        Print(convertedMethodParameterType, methodContext);
                    }
                    else if (parameter.Type is not null)
                    {
                        typePrinter.Print(parameter.Type, methodContext);
                    }
                    else if (parameter.Initializer is null &&
                             parameter.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
                    {
                        Print(DeclaredBindingPattern.InferType(parameter.Name), methodContext);
                    }
                    else
                    {
                        writer.Write("any");
                    }
                }

                writer.Write("): ");
                Print(methodType.ReturnType, methodContext);
                writer.WriteLine(";");
                continue;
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
