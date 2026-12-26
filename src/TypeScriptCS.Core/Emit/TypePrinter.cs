using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed class TypePrintContext
{
    public static TypePrintContext Empty { get; } = new();

    public HashSet<string> ScopeNames { get; init; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> Renames { get; init; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> InferRenames { get; init; } = new(StringComparer.Ordinal);

    public Dictionary<string, TypeSyntax> ValueTypeAnnotations { get; init; } = new(StringComparer.Ordinal);

    public bool ResolveValueQueries { get; init; }

    public TypePrintContext WithResolveValueQueries(bool resolve) => new()
    {
        ScopeNames = ScopeNames,
        Renames = Renames,
        InferRenames = InferRenames,
        ValueTypeAnnotations = ValueTypeAnnotations,
        ResolveValueQueries = resolve,
    };

    public TypePrintContext WithInferRenames(Dictionary<string, string> inferRenames, bool mergeIntoRenames = false)
    {
        var renames = Renames;
        if (mergeIntoRenames && inferRenames.Count > 0)
        {
            renames = new Dictionary<string, string>(Renames, StringComparer.Ordinal);
            foreach (var pair in inferRenames)
            {
                renames[pair.Key] = pair.Value;
            }
        }

        return new TypePrintContext
        {
            ScopeNames = ScopeNames,
            Renames = renames,
            InferRenames = inferRenames,
            ValueTypeAnnotations = ValueTypeAnnotations,
            ResolveValueQueries = ResolveValueQueries,
        };
    }

    public TypePrintContext WithRenames(IReadOnlyDictionary<string, string> additionalRenames)
    {
        var renames = new Dictionary<string, string>(Renames, StringComparer.Ordinal);
        foreach (var pair in additionalRenames)
        {
            renames[pair.Key] = pair.Value;
        }

        return new TypePrintContext
        {
            ScopeNames = ScopeNames,
            Renames = renames,
            InferRenames = InferRenames,
            ValueTypeAnnotations = ValueTypeAnnotations,
            ResolveValueQueries = ResolveValueQueries,
        };
    }
}

public sealed class TypePrinter(
    CodeWriter writer,
    Action<SyntaxNode>? enterNode = null,
    Action<SyntaxNode>? exitNode = null)
{
    private bool _suppressSourceMaps;
    private bool _mappingEnabled = true;

    public void Print(TypeSyntax type) => Print(type, context: null);

    internal void SetMappingEnabled(bool enabled) => _mappingEnabled = enabled;

    public void PrintSynthesized(TypeSyntax type, TypePrintContext? context = null)
    {
        var previous = _suppressSourceMaps;
        _suppressSourceMaps = true;
        try
        {
            Print(type, context);
        }
        finally
        {
            _suppressSourceMaps = previous;
        }
    }

    public void PrintSourceName(SyntaxNode node) => WriteIdentifier(node);

    public void Print(TypeSyntax type, TypePrintContext? context)
    {
        var map = _mappingEnabled && !_suppressSourceMaps && type.Span.Length > 0 && (enterNode is not null || exitNode is not null);
        if (map)
        {
            enterNode?.Invoke(type);
        }

        switch (type)
        {
            case KeywordTypeSyntax keyword:
                writer.Write(keyword.Keyword.GetText());
                break;
            case LiteralTypeSyntax literal:
                writer.WriteUtf8(literal.Literal.Source.Slice(literal.Literal.Span));
                break;
            case TypeReferenceSyntax reference:
                WriteTypeName(reference.TypeName, context);
                PrintTypeArguments(reference.TypeArguments, context);
                break;
            case ArrayTypeSyntax array:
                Print(array.ElementType, context);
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

                    Print(tuple.Elements[i], context);
                }

                writer.Write(']');
                break;
            case UnionTypeSyntax union:
                PrintSeparated(union.Types, " | ", context);
                break;
            case IntersectionTypeSyntax intersection:
                PrintSeparated(intersection.Types, " & ", context);
                break;
            case ParenthesizedTypeSyntax parenthesized:
                writer.Write('(');
                Print(parenthesized.Type, context);
                writer.Write(')');
                break;
            case ObjectTypeSyntax objectType:
                PrintObjectType(objectType.Members, context);
                break;
            case ConditionalTypeSyntax conditional:
                PrintConditionalType(conditional, context);
                break;
            case InferTypeSyntax infer:
                writer.Write("infer ");
                if (context?.InferRenames.TryGetValue(infer.Name.Value, out var inferredName) == true)
                {
                    writer.Write(inferredName);
                }
                else
                {
                    WriteIdentifier(infer.Name);
                }

                if (infer.Constraint is not null)
                {
                    writer.Write(" extends ");
                    Print(infer.Constraint, context);
                }

                break;
            case MappedTypeSyntax mapped:
                PrintMappedType(mapped, context);
                break;
            case IndexedAccessTypeSyntax indexed:
                Print(indexed.ObjectType, context);
                writer.Write('[');
                Print(indexed.IndexType, context);
                writer.Write(']');
                break;
            case KeyOfTypeSyntax keyOf:
                writer.Write("keyof ");
                Print(keyOf.Type, context);
                break;
            case TypeOperatorSyntax typeOperator:
                writer.Write(typeOperator.OperatorToken.GetText());
                writer.Write(' ');
                Print(typeOperator.Type, context);
                break;
            case TypeQuerySyntax query:
                if (context?.ResolveValueQueries == true &&
                    context.ValueTypeAnnotations.TryGetValue(query.ExpressionName.Value, out var resolvedType))
                {
                    Print(resolvedType, context.WithResolveValueQueries(false));
                }
                else
                {
                    writer.Write("typeof ");
                    WriteIdentifier(query.ExpressionName);
                    PrintTypeArguments(query.TypeArguments, context);
                }

                break;
            case ThisTypeSyntax:
                writer.Write("this");
                break;
            case RestTypeSyntax rest:
                writer.Write("...");
                Print(rest.Type, context);
                break;
            case OptionalTypeSyntax optional:
                Print(optional.Type, context);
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
                Print(named.Type, context);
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
                    Print(predicate.Type, context);
                }

                break;
            case ImportTypeSyntax importType:
                if (importType.IsTypeOf)
                {
                    writer.Write("typeof ");
                }

                writer.Write("import(");
                Print(importType.Argument, context);
                if (importType.Attributes is not null)
                {
                    writer.Write(", ");
                    PrintImportTypeAttributes(importType.Attributes, context);
                }

                writer.Write(')');
                if (importType.Qualifier is not null)
                {
                    writer.Write('.');
                    WriteIdentifier(importType.Qualifier);
                }

                PrintTypeArguments(importType.TypeArguments, context);
                break;
            case TemplateLiteralTypeSyntax template:
                writer.WriteUtf8(template.Head.Source.Slice(template.Head.Span));
                foreach (var templateSpan in template.Spans)
                {
                    Print(templateSpan.Type, context);
                    writer.WriteUtf8(templateSpan.Literal.Source.Slice(templateSpan.Literal.Span));
                }

                break;
            case FunctionTypeSyntax function:
                if (function.IsConstructor)
                {
                    if (function.IsAbstract)
                    {
                        writer.Write("abstract ");
                    }

                    writer.Write("new ");
                }

                var functionContext = PrintTypeParameters(function.TypeParameters, context);
                writer.Write('(');
                for (var i = 0; i < function.Parameters.Count; i++)
                {
                    if (i > 0)
                    {
                        writer.Write(", ");
                    }

                    PrintParameter(function.Parameters[i], includeParameterProperties: false, functionContext);
                }

                writer.Write(") => ");
                if (function.ReturnType is null)
                {
                    writer.Write("void");
                }
                else
                {
                    Print(function.ReturnType, functionContext);
                }

                break;
            default:
                writer.Write(type.Text);
                break;
        }

        if (map)
        {
            exitNode?.Invoke(type);
        }
    }

    public TypePrintContext? PrintTypeParameters(IReadOnlyList<TypeParameterSyntax> typeParameters, TypePrintContext? context = null)
    {
        var childContext = PushTypeParameterScope(typeParameters, context, out var printedNames);
        if (typeParameters.Count == 0)
        {
            return childContext;
        }

        writer.Write('<');
        for (var i = 0; i < typeParameters.Count; i++)
        {
            if (i > 0)
            {
                writer.Write(", ");
            }

            var parameter = typeParameters[i];
            if ((parameter.Modifiers & SyntaxModifiers.Const) != 0)
            {
                writer.Write("const ");
            }

            if ((parameter.Modifiers & SyntaxModifiers.In) != 0)
            {
                writer.Write("in ");
            }

            if ((parameter.Modifiers & SyntaxModifiers.Out) != 0)
            {
                writer.Write("out ");
            }

            writer.Write(printedNames[i]);
            if (parameter.Constraint is not null)
            {
                writer.Write(" extends ");
                Print(parameter.Constraint, childContext);
            }

            if (parameter.Default is not null)
            {
                writer.Write(" = ");
                Print(parameter.Default, childContext);
            }
        }

        writer.Write('>');
        return childContext;
    }

    public void PrintParameter(ParameterSyntax parameter, bool includeParameterProperties = false, TypePrintContext? context = null)
    {
        var map = _mappingEnabled && !_suppressSourceMaps && parameter.Span.Length > 0 && (enterNode is not null || exitNode is not null);
        if (map)
        {
            enterNode?.Invoke(parameter);
        }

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
            Print(parameter.Type, context);
        }
        else
        {
            // Declaration emit makes implicit parameter types explicit (for example, call
            // signatures inside interfaces print `(value: any)`).
            writer.Write(": any");
        }

        if (map)
        {
            exitNode?.Invoke(parameter);
        }
    }

    public void PrintTypeArguments(IReadOnlyList<TypeSyntax> typeArguments, TypePrintContext? context = null)
    {
        if (typeArguments.Count == 0)
        {
            return;
        }

        writer.Write('<');
        PrintSeparated(typeArguments, ", ", context);
        writer.Write('>');
    }

    private void PrintSeparated(IReadOnlyList<TypeSyntax> types, string separator, TypePrintContext? context)
    {
        for (var i = 0; i < types.Count; i++)
        {
            if (i > 0)
            {
                writer.Write(separator);
            }

            Print(types[i], context);
        }
    }

    private void PrintObjectType(IReadOnlyList<TypeElementSyntax> members, TypePrintContext? context)
    {
        if (members.Count == 0)
        {
            writer.Write("{}");
            return;
        }

        writer.Write('{');
        writer.WriteLine();
        writer.Indent();
        foreach (var member in members)
        {
            PrintTypeElement(member, context);
            writer.WriteLine();
        }

        writer.Unindent();
        writer.Write('}');
    }

    private void PrintImportTypeAttributes(TypeSyntax attributes, TypePrintContext? context)
    {
        if (attributes is not ObjectTypeSyntax { Members.Count: > 0 } outer ||
            outer.Members.Any(static member =>
                member is not PropertySignatureSyntax
                {
                    Type: ObjectTypeSyntax,
                }))
        {
            Print(attributes, context);
            return;
        }

        writer.Write("{ ");
        for (var outerIndex = 0; outerIndex < outer.Members.Count; outerIndex++)
        {
            if (outerIndex > 0)
            {
                writer.Write(", ");
            }

            var outerProperty = (PropertySignatureSyntax)outer.Members[outerIndex];
            PrintSourceName(outerProperty.Name);
            writer.Write(": { ");
            var inner = (ObjectTypeSyntax)outerProperty.Type!;
            for (var innerIndex = 0; innerIndex < inner.Members.Count; innerIndex++)
            {
                if (innerIndex > 0)
                {
                    writer.Write(", ");
                }

                if (inner.Members[innerIndex] is PropertySignatureSyntax { Type: { } valueType } innerProperty)
                {
                    PrintSourceName(innerProperty.Name);
                    writer.Write(": ");
                    Print(valueType, context);
                }
                else
                {
                    PrintTypeElement(inner.Members[innerIndex], context);
                }
            }

            writer.Write(" }");
        }

        writer.Write(" }");
    }

    private void PrintConditionalType(ConditionalTypeSyntax conditional, TypePrintContext? context)
    {
        var inferRenames = new Dictionary<string, string>(StringComparer.Ordinal);
        if (context is not null || ContainsInferType(conditional.ExtendsType))
        {
            var used = context?.ScopeNames is not null
                ? new HashSet<string>(context.ScopeNames, StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
            if (context is not null)
            {
                foreach (var renamed in context.Renames.Values)
                {
                    used.Add(renamed);
                }

                foreach (var renamed in context.InferRenames.Values)
                {
                    used.Add(renamed);
                }
            }

            CollectInferRenames(conditional.ExtendsType, used, inferRenames);
        }

        var checkContext = context?.WithResolveValueQueries(true);
        Print(conditional.CheckType, checkContext);
        writer.Write(" extends ");
        var extendsContext = context?.WithInferRenames(inferRenames);
        Print(conditional.ExtendsType, extendsContext);
        writer.Write(" ? ");
        var trueContext = context?.WithInferRenames(inferRenames, mergeIntoRenames: true).WithResolveValueQueries(false);
        Print(conditional.TrueType, trueContext);
        writer.Write(" : ");
        var falseContext = context?.WithResolveValueQueries(true);
        Print(conditional.FalseType, falseContext);
    }

    private void PrintMappedType(MappedTypeSyntax mapped, TypePrintContext? context)
    {
        var childContext = context;
        var typeParameterName = mapped.TypeParameterName.Value;
        if (context is not null)
        {
            var used = new HashSet<string>(context.ScopeNames, StringComparer.Ordinal);
            foreach (var renamed in context.Renames.Values)
            {
                used.Add(renamed);
            }

            var candidate = typeParameterName;
            if (used.Contains(candidate))
            {
                var suffix = 1;
                do
                {
                    candidate = typeParameterName + "_" + suffix++;
                }
                while (used.Contains(candidate));
            }

            used.Add(candidate);
            var renames = new Dictionary<string, string>(context.Renames, StringComparer.Ordinal)
            {
                [typeParameterName] = candidate,
            };
            childContext = new TypePrintContext
            {
                ScopeNames = used,
                Renames = renames,
                InferRenames = context.InferRenames,
                ValueTypeAnnotations = context.ValueTypeAnnotations,
                ResolveValueQueries = context.ResolveValueQueries,
            };
            typeParameterName = candidate;
        }

        writer.Write('{');
        writer.WriteLine();
        writer.Indent();
        if ((mapped.Modifiers & SyntaxModifiers.Readonly) != 0)
        {
            if (mapped.ReadonlyModifierToken == SyntaxKind.MinusToken)
            {
                writer.Write('-');
            }
            else if (mapped.ReadonlyModifierToken == SyntaxKind.PlusToken)
            {
                writer.Write('+');
            }

            writer.Write("readonly ");
        }

        writer.Write('[');
        writer.Write(typeParameterName);
        writer.Write(" in ");
        Print(mapped.Constraint, childContext);
        if (mapped.NameType is not null)
        {
            writer.Write(" as ");
            Print(mapped.NameType, childContext);
        }

        writer.Write(']');
        if (mapped.QuestionToken is not null)
        {
            if (mapped.QuestionModifierToken == SyntaxKind.MinusToken)
            {
                writer.Write('-');
            }
            else if (mapped.QuestionModifierToken == SyntaxKind.PlusToken)
            {
                writer.Write('+');
            }

            writer.Write('?');
        }

        if (mapped.Type is not null)
        {
            writer.Write(": ");
            Print(mapped.Type, childContext);
        }

        writer.Write(';');
        writer.WriteLine();
        writer.Unindent();
        writer.Write('}');
    }

    public void PrintTypeElement(TypeElementSyntax member, TypePrintContext? context = null)
    {
        var map = _mappingEnabled && !_suppressSourceMaps && member.Span.Length > 0 && (enterNode is not null || exitNode is not null);
        if (map)
        {
            enterNode?.Invoke(member);
        }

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
                    Print(property.Type, context);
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
                Print(index.KeyType, context);
                writer.Write("]: ");
                Print(index.ValueType, context);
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

                var methodContext = PrintTypeParameters(method.TypeParameters, context);
                writer.Write('(');
                for (var i = 0; i < method.Parameters.Count; i++)
                {
                    if (i > 0)
                    {
                        writer.Write(", ");
                    }

                    PrintParameter(method.Parameters[i], includeParameterProperties: false, methodContext);
                }

                writer.Write(')');
                if (method.ReturnType is not null)
                {
                    writer.Write(": ");
                    Print(method.ReturnType, methodContext);
                }

                writer.Write(';');
                break;
            case CallSignatureSyntax call:
                PrintSignature(call.TypeParameters, call.Parameters, call.ReturnType, isConstruct: false, context);
                break;
            case ConstructSignatureSyntax construct:
                PrintSignature(construct.TypeParameters, construct.Parameters, construct.ReturnType, isConstruct: true, context);
                break;
        }

        if (map)
        {
            exitNode?.Invoke(member);
        }
    }

    private void PrintSignature(
        IReadOnlyList<TypeParameterSyntax> typeParameters,
        IReadOnlyList<ParameterSyntax> parameters,
        TypeSyntax? returnType,
        bool isConstruct,
        TypePrintContext? context)
    {
        if (isConstruct)
        {
            writer.Write("new ");
        }

        var signatureContext = PrintTypeParameters(typeParameters, context);
        writer.Write('(');
        for (var i = 0; i < parameters.Count; i++)
        {
            if (i > 0)
            {
                writer.Write(", ");
            }

            PrintParameter(parameters[i], includeParameterProperties: false, signatureContext);
        }

        writer.Write(')');
        if (returnType is not null)
        {
            writer.Write(": ");
            Print(returnType, signatureContext);
        }

        writer.Write(';');
    }

    private TypePrintContext? PushTypeParameterScope(
        IReadOnlyList<TypeParameterSyntax> typeParameters,
        TypePrintContext? parent,
        out IReadOnlyList<string> printedNames)
    {
        if (typeParameters.Count == 0)
        {
            printedNames = [];
            return parent;
        }

        var used = parent?.ScopeNames is not null
            ? new HashSet<string>(parent.ScopeNames, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        var renames = parent?.Renames is not null
            ? new Dictionary<string, string>(parent.Renames, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        if (parent is not null)
        {
            foreach (var renamed in parent.Renames.Values)
            {
                used.Add(renamed);
            }

            foreach (var renamed in parent.InferRenames.Values)
            {
                used.Add(renamed);
            }
        }

        var names = new string[typeParameters.Count];
        for (var i = 0; i < typeParameters.Count; i++)
        {
            var original = typeParameters[i].Name.Value;
            var candidate = original;
            if (used.Contains(candidate))
            {
                var suffix = 1;
                do
                {
                    candidate = original + "_" + suffix++;
                }
                while (used.Contains(candidate));
            }

            used.Add(candidate);
            renames[original] = candidate;
            names[i] = candidate;
        }

        printedNames = names;
        return new TypePrintContext
        {
            ScopeNames = used,
            Renames = renames,
            InferRenames = parent?.InferRenames ?? new Dictionary<string, string>(StringComparer.Ordinal),
            ValueTypeAnnotations = parent?.ValueTypeAnnotations ?? new Dictionary<string, TypeSyntax>(StringComparer.Ordinal),
            ResolveValueQueries = parent?.ResolveValueQueries ?? false,
        };
    }

    private static bool ContainsInferType(TypeSyntax type) => type switch
    {
        InferTypeSyntax => true,
        ArrayTypeSyntax array => ContainsInferType(array.ElementType),
        TupleTypeSyntax tuple => tuple.Elements.Any(ContainsInferType),
        UnionTypeSyntax union => union.Types.Any(ContainsInferType),
        IntersectionTypeSyntax intersection => intersection.Types.Any(ContainsInferType),
        ParenthesizedTypeSyntax parenthesized => ContainsInferType(parenthesized.Type),
        OptionalTypeSyntax optional => ContainsInferType(optional.Type),
        RestTypeSyntax rest => ContainsInferType(rest.Type),
        NamedTupleMemberSyntax named => ContainsInferType(named.Type),
        TypeOperatorSyntax typeOperator => ContainsInferType(typeOperator.Type),
        KeyOfTypeSyntax keyOf => ContainsInferType(keyOf.Type),
        IndexedAccessTypeSyntax indexed => ContainsInferType(indexed.ObjectType) || ContainsInferType(indexed.IndexType),
        _ => false,
    };

    private static void CollectInferRenames(
        TypeSyntax type,
        HashSet<string> used,
        Dictionary<string, string> inferRenames)
    {
        switch (type)
        {
            case InferTypeSyntax infer:
                var original = infer.Name.Value;
                if (!inferRenames.ContainsKey(original))
                {
                    var candidate = original;
                    if (used.Contains(candidate))
                    {
                        var suffix = 1;
                        do
                        {
                            candidate = original + "_" + suffix++;
                        }
                        while (used.Contains(candidate));
                    }

                    used.Add(candidate);
                    inferRenames[original] = candidate;
                }

                if (infer.Constraint is not null)
                {
                    CollectInferRenames(infer.Constraint, used, inferRenames);
                }

                break;
            case ArrayTypeSyntax array:
                CollectInferRenames(array.ElementType, used, inferRenames);
                break;
            case TupleTypeSyntax tuple:
                foreach (var element in tuple.Elements) CollectInferRenames(element, used, inferRenames);
                break;
            case UnionTypeSyntax union:
                foreach (var constituent in union.Types) CollectInferRenames(constituent, used, inferRenames);
                break;
            case IntersectionTypeSyntax intersection:
                foreach (var constituent in intersection.Types) CollectInferRenames(constituent, used, inferRenames);
                break;
            case ParenthesizedTypeSyntax parenthesized:
                CollectInferRenames(parenthesized.Type, used, inferRenames);
                break;
            case OptionalTypeSyntax optional:
                CollectInferRenames(optional.Type, used, inferRenames);
                break;
            case RestTypeSyntax rest:
                CollectInferRenames(rest.Type, used, inferRenames);
                break;
            case NamedTupleMemberSyntax named:
                CollectInferRenames(named.Type, used, inferRenames);
                break;
            case TypeOperatorSyntax typeOperator:
                CollectInferRenames(typeOperator.Type, used, inferRenames);
                break;
            case KeyOfTypeSyntax keyOf:
                CollectInferRenames(keyOf.Type, used, inferRenames);
                break;
            case IndexedAccessTypeSyntax indexed:
                CollectInferRenames(indexed.ObjectType, used, inferRenames);
                CollectInferRenames(indexed.IndexType, used, inferRenames);
                break;
            case TypeReferenceSyntax reference:
                foreach (var typeArgument in reference.TypeArguments) CollectInferRenames(typeArgument, used, inferRenames);
                break;
        }
    }

    private void WriteTypeName(NameSyntax name, TypePrintContext? context)
    {
        if (name is IdentifierNameSyntax identifier && context?.Renames.TryGetValue(identifier.Value, out var renamed) == true)
        {
            writer.Write(renamed);
            return;
        }

        if (name is QualifiedNameSyntax qualified)
        {
            WriteTypeName(qualified.Left, context: null);
            writer.Write('.');
            WriteIdentifier(qualified.Right);
            return;
        }

        WriteIdentifier(name);
    }

    private void WriteIdentifier(SyntaxNode identifier)
    {
        var map = _mappingEnabled && !_suppressSourceMaps && identifier.Span.Length > 0 && (enterNode is not null || exitNode is not null);
        if (map)
        {
            enterNode?.Invoke(identifier);
        }

        writer.WriteUtf8(identifier.Source.Slice(identifier.Span));
        if (map)
        {
            exitNode?.Invoke(identifier);
        }
    }
}
