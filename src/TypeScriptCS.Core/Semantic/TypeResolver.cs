using System.Collections.Immutable;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed class TypeResolver
{
    private static readonly IReadOnlyDictionary<string, TsType> EmptyEnvironment = ImmutableDictionary<string, TsType>.Empty;
    private readonly SourceText _source;
    private readonly DiagnosticBag _diagnostics;
    private readonly IReadOnlyDictionary<string, TypeSymbol> _types;
    private readonly IReadOnlyDictionary<string, ValueSymbol> _values;
    private readonly Func<ValueSymbol, TsType>? _resolveValueType;
    private readonly BundledLibraryLoader? _libraries;
    private readonly HashSet<InterfaceDeclarationSyntax> _resolvingInterfaces = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ClassDeclarationSyntax> _resolvingClasses = new(ReferenceEqualityComparer.Instance);

    public TypeResolver(
        SourceText source,
        DiagnosticBag diagnostics,
        IReadOnlyDictionary<string, TypeSymbol> types,
        IReadOnlyDictionary<string, ValueSymbol> values)
        : this(source, diagnostics, types, values, resolveValueType: null, libraries: null)
    {
    }

    internal TypeResolver(
        SourceText source,
        DiagnosticBag diagnostics,
        IReadOnlyDictionary<string, TypeSymbol> types,
        IReadOnlyDictionary<string, ValueSymbol> values,
        Func<ValueSymbol, TsType>? resolveValueType,
        BundledLibraryLoader? libraries)
    {
        _source = source;
        _diagnostics = diagnostics;
        _types = types;
        _values = values;
        _resolveValueType = resolveValueType;
        _libraries = libraries;
    }

    public TsType ResolveType(TypeSyntax type, IReadOnlyDictionary<string, TsType>? environment = null)
    {
        environment ??= EmptyEnvironment;
        return type switch
        {
            KeywordTypeSyntax keyword => ResolveKeywordType(keyword.Kind),
            LiteralTypeSyntax literal => ResolveLiteralType(literal.Literal),
            TypeReferenceSyntax reference => ResolveTypeReference(reference, environment),
            ArrayTypeSyntax array => new ArrayType(ResolveType(array.ElementType, environment), array.IsReadonly),
            TupleTypeSyntax tuple => new TupleType(tuple.Elements.Select(element => ResolveType(element, environment)).ToArray()),
            UnionTypeSyntax union => new UnionType(union.Types.Select(item => ResolveType(item, environment))),
            IntersectionTypeSyntax intersection => new IntersectionType(intersection.Types.Select(item => ResolveType(item, environment)).ToArray()),
            ParenthesizedTypeSyntax parenthesized => ResolveType(parenthesized.Type, environment),
            ObjectTypeSyntax objectType => ResolveObjectType(objectType, environment),
            FunctionTypeSyntax function => ResolveFunctionType(function, environment),
            MappedTypeSyntax mapped => ResolveMappedType(mapped, environment),
            TypeOperatorSyntax { OperatorToken: SyntaxKind.ReadonlyKeyword, Type: ArrayTypeSyntax array } =>
                new ArrayType(ResolveType(array.ElementType, environment), isReadonly: true),
            TypeOperatorSyntax { OperatorToken: SyntaxKind.UniqueKeyword } => PrimitiveType.Symbol,
            TypeOperatorSyntax { OperatorToken: SyntaxKind.KeyOfKeyword } => new UnionType([PrimitiveType.String, PrimitiveType.Number, PrimitiveType.Symbol]),
            TypeQuerySyntax query => ResolveTypeQuery(query, environment),
            ThisTypeSyntax => environment.TryGetValue("this", out var thisType) ? thisType : new OpaqueType("this"),
            RestTypeSyntax rest => ResolveType(rest.Type, environment),
            OptionalTypeSyntax optional => new UnionType([ResolveType(optional.Type, environment), PrimitiveType.Undefined]),
            ImportTypeSyntax => ErrorType.Instance,
            ConditionalTypeSyntax or InferTypeSyntax or IndexedAccessTypeSyntax or KeyOfTypeSyntax or
                TypeOperatorSyntax => new OpaqueType(type.Text),
            _ => new OpaqueType(type.Text),
        };
    }

    public IReadOnlyDictionary<string, TsType> CreateTypeArgumentMap(IReadOnlyList<TypeParameterSyntax> parameters)
    {
        if (parameters.Count == 0)
        {
            return EmptyEnvironment;
        }

        var builder = ImmutableDictionary.CreateBuilder<string, TsType>();
        foreach (var parameter in parameters)
        {
            var constraint = parameter.Constraint is null ? null : ResolveType(parameter.Constraint, builder);
            builder[parameter.Name.Value] = new TypeParameterType(parameter.Name.Value, constraint);
        }

        return builder.ToImmutable();
    }

    public IReadOnlyList<TsProperty> ResolveInterfaceProperties(InterfaceDeclarationSyntax declaration, IReadOnlyDictionary<string, TsType>? suppliedArguments = null)
    {
        if (!_resolvingInterfaces.Add(declaration))
        {
            return [];
        }

        try
        {
            var environment = CreateEnvironment(declaration.TypeParameters, suppliedArguments);
            var properties = new List<TsProperty>();
            foreach (var extended in declaration.Extends)
            {
                if (ResolveType(extended, environment) is ObjectType baseType)
                {
                    properties.AddRange(baseType.Properties);
                }
            }

            properties.AddRange(ResolveProperties(declaration.Members, environment));
            return properties;
        }
        finally
        {
            _resolvingInterfaces.Remove(declaration);
        }
    }

    public IReadOnlyList<TsProperty> ResolveClassProperties(ClassDeclarationSyntax declaration, IReadOnlyDictionary<string, TsType>? suppliedArguments = null)
    {
        if (!_resolvingClasses.Add(declaration))
        {
            return [];
        }

        try
        {
            var environment = CreateEnvironment(declaration.TypeParameters, suppliedArguments);
            var properties = new List<TsProperty>();
            foreach (var clause in declaration.HeritageClauses)
            {
                if (clause.Token != SyntaxKind.ExtendsKeyword)
                {
                    continue;
                }

                foreach (var heritage in clause.Types)
                {
                    if (ResolveHeritageType(heritage, environment) is ObjectType baseType)
                    {
                        properties.AddRange(baseType.Properties);
                    }
                }
            }

            foreach (var member in declaration.Members)
            {
                switch (member)
                {
                    case PropertyDeclarationSyntax property when (property.Modifiers & SyntaxModifiers.Static) == 0:
                        AddOrReplaceProperty(
                            properties,
                            UnquotePropertyName(property.Name.Value),
                            property.Type is null ? PrimitiveType.Any : ResolveType(property.Type, environment),
                            property.IsOptional,
                            (property.Modifiers & SyntaxModifiers.Readonly) != 0);
                        break;
                    case MethodDeclarationSyntax method when (method.Modifiers & SyntaxModifiers.Static) == 0:
                        var methodEnvironment = CreateMethodEnvironment(environment, method.TypeParameters);
                        var parameters = method.Parameters.Select(parameter => ResolveParameter(parameter, methodEnvironment, allowImplicitAny: true)).ToArray();
                        var returnType = method.ReturnType is null ? PrimitiveType.Any : ResolveType(method.ReturnType, methodEnvironment);
                        AddOrReplaceProperty(
                            properties,
                            UnquotePropertyName(method.Name.Value),
                            new FunctionType(
                                parameters,
                                returnType,
                                typeParameterNames: method.TypeParameters.Select(static parameter => parameter.Name.Value).ToArray()),
                            method.IsOptional,
                            isReadonly: false);
                        break;
                    case GetAccessorDeclarationSyntax getter when (getter.Modifiers & SyntaxModifiers.Static) == 0:
                        AddOrReplaceProperty(
                            properties,
                            UnquotePropertyName(getter.Name.Value),
                            getter.ReturnType is null ? PrimitiveType.Any : ResolveType(getter.ReturnType, environment),
                            isOptional: false,
                            isReadonly: false);
                        break;
                    case SetAccessorDeclarationSyntax setter when (setter.Modifiers & SyntaxModifiers.Static) == 0:
                        var setterType = setter.Parameters.Count > 0 && setter.Parameters[0].Type is { } setterParameterType
                            ? ResolveType(setterParameterType, environment)
                            : PrimitiveType.Any;
                        var setterName = UnquotePropertyName(setter.Name.Value);
                        if (!properties.Any(property => property.Name == setterName))
                        {
                            properties.Add(new TsProperty(setterName, setterType, false, false));
                        }

                        break;
                }
            }

            return properties;
        }
        finally
        {
            _resolvingClasses.Remove(declaration);
        }
    }

    public IReadOnlyList<TsProperty> ResolveObjectProperties(ObjectTypeSyntax type, IReadOnlyDictionary<string, TsType>? environment = null)
    {
        return ResolveProperties(type.Members, environment ?? EmptyEnvironment);
    }

    public TsType ResolveFunctionType(FunctionTypeSyntax function, IReadOnlyDictionary<string, TsType>? environment = null)
    {
        environment ??= EmptyEnvironment;
        var functionEnvironment = CreateMethodEnvironment(environment, function.TypeParameters);
        var parameters = function.Parameters.Select(parameter => ResolveParameter(parameter, functionEnvironment, allowImplicitAny: true)).ToArray();
        var returnType = function.ReturnType is null ? PrimitiveType.Any : ResolveType(function.ReturnType, functionEnvironment);
        return new FunctionType(
            parameters,
            returnType,
            typeParameterNames: function.TypeParameters.Select(static parameter => parameter.Name.Value).ToArray());
    }

    private TsType ResolveTypeReference(TypeReferenceSyntax reference, IReadOnlyDictionary<string, TsType> environment)
    {
        var name = reference.TypeName.Value;
        if (environment.TryGetValue(name, out var environmentType) && reference.TypeArguments.Count == 0)
        {
            return environmentType;
        }

        var arguments = reference.TypeArguments.Select(argument => ResolveType(argument, environment)).ToArray();
        if (name is "Array" or "ReadonlyArray")
        {
            return new ArrayType(arguments.FirstOrDefault() ?? PrimitiveType.Any, isReadonly: name == "ReadonlyArray");
        }

        if (name == "Readonly" && arguments.Length == 1)
        {
            return arguments[0];
        }

        if (reference.TypeName is QualifiedNameSyntax qualifiedName)
        {
            return ResolveQualifiedTypeReference(qualifiedName, arguments, reference.Span);
        }

        TypeSymbol? symbol = null;
        if (!_types.TryGetValue(name, out symbol) && !(_libraries is not null && _libraries.TryGetType(name, out symbol)))
        {
            _diagnostics.ReportError(_source, reference.Span, 2304, DiagnosticMessages.Format(2304, name));
            return ErrorType.Instance;
        }

        return ResolveTypeSymbol(symbol!, arguments, reference.Span);
    }

    private TsType ResolveTypeSymbol(TypeSymbol symbol, IReadOnlyList<TsType> arguments, TextSpan referenceSpan)
    {
        var unwrapped = UnwrapImportedType(symbol, referenceSpan);
        if (unwrapped is null)
        {
            return ErrorType.Instance;
        }

        symbol = unwrapped;
        if (symbol is TypeAliasSymbol alias)
        {
            return alias.Instantiate(arguments);
        }

        if (symbol is InterfaceSymbol interfaceSymbol)
        {
            return interfaceSymbol.Instantiate(arguments);
        }

        if (symbol is ClassSymbol classSymbol)
        {
            return classSymbol.Instantiate(arguments);
        }

        return symbol.Type;
    }

    private TsType ResolveHeritageType(ExpressionWithTypeArgumentsSyntax heritage, IReadOnlyDictionary<string, TsType> environment)
    {
        if (heritage.Expression is not IdentifierExpressionSyntax identifier)
        {
            return PrimitiveType.Any;
        }

        var arguments = heritage.TypeArguments.Select(argument => ResolveType(argument, environment)).ToArray();
        if (_types.TryGetValue(identifier.Value, out var symbol) || (_libraries is not null && _libraries.TryGetType(identifier.Value, out symbol)))
        {
            return ResolveTypeSymbol(symbol!, arguments, heritage.Span);
        }

        _diagnostics.ReportError(_source, heritage.Span, 2304, DiagnosticMessages.Format(2304, identifier.Value));
        return ErrorType.Instance;
    }

    private static void AddOrReplaceProperty(List<TsProperty> properties, string name, TsType type, bool isOptional, bool isReadonly)
    {
        var index = properties.FindIndex(property => property.Name == name);
        var property = new TsProperty(name, type, isOptional, isReadonly);
        if (index >= 0)
        {
            properties[index] = property;
        }
        else
        {
            properties.Add(property);
        }
    }

    private TsType ResolveQualifiedTypeReference(QualifiedNameSyntax qualifiedName, IReadOnlyList<TsType> arguments, TextSpan referenceSpan)
    {
        var segments = GetQualifiedNameSegments(qualifiedName);
        var root = segments[0];
        if (!TryGetNamespaceType(root, out var namespaceType, out var alreadyReported))
        {
            if (!alreadyReported)
            {
                _diagnostics.ReportError(_source, referenceSpan, 2503, DiagnosticMessages.Format(2503, root));
            }

            return ErrorType.Instance;
        }

        for (var i = 1; i < segments.Count; i++)
        {
            var segment = segments[i];
            var lookup = namespaceType.Target.Context.LookupExport(namespaceType.Target, segment);
            if (lookup.Status != ExportLookupStatus.Found || lookup.Binding is not { } binding)
            {
                ReportNamespaceMemberMissing(namespaceType, segment, qualifiedName.Right.Span);
                return ErrorType.Instance;
            }

            if (i == segments.Count - 1)
            {
                if (binding.TypeSymbol is { } typeSymbol)
                {
                    return ResolveTypeSymbol(typeSymbol, arguments, referenceSpan);
                }

                if (binding.ValueSymbol is { } valueSymbol)
                {
                    var valueType = ResolveLinkedValueType(binding.Owner, valueSymbol);
                    if (valueType is ModuleNamespaceType)
                    {
                        _diagnostics.ReportError(_source, qualifiedName.Right.Span, 2709, DiagnosticMessages.Format(2709, string.Join(".", segments)));
                    }
                    else
                    {
                        _diagnostics.ReportError(_source, qualifiedName.Right.Span, 2749, DiagnosticMessages.Format(2749, string.Join(".", segments)));
                    }

                    return ErrorType.Instance;
                }

                ReportNamespaceMemberMissing(namespaceType, segment, qualifiedName.Right.Span);
                return ErrorType.Instance;
            }

            if (binding.ValueSymbol is null || ResolveLinkedValueType(binding.Owner, binding.ValueSymbol) is not ModuleNamespaceType nestedNamespace)
            {
                ReportNamespaceMemberMissing(namespaceType, segment, qualifiedName.Right.Span);
                return ErrorType.Instance;
            }

            namespaceType = nestedNamespace;
        }

        return ErrorType.Instance;
    }

    private TsType ResolveObjectType(ObjectTypeSyntax type, IReadOnlyDictionary<string, TsType> environment)
    {
        return new ObjectType(null, () => ResolveProperties(type.Members, environment));
    }

    private TsType ResolveMappedType(MappedTypeSyntax mapped, IReadOnlyDictionary<string, TsType> environment)
    {
        if (mapped.NameType is not null)
        {
            return new OpaqueType(mapped.Text);
        }

        var constraint = ResolveType(mapped.Constraint, environment);
        var builder = ImmutableDictionary.CreateBuilder<string, TsType>();
        foreach (var pair in environment)
        {
            builder[pair.Key] = pair.Value;
        }

        builder[mapped.TypeParameterName.Value] = constraint;
        var valueType = mapped.Type is null ? PrimitiveType.Any : ResolveType(mapped.Type, builder);
        if (mapped.QuestionToken is not null)
        {
            valueType = new UnionType([valueType, PrimitiveType.Undefined]);
        }

        var literalKeys = constraint switch
        {
            LiteralType literal => [UnquotePropertyName(literal.Value)],
            UnionType union when union.Types.All(static type => type is LiteralType) =>
                union.Types.Cast<LiteralType>().Select(static literal => UnquotePropertyName(literal.Value)).Distinct(StringComparer.Ordinal).ToArray(),
            _ => null,
        };

        if (literalKeys is { Length: > 0 })
        {
            return new ObjectType(
                null,
                () => literalKeys.Select(name => new TsProperty(name, valueType, mapped.QuestionToken is not null, (mapped.Modifiers & SyntaxModifiers.Readonly) != 0)).ToArray());
        }

        return new ObjectType(null, indexValueType: valueType);
    }

    private IReadOnlyList<TsProperty> ResolveProperties(IReadOnlyList<TypeElementSyntax> members, IReadOnlyDictionary<string, TsType> environment)
    {
        var properties = new List<TsProperty>();
        foreach (var member in members)
        {
            switch (member)
            {
                case PropertySignatureSyntax property:
                    var propertyType = property.Type is null ? PrimitiveType.Any : ResolveType(property.Type, environment);
                    properties.Add(new TsProperty(UnquotePropertyName(property.Name.Value), propertyType, property.IsOptional, (property.Modifiers & SyntaxModifiers.Readonly) != 0));
                    break;
                case MethodSignatureSyntax method:
                    var methodEnvironment = CreateMethodEnvironment(environment, method.TypeParameters);
                    var parameters = method.Parameters.Select(parameter => ResolveParameter(parameter, methodEnvironment, allowImplicitAny: true)).ToArray();
                    var returnType = method.ReturnType is null ? PrimitiveType.Any : ResolveType(method.ReturnType, methodEnvironment);
                    properties.Add(new TsProperty(
                        UnquotePropertyName(method.Name.Value),
                        new FunctionType(
                            parameters,
                            returnType,
                            typeParameterNames: method.TypeParameters.Select(static parameter => parameter.Name.Value).ToArray()),
                        method.IsOptional,
                        (method.Modifiers & SyntaxModifiers.Readonly) != 0));
                    break;
                case IndexSignatureSyntax:
                    // Index signatures do not become named properties; callers that need them will get a typed index later.
                    break;
            }
        }

        return properties;
    }

    private ParameterType ResolveParameter(ParameterSyntax parameter, IReadOnlyDictionary<string, TsType> environment, bool allowImplicitAny)
    {
        var type = parameter.Type is null
            ? (allowImplicitAny ? PrimitiveType.Any : ErrorType.Instance)
            : ResolveType(parameter.Type, environment);
        return new ParameterType(parameter.Name.Value, type, parameter.IsOptional || parameter.Initializer is not null, parameter.IsRest);
    }

    private TsType ResolveTypeQuery(TypeQuerySyntax query, IReadOnlyDictionary<string, TsType> environment)
    {
        if (query.ExpressionName is QualifiedNameSyntax qualifiedName)
        {
            return ResolveQualifiedTypeQuery(query, qualifiedName);
        }

        var name = query.ExpressionName.Value;
        if (_values.TryGetValue(name, out var value) || (_libraries is not null && _libraries.TryGetValue(name, out value)))
        {
            var type = _resolveValueType is not null ? _resolveValueType(value) : value.Type;
            if (value is ImportedValueSymbol imported)
            {
                if (imported.Issue == ImportedValueIssue.OnlyType)
                {
                    _diagnostics.ReportError(_source, query.ExpressionName.Span, 2693, DiagnosticMessages.Format(2693, name));
                }
            }

            return type;
        }

        if (environment.TryGetValue(name, out var environmentType))
        {
            return environmentType;
        }

        _diagnostics.ReportError(_source, query.ExpressionName.Span, 2304, DiagnosticMessages.Format(2304, name));
        return ErrorType.Instance;
    }

    private TsType ResolveQualifiedTypeQuery(TypeQuerySyntax query, QualifiedNameSyntax qualifiedName)
    {
        var segments = GetQualifiedNameSegments(qualifiedName);
        var root = segments[0];
        if (!TryGetNamespaceType(root, out var namespaceType, out var alreadyReported))
        {
            if (!alreadyReported)
            {
                _diagnostics.ReportError(_source, query.ExpressionName.Span, 2304, DiagnosticMessages.Format(2304, root));
            }

            return ErrorType.Instance;
        }

        for (var i = 1; i < segments.Count; i++)
        {
            var segment = segments[i];
            var lookup = namespaceType.Target.Context.LookupExport(namespaceType.Target, segment);
            if (lookup.Status != ExportLookupStatus.Found ||
                lookup.Binding is not { IsTypeOnly: false, ValueSymbol: { } valueSymbol, Owner: { } owner })
            {
                _diagnostics.ReportError(_source, qualifiedName.Right.Span, 2339, DiagnosticMessages.Format(2339, segment, namespaceType.DisplayName));
                return ErrorType.Instance;
            }

            var valueType = ResolveLinkedValueType(owner, valueSymbol);
            if (i < segments.Count - 1)
            {
                if (valueType is not ModuleNamespaceType nestedNamespace)
                {
                    _diagnostics.ReportError(_source, qualifiedName.Right.Span, 2339, DiagnosticMessages.Format(2339, segment, namespaceType.DisplayName));
                    return ErrorType.Instance;
                }

                namespaceType = nestedNamespace;
            }
            else
            {
                return valueType;
            }
        }

        return ErrorType.Instance;
    }

    private bool TryGetNamespaceType(string rootName, out ModuleNamespaceType namespaceType, out bool alreadyReported)
    {
        namespaceType = null!;
        alreadyReported = false;
        if (!_values.TryGetValue(rootName, out var valueSymbol))
        {
            alreadyReported = _types.GetValueOrDefault(rootName) is ErrorTypeSymbol;
            return false;
        }

        var resolved = _resolveValueType is not null ? _resolveValueType(valueSymbol) : valueSymbol.Type;
        if (resolved is ModuleNamespaceType resolvedNamespace)
        {
            namespaceType = resolvedNamespace;
            return true;
        }

        alreadyReported = resolved.IsAny ||
            valueSymbol is ImportedValueSymbol { Issue: ImportedValueIssue.Missing or ImportedValueIssue.Circular } ||
            valueSymbol is NamespaceValueSymbol { Target: null };
        return false;
    }

    private static TsType ResolveLinkedValueType(ModuleBinder owner, ValueSymbol valueSymbol)
    {
        owner.Module.Checker.ResolveValueSymbolType(valueSymbol, topLevel: false);
        return valueSymbol.Type;
    }

    private void ReportNamespaceMemberMissing(ModuleNamespaceType namespaceType, string memberName, TextSpan span)
    {
        _diagnostics.ReportError(
            _source,
            span,
            2694,
            DiagnosticMessages.Format(2694, $"\"{namespaceType.Target.Module.ModuleId}\"", memberName));
    }

    private IReadOnlyDictionary<string, TsType> CreateMethodEnvironment(
        IReadOnlyDictionary<string, TsType> outerEnvironment,
        IReadOnlyList<TypeParameterSyntax> typeParameters)
    {
        if (typeParameters.Count == 0)
        {
            return outerEnvironment;
        }

        var builder = ImmutableDictionary.CreateBuilder<string, TsType>();
        foreach (var pair in outerEnvironment)
        {
            builder[pair.Key] = pair.Value;
        }

        foreach (var parameter in typeParameters)
        {
            var constraint = parameter.Constraint is null ? null : ResolveType(parameter.Constraint, builder);
            builder[parameter.Name.Value] = new TypeParameterType(parameter.Name.Value, constraint);
        }

        return builder.ToImmutable();
    }

    private static List<string> GetQualifiedNameSegments(QualifiedNameSyntax qualifiedName)
    {
        var segments = new List<string>();
        Collect(qualifiedName);
        return segments;

        void Collect(NameSyntax name)
        {
            if (name is QualifiedNameSyntax nested)
            {
                Collect(nested.Left);
                segments.Add(nested.Right.Value);
            }
            else
            {
                segments.Add(name.Value);
            }
        }
    }

    private TypeSymbol? UnwrapImportedType(TypeSymbol symbol, TextSpan referenceSpan)
    {
        HashSet<ImportedTypeSymbol>? visited = null;
        while (symbol is ImportedTypeSymbol imported)
        {
            visited ??= new HashSet<ImportedTypeSymbol>(ReferenceEqualityComparer.Instance);
            if (!visited.Add(imported))
            {
                return null;
            }

            var result = imported.LookupTarget();
            if (result.Status != ExportLookupStatus.Found || result.Binding is not { } binding)
            {
                return null;
            }

            if (binding.TypeSymbol is { } targetType)
            {
                symbol = targetType;
                continue;
            }

            if (binding.ValueSymbol is not null)
            {
                _diagnostics.ReportError(_source, referenceSpan, 2749, DiagnosticMessages.Format(2749, imported.Name));
            }

            return null;
        }

        return symbol;
    }

    private IReadOnlyDictionary<string, TsType> CreateEnvironment(
        IReadOnlyList<TypeParameterSyntax> parameters,
        IReadOnlyDictionary<string, TsType>? suppliedArguments)
    {
        if (parameters.Count == 0)
        {
            return EmptyEnvironment;
        }

        var builder = ImmutableDictionary.CreateBuilder<string, TsType>();
        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            if (suppliedArguments is not null && suppliedArguments.TryGetValue(parameter.Name.Value, out var supplied))
            {
                builder[parameter.Name.Value] = supplied;
            }
            else if (suppliedArguments is not null && i < suppliedArguments.Count)
            {
                builder[parameter.Name.Value] = suppliedArguments.ElementAt(i).Value;
            }
            else
            {
                var constraint = parameter.Constraint is null ? null : ResolveType(parameter.Constraint, builder);
                builder[parameter.Name.Value] = new TypeParameterType(parameter.Name.Value, constraint);
            }
        }

        return builder.ToImmutable();
    }

    internal IReadOnlyDictionary<string, TsType> CreateEnvironment(
        IReadOnlyList<TypeParameterSyntax> parameters,
        IReadOnlyList<TsType> suppliedArguments)
    {
        if (parameters.Count == 0)
        {
            return EmptyEnvironment;
        }

        var builder = ImmutableDictionary.CreateBuilder<string, TsType>();
        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            if (i < suppliedArguments.Count)
            {
                builder[parameter.Name.Value] = suppliedArguments[i];
            }
            else
            {
                var constraint = parameter.Constraint is null ? null : ResolveType(parameter.Constraint, builder);
                builder[parameter.Name.Value] = new TypeParameterType(parameter.Name.Value, constraint);
            }
        }

        return builder.ToImmutable();
    }

    private static TsType ResolveKeywordType(SyntaxKind kind) => kind switch
    {
        SyntaxKind.AnyType => PrimitiveType.Any,
        SyntaxKind.UnknownType => PrimitiveType.Unknown,
        SyntaxKind.NumberType => PrimitiveType.Number,
        SyntaxKind.StringType => PrimitiveType.String,
        SyntaxKind.BooleanType => PrimitiveType.Boolean,
        SyntaxKind.VoidType => PrimitiveType.Void,
        SyntaxKind.UndefinedType => PrimitiveType.Undefined,
        SyntaxKind.NullType => PrimitiveType.Null,
        SyntaxKind.NeverType => PrimitiveType.Never,
        SyntaxKind.ObjectKeywordType => PrimitiveType.Object,
        SyntaxKind.BigIntType => PrimitiveType.BigInt,
        SyntaxKind.SymbolType => PrimitiveType.Symbol,
        _ => PrimitiveType.Any,
    };

    private static TsType ResolveLiteralType(ExpressionSyntax literal) => literal.Kind switch
    {
        SyntaxKind.StringLiteralExpression => new LiteralType(new ExpressionSyntaxValue(literal.Text), PrimitiveType.String),
        SyntaxKind.NumericLiteralExpression => new LiteralType(new ExpressionSyntaxValue(literal.Text), PrimitiveType.Number),
        SyntaxKind.TrueLiteralExpression => new LiteralType(new ExpressionSyntaxValue("true"), PrimitiveType.Boolean),
        SyntaxKind.FalseLiteralExpression => new LiteralType(new ExpressionSyntaxValue("false"), PrimitiveType.Boolean),
        _ => PrimitiveType.Null,
    };

    private static string UnquotePropertyName(string name) => name.Length >= 2 && (name[0] == '\'' || name[0] == '"') ? name[1..^1] : name;
}
