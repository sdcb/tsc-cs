using TypeScriptCS.Syntax;
using TypeScriptCS.Text;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace TypeScriptCS.Semantic;

public abstract class TsSymbol(string name, TextSpan span)
{
    public string Name { get; } = name;

    public TextSpan Span { get; } = span;
}

public abstract class TypeSymbol(string name, TextSpan span) : TsSymbol(name, span)
{
    public abstract TsType Type { get; }

    protected static string InstantiationKeyPart(TsType type) => type switch
    {
        TypeParameterType parameter => "tp:" + RuntimeHelpers.GetHashCode(parameter.Identity),
        InferTypePlaceholder infer => "infer:" + RuntimeHelpers.GetHashCode(infer.Identity),
        TupleType or ArrayType or ObjectType or FunctionType or ConstructorType or
            UnionType or IntersectionType or DeferredType =>
            type.GetType().Name + ":" + RuntimeHelpers.GetHashCode(type),
        _ => type.DisplayName,
    };
}

public sealed class InterfaceSymbol : TypeSymbol
{
    [ThreadStatic]
    private static HashSet<InterfaceSymbol>? t_activeDefaultInstantiations;

    private readonly TypeResolver _resolver;
    private readonly InterfaceDeclarationSyntax _declaration;
    private readonly List<(InterfaceDeclarationSyntax Declaration, TypeResolver Resolver)> _mergedDeclarations = [];
    private readonly Dictionary<string, ObjectType> _instances = new(StringComparer.Ordinal);
    private ObjectType? _type;

    public InterfaceSymbol(InterfaceDeclarationSyntax declaration, TypeResolver resolver)
        : base(declaration.Name.Value, declaration.Name.Span)
    {
        _declaration = declaration;
        _resolver = resolver;
    }

    public InterfaceDeclarationSyntax Declaration => _declaration;

    internal TypeResolver Resolver => _resolver;

    internal IEnumerable<(InterfaceDeclarationSyntax Declaration, TypeResolver Resolver)> AllDeclarations
    {
        get
        {
            yield return (_declaration, _resolver);
            foreach (var merged in _mergedDeclarations)
            {
                yield return merged;
            }
        }
    }

    internal void AddMergedDeclaration(InterfaceDeclarationSyntax declaration, TypeResolver resolver)
    {
        if (ReferenceEquals(declaration, _declaration) ||
            _mergedDeclarations.Any(existing => ReferenceEquals(existing.Declaration, declaration)))
        {
            return;
        }

        _mergedDeclarations.Add((declaration, resolver));
        _type = null;
    }

    public override TsType Type => _type ??= CreateObjectType(Name, _resolver.CreateTypeArgumentMap(_declaration.TypeParameters));

