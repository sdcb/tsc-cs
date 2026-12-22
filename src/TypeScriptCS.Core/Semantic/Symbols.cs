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
}

public sealed class TypeAliasSymbol : TypeSymbol
{
    private readonly TypeResolver _resolver;
    private readonly TypeAliasDeclarationSyntax _declaration;
    private TsType? _type;
    private bool _resolving;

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
}

public sealed class ValueSymbol(string name, TextSpan span) : TsSymbol(name, span)
{
    public TsType Type { get; set; } = PrimitiveType.Any;

    public SyntaxModifiers Modifiers { get; init; }

    public bool IsConst { get; init; }

    public bool IsFunction { get; init; }

    public VariableDeclarationSyntax? VariableDeclaration { get; init; }

    public FunctionDeclarationSyntax? FunctionDeclaration { get; init; }

    public bool IsTypeResolved { get; set; }
}
