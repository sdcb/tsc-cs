using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public abstract class TsSymbol(string name, TextSpan span)
{
    public string Name { get; } = name;

    public TextSpan Span { get; } = span;
}

public abstract class TypeSymbol(string name, TextSpan span) : TsSymbol(name, span)
{
    public abstract TsType Type { get; }
}

public sealed class InterfaceSymbol : TypeSymbol
{
    private readonly TypeResolver _resolver;
    private readonly InterfaceDeclarationSyntax _declaration;
    private ObjectType? _type;

    public InterfaceSymbol(InterfaceDeclarationSyntax declaration, TypeResolver resolver)
        : base(declaration.Name.Value, declaration.Name.Span)
    {
        _declaration = declaration;
        _resolver = resolver;
    }

    public InterfaceDeclarationSyntax Declaration => _declaration;

    public override TsType Type => _type ??= new ObjectType(
        Name,
        () => _resolver.ResolveInterfaceProperties(_declaration),
        _resolver.CreateTypeArgumentMap(_declaration.TypeParameters));

    public TsType Instantiate(IReadOnlyList<TsType> arguments)
    {
        if (arguments.Count == 0)
        {
            return Type;
        }

        var environment = _resolver.CreateEnvironment(_declaration.TypeParameters, arguments);
        var displayName = $"{Name}<{string.Join(", ", arguments.Select(static type => type.DisplayName))}>";
        return new ObjectType(displayName, () => _resolver.ResolveInterfaceProperties(_declaration, environment), environment);
    }
}

public sealed class TypeAliasSymbol : TypeSymbol
{
    private readonly TypeResolver _resolver;
    private readonly TypeAliasDeclarationSyntax _declaration;
    private TsType? _type;
    private bool _resolving;
    private bool _instantiating;

    public TypeAliasSymbol(TypeAliasDeclarationSyntax declaration, TypeResolver resolver)
        : base(declaration.Name.Value, declaration.Name.Span)
    {
        _declaration = declaration;
        _resolver = resolver;
    }

    public TypeAliasDeclarationSyntax Declaration => _declaration;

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
                return new OpaqueType(Name);
            }

            _resolving = true;
            try
            {
                var environment = _resolver.CreateTypeArgumentMap(_declaration.TypeParameters);
                _type = _resolver.ResolveType(_declaration.Type, environment);
                return _type;
            }
            finally
            {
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

        return _resolver.ResolveType(_declaration.Type, environment);
    }

    public TsType Instantiate(IReadOnlyList<TsType> arguments)
    {
        if (_resolving || _instantiating)
        {
            return new OpaqueType(Name);
        }

        _instantiating = true;
        try
        {
            var environment = _resolver.CreateEnvironment(_declaration.TypeParameters, arguments);
            return _resolver.ResolveType(_declaration.Type, environment);
        }
        finally
        {
            _instantiating = false;
        }
    }
}

public sealed class ClassSymbol : TypeSymbol
{
    private readonly TypeResolver _resolver;
    private readonly ClassDeclarationSyntax _declaration;
    private ObjectType? _type;

    public ClassSymbol(string name, ClassDeclarationSyntax declaration, TypeResolver resolver)
        : base(name, declaration.Name?.Span ?? declaration.Span)
    {
        _declaration = declaration;
        _resolver = resolver;
    }

    public ClassDeclarationSyntax Declaration => _declaration;

    public override TsType Type => _type ??= new ObjectType(
        Name,
        () => _resolver.ResolveClassProperties(_declaration),
        _resolver.CreateTypeArgumentMap(_declaration.TypeParameters));

    public TsType Instantiate(IReadOnlyList<TsType> arguments)
    {
        if (arguments.Count == 0)
        {
            return Type;
        }

        var environment = _resolver.CreateEnvironment(_declaration.TypeParameters, arguments);
        var displayName = $"{Name}<{string.Join(", ", arguments.Select(static type => type.DisplayName))}>";
        return new ObjectType(displayName, () => _resolver.ResolveClassProperties(_declaration, environment), environment);
    }
}

public sealed class EnumSymbol : TypeSymbol
{
    private readonly EnumDeclarationSyntax _declaration;

    public EnumSymbol(EnumDeclarationSyntax declaration)
        : base(declaration.Name.Value, declaration.Name.Span)
    {
        _declaration = declaration;
        Type = new OpaqueType(declaration.Name.Value);
    }

    public EnumDeclarationSyntax Declaration => _declaration;

    public override TsType Type { get; }
}

public class ValueSymbol(string name, TextSpan span) : TsSymbol(name, span)
{
    public TsType Type { get; set; } = PrimitiveType.Any;

    public SyntaxModifiers Modifiers { get; init; }

    public bool IsConst { get; init; }

    public bool IsFunction { get; init; }

    public VariableDeclarationSyntax? VariableDeclaration { get; init; }

    public FunctionDeclarationSyntax? FunctionDeclaration { get; init; }

    public ExpressionSyntax? ExportExpressionDeclaration { get; init; }

    public ClassDeclarationSyntax? ClassDeclaration { get; init; }

    public EnumDeclarationSyntax? EnumDeclaration { get; init; }

    public TypeSymbol? DeclarationTypeSymbol { get; init; }

    public bool IsTypeResolved { get; set; }
}