    public TsType Instantiate(IReadOnlyList<TsType> arguments)
    {
        if (arguments.Count == 0)
        {
            if (_declaration.TypeParameters.Count > 0 &&
                _declaration.TypeParameters.All(static parameter =>
                    IsSafeDefaultType(parameter.Default)))
            {
                if (_instances.TryGetValue(string.Empty, out var cachedDefault))
                {
                    return cachedDefault;
                }

                var activeDefaults = t_activeDefaultInstantiations ??=
                    new HashSet<InterfaceSymbol>(ReferenceEqualityComparer.Instance);
                if (!activeDefaults.Add(this))
                {
                    return Type;
                }

                try
                {
                    var defaultEnvironment = _resolver.CreateEnvironment(_declaration.TypeParameters, arguments);
                    var defaultDisplayName = $"{Name}<{string.Join(", ", _declaration.TypeParameters.Select(parameter => defaultEnvironment.TryGetValue(parameter.Name.Value, out var argument) ? argument.DisplayName : parameter.Name.Value))}>";
                    var defaultInstance = CreateObjectType(defaultDisplayName, defaultEnvironment);
                    _instances[string.Empty] = defaultInstance;
                    return defaultInstance;
                }
                finally
                {
                    activeDefaults.Remove(this);
                }
            }

            return Type;
        }

        var key = string.Join("|", arguments.Select(InstantiationKeyPart));
        if (_instances.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var environment = _resolver.CreateEnvironment(_declaration.TypeParameters, arguments);
        var displayName = $"{Name}<{string.Join(", ", _declaration.TypeParameters.Select(parameter => environment.TryGetValue(parameter.Name.Value, out var argument) ? argument.DisplayName : parameter.Name.Value))}>";
        var instance = CreateObjectType(displayName, environment);
        _instances[key] = instance;
        return instance;
    }

    private static bool IsSafeDefaultType(TypeSyntax? type, int depth = 0)
    {
        if (type is null || depth > 3)
        {
            return false;
        }

        return type switch
        {
            KeywordTypeSyntax or LiteralTypeSyntax => true,
            TypeReferenceSyntax reference =>
                reference.TypeArguments.Count == 0 || reference.TypeArguments.All(argument => IsSafeDefaultType(argument, depth + 1)),
            ArrayTypeSyntax array => IsSafeDefaultType(array.ElementType, depth + 1),
            TupleTypeSyntax tuple => tuple.Elements.All(element => IsSafeDefaultType(element, depth + 1)),
            ParenthesizedTypeSyntax parenthesized => IsSafeDefaultType(parenthesized.Type, depth + 1),
            _ => false,
        };
    }

    private ObjectType CreateObjectType(string displayName, IReadOnlyDictionary<string, TsType> environment)
    {
        ResolvedObjectMembers? resolved = null;
        ResolvedObjectMembers GetMembers()
        {
            if (resolved is not null)
            {
                return resolved;
            }

            var members = _resolver.ResolveInterfaceMembers(_declaration, environment);
            if (members.IsProvisional)
            {
                return members;
            }

            foreach (var merged in _mergedDeclarations)
            {
                var additional = merged.Resolver.ResolveInterfaceMembers(merged.Declaration, environment);
                if (additional.IsProvisional)
                {
                    return additional;
                }

                members = MergeObjectMembers(members, additional);
            }

            return resolved = members;
        }
        var arrayElementType = _resolver.ResolveInterfaceArrayElementType(_declaration, environment);
        return new ObjectType(
            displayName,
            () => GetMembers().Properties,
            environment,
            arrayElementType: arrayElementType,
            isArrayDerived: arrayElementType is not null,
            indexSignatureResolver: () => GetMembers().IndexSignatures,
            callSignatureResolver: () => GetMembers().CallSignatures,
            constructSignatureResolver: () => GetMembers().ConstructSignatures);
    }

    internal static ResolvedObjectMembers MergeObjectMembers(ResolvedObjectMembers primary, ResolvedObjectMembers additional)
    {
        var properties = new List<TsProperty>(primary.Properties);
        foreach (var property in additional.Properties)
        {
            if (!properties.Any(existing => existing.Name == property.Name))
            {
                properties.Add(property);
            }
        }

        return new ResolvedObjectMembers(
            properties,
            [.. primary.IndexSignatures, .. additional.IndexSignatures],
            [.. primary.CallSignatures, .. additional.CallSignatures],
            [.. primary.ConstructSignatures, .. additional.ConstructSignatures]);
    }
}

public sealed class TypeAliasSymbol : TypeSymbol
{
    private readonly TypeResolver _resolver;
    private readonly TypeAliasDeclarationSyntax _declaration;
    private TsType? _type;
    private bool _resolving;
    private int _instantiationDepth;

    [ThreadStatic]
    private static HashSet<string>? t_activeInstantiations;

    [ThreadStatic]
    private static List<TypeAliasSymbol>? t_resolutionStack;

    public TypeAliasSymbol(TypeAliasDeclarationSyntax declaration, TypeResolver resolver)
        : base(declaration.Name.Value, declaration.Name.Span)
    {
        _declaration = declaration;
        _resolver = resolver;
    }

    public TypeAliasDeclarationSyntax Declaration => _declaration;

    internal static IReadOnlyList<TypeAliasSymbol> ResolutionStack =>
        t_resolutionStack is null ? [] : t_resolutionStack;

    internal bool IsResolving => _resolving;

    internal bool IsCircular { get; set; }

    internal bool CircularityReported { get; set; }

