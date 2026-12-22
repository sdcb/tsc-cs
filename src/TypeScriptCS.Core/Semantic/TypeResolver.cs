using System.Collections.Immutable;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed class TypeResolver(
    SourceText source,
    DiagnosticBag diagnostics,
    IReadOnlyDictionary<string, TypeSymbol> types,
    IReadOnlyDictionary<string, ValueSymbol> values)
{
    private static readonly IReadOnlyDictionary<string, TsType> EmptyEnvironment = ImmutableDictionary<string, TsType>.Empty;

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
            TypeOperatorSyntax { OperatorToken: SyntaxKind.ReadonlyKeyword, Type: ArrayTypeSyntax array } =>
                new ArrayType(ResolveType(array.ElementType, environment), isReadonly: true),
            TypeOperatorSyntax { OperatorToken: SyntaxKind.UniqueKeyword } => PrimitiveType.Symbol,
            TypeOperatorSyntax { OperatorToken: SyntaxKind.KeyOfKeyword } => new UnionType([PrimitiveType.String, PrimitiveType.Number, PrimitiveType.Symbol]),
            TypeQuerySyntax query => ResolveTypeQuery(query, environment),
            ThisTypeSyntax => environment.TryGetValue("this", out var thisType) ? thisType : new OpaqueType("this"),
            RestTypeSyntax rest => ResolveType(rest.Type, environment),
            OptionalTypeSyntax optional => new UnionType([ResolveType(optional.Type, environment), PrimitiveType.Undefined]),
            ConditionalTypeSyntax or InferTypeSyntax or MappedTypeSyntax or IndexedAccessTypeSyntax or KeyOfTypeSyntax or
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

    public IReadOnlyList<TsProperty> ResolveObjectProperties(ObjectTypeSyntax type, IReadOnlyDictionary<string, TsType>? environment = null)
    {
        return ResolveProperties(type.Members, environment ?? EmptyEnvironment);
    }

    public TsType ResolveFunctionType(FunctionTypeSyntax function, IReadOnlyDictionary<string, TsType>? environment = null)
    {
        environment ??= EmptyEnvironment;
        var parameters = function.Parameters.Select(parameter => ResolveParameter(parameter, environment, allowImplicitAny: true)).ToArray();
        var returnType = function.ReturnType is null ? PrimitiveType.Any : ResolveType(function.ReturnType, environment);
        return new FunctionType(parameters, returnType);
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

        if (!types.TryGetValue(name, out var symbol))
        {
            diagnostics.ReportError(source, reference.Span, 2304, DiagnosticMessages.Format(2304, name));
            return ErrorType.Instance;
        }

        if (symbol is TypeAliasSymbol alias)
        {
            var environmentForAlias = CreateEnvironment(alias.Declaration.TypeParameters, arguments);
            return alias.Instantiate(environmentForAlias);
        }

        if (symbol is InterfaceSymbol interfaceSymbol)
        {
            if (arguments.Length == 0)
            {
                return interfaceSymbol.Type;
            }

            var aliasArguments = CreateEnvironment(interfaceSymbol.Declaration.TypeParameters, arguments);
            return new ObjectType(
                FormatTypeReference(name, arguments),
                () => ResolveInterfaceProperties(interfaceSymbol.Declaration, aliasArguments));
        }

        return symbol.Type;
    }

    private TsType ResolveObjectType(ObjectTypeSyntax type, IReadOnlyDictionary<string, TsType> environment)
    {
        return new ObjectType(null, () => ResolveProperties(type.Members, environment));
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
        if (values.TryGetValue(query.ExpressionName.Value, out var value))
        {
            return value.Type;
        }

        if (environment.TryGetValue(query.ExpressionName.Value, out var environmentType))
        {
            return environmentType;
        }

        diagnostics.ReportError(source, query.Span, 2304, DiagnosticMessages.Format(2304, query.ExpressionName.Value));
        return ErrorType.Instance;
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

    private IReadOnlyDictionary<string, TsType> CreateEnvironment(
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

    private static string FormatTypeReference(string name, IReadOnlyList<TsType> typeArguments) =>
        typeArguments.Count == 0 ? name : $"{name}<{string.Join(", ", typeArguments.Select(static type => type.DisplayName))}>";

    private static string UnquotePropertyName(string name) => name.Length >= 2 && (name[0] == '\'' || name[0] == '"') ? name[1..^1] : name;
}
