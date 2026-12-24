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
                if (local.Name is IdentifierNameSyntax identifier)
                {
                    scope.Locals[identifier.Value] = InferVariableDeclarationType(local, scope);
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
                    : parameter.Initializer is not null
                        ? InferExpressionType(parameter.Initializer, scope)
                        : parameter.IsRest
                            ? new ArrayDeclaredType(new KeywordDeclaredType("any"))
                            : new KeywordDeclaredType("any"));
            BindBindingPatternLocals(parameter.Name, parameterType, scope);
        }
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
                foreach (var element in objectPattern.Elements)
                {
                    var elementType = element.IsRest
                        ? type
                        : TryGetMemberType(type, GetBindingElementPropertyName(element), scope) ??
                          new KeywordDeclaredType("any");
                    BindBindingPatternLocals(element.Name, elementType, scope);
                }

                return;
            case ArrayBindingPatternSyntax arrayPattern:
                for (var index = 0; index < arrayPattern.Elements.Count; index++)
                {
                    var element = arrayPattern.Elements[index];
                    if (DeclaredBindingPattern.IsOmittedArrayElement(element))
                    {
                        continue;
                    }

                    var elementType = element.IsRest
                        ? type
                        : GetBindingArrayElementType(type, index, scope);
                    BindBindingPatternLocals(element.Name, elementType, scope);
                }

                return;
        }
    }

    private static string GetBindingElementPropertyName(BindingElementSyntax element)
    {
        if (element.PropertyName is { } propertyName)
        {
            var text = GetPropertyNameText(propertyName);
            return text.Length >= 2 && (text[0] == '\'' || text[0] == '"')
                ? text[1..^1]
                : text;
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