    public override TsType Type
    {
        get
        {
            if (_type is not null)
            {
                return _type;
            }

            if (_resolving)
            {
                return new TypeAliasReference(this, []);
            }

            _resolving = true;
            var stack = t_resolutionStack ??= [];
            stack.Add(this);
            try
            {
                var environment = _resolver.CreateTypeArgumentMap(_declaration.TypeParameters);
                var resolved = _resolver.ResolveTypeAlias(_declaration, environment);
                if (_declaration.TypeParameters.Count == 0 && _declaration.Type is not ConditionalTypeSyntax)
                {
                    if (resolved is ObjectType { Name: null, AliasDisplayName: null } objectType)
                    {
                        objectType.AliasDisplayName = Name;
                    }
                    else if (resolved is MappedType { AliasDisplayName: null } mappedType)
                    {
                        mappedType.AliasDisplayName = Name;
                    }
                    else if (resolved is UnionType { AliasDisplayName: null } unionType)
                    {
                        unionType.AliasDisplayName = Name;
                    }
                    else if (resolved is IntersectionType { AliasDisplayName: null } intersectionType)
                    {
                        intersectionType.AliasDisplayName = Name;
                    }
                }

                _type = resolved;
                return _type;
            }
            finally
            {
                stack.RemoveAt(stack.Count - 1);
                _resolving = false;
            }
        }
    }

    public TsType Instantiate(IReadOnlyDictionary<string, TsType>? environment)
    {
        if (environment is null || environment.Count == 0)
        {
            return Type;
        }

        return _resolver.ResolveTypeAlias(_declaration, environment);
    }

    public TsType Instantiate(IReadOnlyList<TsType> arguments)
    {
        if (_declaration.TypeParameters.Count == 0)
        {
            return Type;
        }

        if (_resolving)
        {
            return new TypeAliasReference(this, arguments);
        }

        var active = t_activeInstantiations ??= new HashSet<string>(StringComparer.Ordinal);
        var key = $"{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this)}:{string.Join(",", arguments.Select(InstantiationKeyPart))}";
        if (active.Contains(key))
        {
            if (!_resolver.TryReportCircularMappedProperty())
            {
                _resolver.ReportExcessiveInstantiation();
            }

            return ErrorType.Instance;
        }

        if (_instantiationDepth > 0)
        {
            return new TypeAliasReference(this, arguments);
        }

        active.Add(key);
        _instantiationDepth++;
        var stack = t_resolutionStack ??= [];
        stack.Add(this);
        try
        {
            var environment = _resolver.CreateEnvironment(_declaration.TypeParameters, arguments);
            var result = _resolver.ResolveTypeAlias(_declaration, environment);
            if (result is DeferredType)
            {
                var materialized = TypeRelations.MaterializeFresh(result);
                if (materialized is not DeferredType)
                {
                    result = materialized;
                }
            }

            if (_declaration.TypeParameters.Count > 0 && _declaration.Type is not ConditionalTypeSyntax)
            {
                string? aliasDisplayName = null;
                string GetAliasDisplayName() => aliasDisplayName ??=
                    $"{Name}<{string.Join(", ", _declaration.TypeParameters.Select(parameter => environment.TryGetValue(parameter.Name.Value, out var argument) ? argument.DisplayName : parameter.Name.Value))}>";

                if (result is ObjectType { Name: null, AliasDisplayName: null } objectType)
                {
                    objectType.AliasDisplayName = GetAliasDisplayName();
                }
                else if (result is MappedType { AliasDisplayName: null } mappedType)
                {
                    mappedType.AliasDisplayName = GetAliasDisplayName();
                }
                else if (result is UnionType { AliasDisplayName: null } unionType)
                {
                    unionType.AliasDisplayName = GetAliasDisplayName();
                }
                else if (result is IntersectionType { AliasDisplayName: null } intersectionType)
                {
                    intersectionType.AliasDisplayName = GetAliasDisplayName();
                }
            }

            return result;
        }
        finally
        {
            stack.RemoveAt(stack.Count - 1);
            _instantiationDepth--;
            active.Remove(key);
        }
    }
}

public sealed class ClassSymbol : TypeSymbol
{
    private readonly TypeResolver _resolver;
    private readonly ClassDeclarationSyntax _declaration;
    private readonly List<(InterfaceDeclarationSyntax Declaration, TypeResolver Resolver)> _mergedInterfaces = [];
    private ObjectType? _type;

    public ClassSymbol(string name, ClassDeclarationSyntax declaration, TypeResolver resolver)
        : base(name, declaration.Name?.Span ?? declaration.Span)
    {
        _declaration = declaration;
        _resolver = resolver;
    }

