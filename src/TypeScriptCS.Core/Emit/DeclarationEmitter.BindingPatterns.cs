using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class DeclarationEmitter
{
    private InferenceScope CreateBindingAwareFunctionScope(
        FunctionDeclarationSyntax function,
        InferenceScope? parent = null)
    {
        var scope = new InferenceScope
        {
            Parent = parent,
            ClassDeclaration = parent?.ClassDeclaration,
            SourceFile = parent?.SourceFile ?? SourceFileForNode(function) ?? _sourceFile,
        };
        BindParameterLocals(function.Parameters, scope);

        if (function.Body is not null)
        {
            var locals = new List<VariableDeclarationSyntax>();
            CollectLocalVariableDeclarations(function.Body.Statements, locals);
            foreach (var local in locals)
            {
                if (local.Name is IdentifierNameSyntax identifier)
                {
                    scope.Locals.TryAdd(identifier.Value, new KeywordDeclaredType("any"));
                }
            }

            foreach (var local in locals)
            {
                var inferredType = InferVariableDeclarationType(local, scope);
                if (local.Name is IdentifierNameSyntax identifier)
                {
                    scope.Locals[identifier.Value] = inferredType;
                }
                else
                {
                    BindBindingPatternLocals(local.Name, inferredType, scope);
                }
            }
        }

        return scope;
    }

    private DeclaredType InferFunctionReturnTypeWithBindingPatterns(
        FunctionDeclarationSyntax function,
        InferenceScope? parent = null)
    {
        if (function.ReturnType is not null)
        {
            return new SyntaxDeclaredType(function.ReturnType);
        }

        if (function.Body is null)
        {
            return new KeywordDeclaredType("any");
        }

        if (_functionReturnCache.TryGetValue(function, out var cached))
        {
            return cached;
        }

        _functionReturnCache[function] = new KeywordDeclaredType("any");
        var scope = CreateBindingAwareFunctionScope(function, parent);
        var returnTypes = new List<DeclaredType>();
        CollectReturnTypes(function.Body.Statements, scope, returnTypes);
        var inferred = returnTypes.Count == 0
            ? new KeywordDeclaredType("void")
            : CombineTypes(returnTypes);
        if ((function.Modifiers & SyntaxModifiers.Async) != 0)
        {
            inferred = WrapPromiseForAsync(inferred);
        }

        _functionReturnCache[function] = inferred;
        return inferred;
    }

    private void BindParameterLocals(
        IReadOnlyList<ParameterSyntax> parameters,
        InferenceScope scope,
        Func<ParameterSyntax, DeclaredType>? resolveType = null)
    {
        foreach (var parameter in parameters)
        {
            var parameterType = resolveType?.Invoke(parameter) ??
                (parameter.Type is not null
                    ? new SyntaxDeclaredType(parameter.Type)
                    : parameter.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax &&
                      ShouldInferBindingPatternType(parameter.Name, parameter.Initializer)
                        ? InferBindingPatternParameterType(parameter.Name, scope)
                        : parameter.Initializer is not null
                            ? InferExpressionType(parameter.Initializer, scope)
                            : parameter.IsRest
                                ? new ArrayDeclaredType(new KeywordDeclaredType("any"))
                                : new KeywordDeclaredType("any"));
            if (parameter.IsOptional && _strictNullChecks)
            {
                parameterType = AddUndefinedToDeclaredType(parameterType);
            }

            BindBindingPatternLocals(parameter.Name, parameterType, scope);
        }
    }

    private static bool ShouldInferBindingPatternType(NameSyntax name, ExpressionSyntax? initializer)
    {
        while (initializer is ParenthesizedExpressionSyntax parenthesized)
        {
            initializer = parenthesized.Expression;
        }

        return initializer is null
            ? name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax
            : name is ObjectBindingPatternSyntax && initializer is ObjectLiteralExpressionSyntax ||
              name is ArrayBindingPatternSyntax && initializer is ArrayLiteralExpressionSyntax;
    }

    private DeclaredType InferBindingPatternParameterType(NameSyntax name, InferenceScope? scope)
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

                var propertyName = GetBindingElementPropertyName(element, scope);
                if (element.Initializer is not null)
                {
                    var defaultType = InferExpressionType(element.Initializer, scope);
                    properties.Add(new DeclaredProperty(
                        propertyName,
                        Optional: true,
                        _strictNullChecks ? AddUndefinedToDeclaredType(defaultType) : defaultType));
                }
                else if (element.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
                {
                    properties.Add(new DeclaredProperty(
                        propertyName,
                        Optional: false,
                        InferBindingPatternParameterType(element.Name, scope)));
                }
                else
                {
                    properties.Add(new DeclaredProperty(
                        propertyName,
                        Optional: false,
                        new KeywordDeclaredType("any")));
                }
            }

            return new ObjectDeclaredType(properties);
        }

        if (name is ArrayBindingPatternSyntax arrayPattern)
        {
            var types = new List<DeclaredType>();
            var optionalElements = new List<bool>();
            foreach (var element in arrayPattern.Elements)
            {
                if (DeclaredBindingPattern.IsOmittedArrayElement(element))
                {
                    types.Add(new KeywordDeclaredType("any"));
                    optionalElements.Add(false);
                    continue;
                }

                if (element.IsRest)
                {
                    types.Add(new ArrayDeclaredType(new KeywordDeclaredType("any")));
                    optionalElements.Add(false);
                    continue;
                }

                if (element.Initializer is not null)
                {
                    var defaultType = InferExpressionType(element.Initializer, scope);
                    types.Add(_strictNullChecks ? AddUndefinedToDeclaredType(defaultType) : defaultType);
                    optionalElements.Add(true);
                }
                else if (element.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
                {
                    types.Add(InferBindingPatternParameterType(element.Name, scope));
                    optionalElements.Add(false);
                }
                else
                {
                    types.Add(new KeywordDeclaredType("any"));
                    optionalElements.Add(false);
                }
            }

            return new TupleDeclaredType(
                types,
                optionalElements.Any(static optional => optional) ? optionalElements : null);
        }

        return DeclaredBindingPattern.InferType(name);
    }

    private void BindBindingPatternLocals(NameSyntax name, DeclaredType type, InferenceScope scope)
    {
        switch (name)
        {
            case IdentifierNameSyntax identifier:
                if (identifier.Value.Length > 0)
                {
                    scope.Locals[identifier.Value] = type;
                }

                return;
            case ObjectBindingPatternSyntax objectPattern:
                var omittedProperties = new HashSet<string>(StringComparer.Ordinal);
                foreach (var element in objectPattern.Elements)
                {
                    if (!element.IsRest)
                    {
                        omittedProperties.Add(GetBindingElementPropertyName(element, scope));
                    }
                }

                var restObjectType = omittedProperties.Count == 0
                    ? type
                    : OmitObjectBindingProperties(type, omittedProperties, scope);
                foreach (var element in objectPattern.Elements)
                {
                    var elementType = element.IsRest
                        ? restObjectType
                        : TryGetMemberType(type, GetBindingElementPropertyName(element, scope), scope) ??
                          new KeywordDeclaredType("any");
                    if (!element.IsRest && element.Initializer is not null)
                    {
                        elementType = element.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax
                            ? InferBindingPatternParameterType(element.Name, scope)
                            : InferExpressionType(element.Initializer, scope);
                    }

                    BindBindingPatternLocals(element.Name, elementType, scope);
                }

                return;
            case ArrayBindingPatternSyntax arrayPattern:
                var restIndex = -1;
                for (var index = 0; index < arrayPattern.Elements.Count; index++)
                {
                    var element = arrayPattern.Elements[index];
                    if (DeclaredBindingPattern.IsOmittedArrayElement(element))
                    {
                        continue;
                    }

                    if (element.IsRest)
                    {
                        restIndex = index;
                        break;
                    }

                    var elementType = GetBindingArrayElementType(type, index, scope);
                    if (element.Initializer is not null)
                    {
                        elementType = element.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax
                            ? InferBindingPatternParameterType(element.Name, scope)
                            : InferExpressionType(element.Initializer, scope);
                    }

                    BindBindingPatternLocals(element.Name, elementType, scope);
                }

                if (restIndex >= 0)
                {
                    var restElement = arrayPattern.Elements[restIndex];
                    BindBindingPatternLocals(
                        restElement.Name,
                        SliceArrayBindingRestType(type, restIndex, scope),
                        scope);
                }

                return;
        }
    }

    private DeclaredType OmitObjectBindingProperties(
        DeclaredType type,
        IReadOnlySet<string> omittedNames,
        InferenceScope? scope,
        int depth = 0)
    {
        if (depth > 12)
        {
            return type;
        }

        switch (type)
        {
            case ObjectDeclaredType objectType:
                return new ObjectDeclaredType(
                    objectType.Properties
                        .Where(property => !omittedNames.Contains(property.Name))
                        .ToArray());
            case SyntaxDeclaredType { Syntax: ParenthesizedTypeSyntax parenthesized }:
                return OmitObjectBindingProperties(
                    new SyntaxDeclaredType(parenthesized.Type, MapSource: false),
                    omittedNames,
                    scope,
                    depth + 1);
            case SyntaxDeclaredType { Syntax: TypeOperatorSyntax { OperatorToken: SyntaxKind.ReadonlyKeyword, Type: var operand } }:
                return OmitObjectBindingProperties(
                    new SyntaxDeclaredType(operand, MapSource: false),
                    omittedNames,
                    scope,
                    depth + 1);
            case SyntaxDeclaredType { Syntax: ObjectTypeSyntax objectSyntax }:
                return ConvertObjectSyntaxForRest(objectSyntax, omittedNames, ownerFile: null, scope, depth + 1);
            case SyntaxDeclaredType { Syntax: IntersectionTypeSyntax intersectionSyntax }:
                return CombineObjectRestTypes(intersectionSyntax.Types
                    .Select(type => OmitObjectBindingProperties(
                        new SyntaxDeclaredType(type, MapSource: false),
                        omittedNames,
                        scope,
                        depth + 1))
                    .ToArray());
            case SyntaxDeclaredType { Syntax: UnionTypeSyntax unionSyntax }:
                return CombineTypes(unionSyntax.Types
                    .Select(type => OmitObjectBindingProperties(
                        new SyntaxDeclaredType(type, MapSource: false),
                        omittedNames,
                        scope,
                        depth + 1))
                    .ToArray());
            case NamedDeclaredType { TypeAlias.Type: ObjectTypeSyntax aliasObject } named:
                return ConvertObjectSyntaxForRest(aliasObject, omittedNames, named.SourceFile, scope, depth + 1);
            case NamedDeclaredType { Interface: { } declaration } named:
                return ConvertTypeElementsForRest(declaration.Members, omittedNames, named.SourceFile, scope, depth + 1);
            case UnionDeclaredType union:
                return CombineTypes(union.Types
                    .Select(member => OmitObjectBindingProperties(member, omittedNames, scope, depth + 1))
                    .ToArray());
            case IntersectionDeclaredType intersection:
                return CombineObjectRestTypes(intersection.Types
                    .Select(member => OmitObjectBindingProperties(member, omittedNames, scope, depth + 1))
                    .ToArray());
            default:
                return type;
        }
    }

    private static DeclaredType CombineObjectRestTypes(IReadOnlyList<DeclaredType> types)
    {
        if (types.Count == 0)
        {
            return new ObjectDeclaredType([]);
        }

        if (types.All(static type => type is ObjectDeclaredType))
        {
            var properties = new List<DeclaredProperty>();
            foreach (ObjectDeclaredType objectType in types)
            {
                foreach (var property in objectType.Properties)
                {
                    var existingIndex = properties.FindIndex(candidate =>
                        string.Equals(candidate.Name, property.Name, StringComparison.Ordinal));
                    if (existingIndex >= 0)
                    {
                        properties[existingIndex] = property;
                    }
                    else
                    {
                        properties.Add(property);
                    }
                }
            }

            return new ObjectDeclaredType(properties);
        }

        return new IntersectionDeclaredType(types);
    }

    private DeclaredType ConvertObjectSyntaxForRest(
        ObjectTypeSyntax syntax,
        IReadOnlySet<string> omittedNames,
        SourceFileSyntax? ownerFile,
        InferenceScope? scope,
        int depth) =>
        ConvertTypeElementsForRest(syntax.Members, omittedNames, ownerFile, scope, depth);

    private DeclaredType ConvertTypeElementsForRest(
        IReadOnlyList<TypeElementSyntax> members,
        IReadOnlySet<string> omittedNames,
        SourceFileSyntax? ownerFile,
        InferenceScope? scope,
        int depth)
    {
        if (depth > 12)
        {
            return new KeywordDeclaredType("any");
        }

        var properties = new List<DeclaredProperty>();
        foreach (var member in members)
        {
            switch (member)
            {
                case PropertySignatureSyntax property:
                {
                    var name = GetPropertyNameText(property.Name);
                    if (omittedNames.Contains(name))
                    {
                        continue;
                    }

                    var propertyType = property.Type is null
                        ? new KeywordDeclaredType("any")
                        : ownerFile is not null
                            ? ConvertExternalDeclarationType(property.Type, ownerFile)
                            : new SyntaxDeclaredType(property.Type, MapSource: false);
                    properties.Add(new DeclaredProperty(
                        name,
                        property.IsOptional,
                        propertyType,
                        property.Name,
                        MapNameNode: false));
                    break;
                }
                case MethodSignatureSyntax method:
                {
                    var name = GetPropertyNameText(method.Name);
                    if (omittedNames.Contains(name))
                    {
                        continue;
                    }

                    var returnType = method.ReturnType is null
                        ? new KeywordDeclaredType("any")
                        : ownerFile is not null
                            ? ConvertExternalDeclarationType(method.ReturnType, ownerFile)
                            : new SyntaxDeclaredType(method.ReturnType, MapSource: false);
                    properties.Add(new DeclaredProperty(
                        name,
                        method.IsOptional,
                        new FunctionDeclaredType(method.TypeParameters, method.Parameters, returnType),
                        method.Name,
                        MapNameNode: false));
                    break;
                }
            }
        }

        return new ObjectDeclaredType(properties);
    }

    private DeclaredType SliceArrayBindingRestType(
        DeclaredType type,
        int startIndex,
        InferenceScope? scope,
        int depth = 0)
    {
        if (depth > 12)
        {
            return type;
        }

        switch (type)
        {
            case ArrayDeclaredType:
                return type;
            case TupleDeclaredType tuple:
                return new TupleDeclaredType(
                    tuple.Types.Skip(startIndex).ToArray(),
                    tuple.OptionalElements?.Skip(startIndex).ToArray());
            case SyntaxDeclaredType { Syntax: ParenthesizedTypeSyntax parenthesized }:
                return SliceArrayBindingRestType(
                    new SyntaxDeclaredType(parenthesized.Type, MapSource: false),
                    startIndex,
                    scope,
                    depth + 1);
            case SyntaxDeclaredType { Syntax: TypeOperatorSyntax { OperatorToken: SyntaxKind.ReadonlyKeyword, Type: var operand } }:
                return SliceArrayBindingRestType(
                    new SyntaxDeclaredType(operand, MapSource: false),
                    startIndex,
                    scope,
                    depth + 1);
            case SyntaxDeclaredType { Syntax: TupleTypeSyntax tupleSyntax }:
            {
                var remaining = tupleSyntax.Elements.Skip(startIndex).ToArray();
                if (remaining.Length == 1 && remaining[0] is RestTypeSyntax rest)
                {
                    return rest.Type switch
                    {
                        ArrayTypeSyntax restArray => new ArrayDeclaredType(
                            new SyntaxDeclaredType(restArray.ElementType, MapSource: false)),
                        TupleTypeSyntax restTuple => new TupleDeclaredType(restTuple.Elements
                            .Select(element => (DeclaredType)new SyntaxDeclaredType(
                                UnwrapBindingArrayElementType(element),
                                MapSource: false))
                            .ToArray()),
                        _ => new SyntaxDeclaredType(rest.Type, MapSource: false),
                    };
                }

                return new TupleDeclaredType(remaining
                    .Select(element => (DeclaredType)new SyntaxDeclaredType(
                        UnwrapBindingArrayElementType(element),
                        MapSource: false))
                    .ToArray());
            }
            case SyntaxDeclaredType { Syntax: ArrayTypeSyntax arraySyntax }:
                return new ArrayDeclaredType(new SyntaxDeclaredType(arraySyntax.ElementType, MapSource: false));
            case NamedDeclaredType { TypeAlias: { } alias, SourceFile: { } owner }:
                return SliceArrayBindingRestType(
                    ConvertExternalDeclarationType(alias.Type, owner),
                    startIndex,
                    scope,
                    depth + 1);
            case UnionDeclaredType union:
                return CombineTypes(union.Types
                    .Select(member => SliceArrayBindingRestType(member, startIndex, scope, depth + 1))
                    .ToArray());
            case IntersectionDeclaredType intersection:
                return new IntersectionDeclaredType(intersection.Types
                    .Select(member => SliceArrayBindingRestType(member, startIndex, scope, depth + 1))
                    .ToArray());
            default:
                return type;
        }
    }

    private string GetBindingElementPropertyName(BindingElementSyntax element, InferenceScope? scope = null)
    {
        if (element.PropertyName is { } propertyName)
        {
            if (propertyName is ComputedPropertyNameSyntax computed &&
                TryResolveStaticComputedPropertyName(computed, scope, out var resolvedName))
            {
                return resolvedName;
            }

            return GetPropertyNameText(propertyName);
        }

        return element.Name.Value;
    }

    private DeclaredType GetBindingArrayElementType(
        DeclaredType type,
        int index,
        InferenceScope? scope,
        int depth = 0)
    {
        if (depth > 12)
        {
            return new KeywordDeclaredType("any");
        }

        switch (type)
        {
            case ArrayDeclaredType array:
                return array.ElementType;
            case TupleDeclaredType tuple when tuple.Types.Count > 0:
                return index < tuple.Types.Count ? tuple.Types[index] : tuple.Types[^1];
            case UnionDeclaredType union when union.Types.Count > 0:
                return CombineTypes(union.Types
                    .Select(member => GetBindingArrayElementType(member, index, scope, depth + 1))
                    .ToArray());
            case IntersectionDeclaredType intersection when intersection.Types.Count > 0:
                return CombineTypes(intersection.Types
                    .Select(member => GetBindingArrayElementType(member, index, scope, depth + 1))
                    .ToArray());
            case SyntaxDeclaredType { Syntax: ParenthesizedTypeSyntax parenthesized }:
                return GetBindingArrayElementType(
                    new SyntaxDeclaredType(parenthesized.Type, MapSource: false),
                    index,
                    scope,
                    depth + 1);
            case SyntaxDeclaredType { Syntax: ArrayTypeSyntax arrayType }:
                return new SyntaxDeclaredType(arrayType.ElementType, MapSource: false);
            case SyntaxDeclaredType { Syntax: TupleTypeSyntax tupleType } when tupleType.Elements.Count > 0:
                var element = tupleType.Elements[Math.Min(index, tupleType.Elements.Count - 1)];
                return new SyntaxDeclaredType(UnwrapBindingArrayElementType(element), MapSource: false);
            case NamedDeclaredType { TypeAlias: { } alias, SourceFile: { } owner }:
                var converted = ConvertExternalDeclarationType(alias.Type, owner);
                return GetBindingArrayElementType(converted, index, scope, depth + 1);
            default:
                return new KeywordDeclaredType("any");
        }
    }

    private static TypeSyntax UnwrapBindingArrayElementType(TypeSyntax element) => element switch
    {
        NamedTupleMemberSyntax named => UnwrapBindingArrayElementType(named.Type),
        OptionalTypeSyntax optional => UnwrapBindingArrayElementType(optional.Type),
        RestTypeSyntax rest => UnwrapBindingArrayElementType(rest.Type),
        _ => element,
    };
}