    public ClassDeclarationSyntax Declaration => _declaration;

    internal void AddMergedInterface(InterfaceDeclarationSyntax declaration, TypeResolver resolver)
    {
        if (_mergedInterfaces.Any(existing => ReferenceEquals(existing.Declaration, declaration)))
        {
            return;
        }

        _mergedInterfaces.Add((declaration, resolver));
        _type = null;
    }

    public override TsType Type => _type ??= CreateObjectType(Name, _resolver.CreateTypeArgumentMap(_declaration.TypeParameters));

    public TsType Instantiate(IReadOnlyList<TsType> arguments)
    {
        if (arguments.Count == 0)
        {
            return Type;
        }

        var environment = _resolver.CreateEnvironment(_declaration.TypeParameters, arguments);
        var displayName = $"{Name}<{string.Join(", ", arguments.Select(static type => type.DisplayName))}>";
        return CreateObjectType(displayName, environment);
    }

    private ObjectType CreateObjectType(string displayName, IReadOnlyDictionary<string, TsType> environment)
    {
        ResolvedObjectMembers? resolved = null;
        ResolvedObjectMembers GetMembers()
        {
            if (resolved is not null)
            {
                return resolved;
            }

            var members = _resolver.ResolveClassMembers(_declaration, environment);
            if (members.IsProvisional)
            {
                return members;
            }

            foreach (var merged in _mergedInterfaces)
            {
                var additional = merged.Resolver.ResolveInterfaceMembers(merged.Declaration, environment);
                if (additional.IsProvisional)
                {
                    return additional;
                }

                members = InterfaceSymbol.MergeObjectMembers(members, additional);
            }

            return resolved = members;
        }
        var arrayElementType = _resolver.ResolveClassArrayElementType(_declaration, environment);
        return new ObjectType(
            displayName,
            () => GetMembers().Properties,
            environment,
            arrayElementType: arrayElementType,
            isArrayDerived: arrayElementType is not null,
            callSignatureResolver: () => GetMembers().CallSignatures,
            constructSignatureResolver: () => GetMembers().ConstructSignatures,
            indexSignatureResolver: () => GetMembers().IndexSignatures);
    }
}

public sealed class EnumSymbol : TypeSymbol
{
    private readonly EnumDeclarationSyntax _declaration;
    private readonly List<EnumDeclarationSyntax> _mergedDeclarations = [];
    private EnumType? _type;

    public EnumSymbol(EnumDeclarationSyntax declaration)
        : base(declaration.Name.Value, declaration.Name.Span)
    {
        _declaration = declaration;
    }

    public EnumDeclarationSyntax Declaration => _declaration;

    internal IReadOnlyList<EnumDeclarationSyntax> AllDeclarations =>
        _mergedDeclarations.Count == 0
            ? [_declaration]
            : [_declaration, .. _mergedDeclarations];

    internal void AddMergedDeclaration(EnumDeclarationSyntax declaration)
    {
        if (ReferenceEquals(declaration, _declaration) ||
            _mergedDeclarations.Any(existing => ReferenceEquals(existing, declaration)))
        {
            return;
        }

        _mergedDeclarations.Add(declaration);
        _type = null;
    }

    public override TsType Type => _type ??= BuildEnumType(AllDeclarations);

    private static EnumType BuildEnumType(IReadOnlyList<EnumDeclarationSyntax> declarations)
    {
        var members = new Dictionary<string, double>(StringComparer.Ordinal);
        var knownValues = new List<double>();
        var hasUnknownValues = false;
        var hasStringValues = false;
        foreach (var declaration in declarations)
        {
            double? nextValue = 0;
            foreach (var member in declaration.Members)
            {
                var name = member.Name.Value;
                if (member.Initializer is null)
                {
                    if (nextValue is { } next)
                    {
                        members[name] = next;
                        knownValues.Add(next);
                        nextValue = next + 1;
                    }
                    else
                    {
                        hasUnknownValues = true;
                    }

                    continue;
                }

                if (member.Initializer is LiteralExpressionSyntax { Kind: SyntaxKind.StringLiteralExpression })
                {
                    hasStringValues = true;
                    nextValue = null;
                    continue;
                }

                if (TryEvaluateNumeric(member.Initializer, members, out var value))
                {
                    members[name] = value;
                    if (!knownValues.Any(known => Math.Abs(known - value) < double.Epsilon))
                    {
                        knownValues.Add(value);
                    }

                    nextValue = value + 1;
                }
                else
                {
                    hasUnknownValues = true;
                    nextValue = null;
                }
            }
        }

        return new EnumType(declarations[0].Name.Value, knownValues, hasUnknownValues, isNumeric: !hasStringValues);
    }

    private static bool TryEvaluateNumeric(ExpressionSyntax expression, IReadOnlyDictionary<string, double> members, out double value)
    {
        switch (expression)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                return TryEvaluateNumeric(parenthesized.Expression, members, out value);
            case LiteralExpressionSyntax literal when literal.Kind == SyntaxKind.NumericLiteralExpression && literal.Text is { } text:
                return double.TryParse(text.Replace("_", string.Empty, StringComparison.Ordinal), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            case IdentifierExpressionSyntax identifier when members.TryGetValue(identifier.Value, out value):
                return true;
            case PrefixUnaryExpressionSyntax prefix when TryEvaluateNumeric(prefix.Operand, members, out var operand):
                switch (prefix.OperatorToken)
                {
                    case SyntaxKind.PlusToken:
                        value = operand;
                        return true;
                    case SyntaxKind.MinusToken:
                        value = -operand;
                        return true;
                    case SyntaxKind.TildeToken:
                        value = ~(long)operand;
                        return true;
                    default:
                        value = 0;
                        return false;
                }
            case BinaryExpressionSyntax binary when TryEvaluateNumeric(binary.Left, members, out var left) && TryEvaluateNumeric(binary.Right, members, out var right):
                switch (binary.OperatorToken)
                {
                    case SyntaxKind.PlusToken:
                        value = left + right;
                        return true;
                    case SyntaxKind.MinusToken:
                        value = left - right;
                        return true;
                    case SyntaxKind.AsteriskToken:
                        value = left * right;
                        return true;
                    case SyntaxKind.SlashToken:
                        value = left / right;
                        return true;
                    case SyntaxKind.PercentToken:
                        value = left % right;
                        return true;
                    case SyntaxKind.AsteriskAsteriskToken:
                        value = Math.Pow(left, right);
                        return true;
                    case SyntaxKind.LessThanLessThanToken:
                        value = (int)left << (int)right;
                        return true;
                    case SyntaxKind.GreaterThanGreaterThanToken:
                        value = (int)left >> (int)right;
                        return true;
                    case SyntaxKind.GreaterThanGreaterThanGreaterThanToken:
                        value = (uint)left >> (int)right;
                        return true;
                    case SyntaxKind.AmpersandToken:
                        value = (int)left & (int)right;
                        return true;
                    case SyntaxKind.BarToken:
                        value = (int)left | (int)right;
                        return true;
                    case SyntaxKind.CaretToken:
                        value = (int)left ^ (int)right;
                        return true;
                }

                break;
        }

        value = 0;
        return false;
    }
}

public class ValueSymbol(string name, TextSpan span) : TsSymbol(name, span)
{
    private List<FunctionDeclarationSyntax>? _functionDeclarations;
    private List<EnumDeclarationSyntax>? _enumDeclarations;
    private List<ValueSymbol>? _mergedNamespaceValues;

    public TsType Type { get; set; } = PrimitiveType.Any;

    public SyntaxModifiers Modifiers { get; init; }

    public bool IsConst { get; init; }

    public SyntaxKind? DeclarationKind { get; init; }

    public bool IsFunction { get; init; }

    public VariableDeclarationSyntax? VariableDeclaration { get; init; }

    public FunctionDeclarationSyntax? FunctionDeclaration { get; set; }

    public IReadOnlyList<FunctionDeclarationSyntax> FunctionDeclarations =>
        _functionDeclarations is not null
            ? _functionDeclarations
            : FunctionDeclaration is null ? [] : [FunctionDeclaration];

    internal void AddFunctionDeclaration(FunctionDeclarationSyntax declaration)
    {
        if (_functionDeclarations is null)
        {
            _functionDeclarations = [];
            if (FunctionDeclaration is not null)
            {
                _functionDeclarations.Add(FunctionDeclaration);
            }
        }

        _functionDeclarations.Add(declaration);
    }

    public ExpressionSyntax? ExportExpressionDeclaration { get; init; }

    public ClassDeclarationSyntax? ClassDeclaration { get; init; }

    public EnumDeclarationSyntax? EnumDeclaration { get; init; }

    public IReadOnlyList<EnumDeclarationSyntax> EnumDeclarations =>
        _enumDeclarations is not null
            ? _enumDeclarations
            : EnumDeclaration is null ? [] : [EnumDeclaration];

    internal void AddEnumDeclaration(EnumDeclarationSyntax declaration)
    {
        if (_enumDeclarations is null)
        {
            _enumDeclarations = [];
            if (EnumDeclaration is not null)
            {
                _enumDeclarations.Add(EnumDeclaration);
            }
        }

        if (!_enumDeclarations.Any(existing => ReferenceEquals(existing, declaration)))
        {
            _enumDeclarations.Add(declaration);
        }
    }

    public TypeSymbol? DeclarationTypeSymbol { get; init; }

    public bool IsTypeResolved { get; set; }

    /// <summary>
    /// A variable declared without a type annotation or initializer has an evolving any type.
    /// Top-level uses narrow from undefined; uses captured by nested functions report TS7005.
    /// </summary>
    internal bool IsEvolvingAny { get; set; }

    internal int ImplicitAnyDeclarationDepth { get; set; }

    internal bool ImplicitAnyDeclarationReported { get; set; }

    internal bool HasMergedNamespaces => _mergedNamespaceValues is { Count: > 0 };

    internal static bool IsNamespaceValueSymbol(ValueSymbol symbol) =>
        symbol.IsTypeResolved &&
        symbol.FunctionDeclaration is null &&
        symbol.VariableDeclaration is null &&
        symbol.ClassDeclaration is null &&
        symbol.EnumDeclaration is null &&
        symbol.Type is ObjectType { Name: not null } objectType &&
        objectType.Name == symbol.Name;

    internal void AddMergedNamespaceValue(ValueSymbol namespaceSymbol)
    {
        _mergedNamespaceValues ??= [];
        if (!_mergedNamespaceValues.Any(existing => ReferenceEquals(existing, namespaceSymbol)))
        {
            _mergedNamespaceValues.Add(namespaceSymbol);
        }
    }

    internal TsType ApplyMergedNamespaces(TsType type)
    {
        if (_mergedNamespaceValues is null || _mergedNamespaceValues.Count == 0)
        {
            return type;
        }

        var combined = type;
        foreach (var namespaceSymbol in _mergedNamespaceValues)
        {
            if (TypeRelations.Materialize(namespaceSymbol.Type) is not ObjectType namespaceObject)
            {
                continue;
            }

            combined = combined switch
            {
                FunctionType function => new ObjectType(
                    namespaceObject.Name,
                    () => namespaceObject.Properties,
                    indexValueType: namespaceObject.IndexValueType,
                    constructSignatures: namespaceObject.ConstructSignatures,
                    callSignatures: [function],
                    indexSignatures: namespaceObject.IndexSignatures),
                ObjectType objectType => CombineWithObject(objectType, namespaceObject),
                IntersectionType intersection => new IntersectionType([.. intersection.Types, namespaceObject]),
                _ => new IntersectionType([combined, namespaceObject]),
            };
        }

        return combined;
    }

    private static ObjectType CombineWithObject(ObjectType left, ObjectType right) =>
        new(
            left.Name ?? right.Name,
            () =>
            {
                var properties = new List<TsProperty>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in left.Properties.Concat(right.Properties))
                {
                    if (seen.Add(property.Name))
                    {
                        properties.Add(property);
                    }
                }

                return properties;
            },
            typeArguments: left.TypeArguments ?? right.TypeArguments,
            indexValueType: left.IndexValueType ?? right.IndexValueType,
            constructSignatures: left.ConstructSignatures.Concat(right.ConstructSignatures).ToArray(),
            callSignatures: left.CallSignatures.Concat(right.CallSignatures).ToArray(),
            arrayElementType: left.ArrayElementType ?? right.ArrayElementType,
            isArrayDerived: left.IsArrayDerived || right.IsArrayDerived,
            aliasDisplayName: left.AliasDisplayName ?? right.AliasDisplayName,
            indexSignatures: left.IndexSignatures.Concat(right.IndexSignatures).ToArray());
}
