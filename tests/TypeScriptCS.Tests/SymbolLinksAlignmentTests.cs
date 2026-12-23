using TypeScriptCS.Semantic;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class SymbolLinksAlignmentTests
{
    [Fact]
    public void ValueSymbolForwardsCheckerCachesThroughLinks()
    {
        var symbol = new ValueSymbol("value", new TextSpan(0, 5));

        Assert.Same(PrimitiveType.Any, symbol.Type);
        Assert.Same(PrimitiveType.Any, symbol.Links.ResolvedType);
        Assert.False(symbol.IsTypeResolved);

        symbol.Type = PrimitiveType.String;
        symbol.IsTypeResolved = true;
        symbol.Links.WriteType = PrimitiveType.String;
        symbol.Links.NameType = PrimitiveType.Number;
        symbol.Links.Target = symbol;
        symbol.Links.Mapper = TypeMapper.Simple(new TypeParameterType("T"), PrimitiveType.String);
        symbol.Links.ContainingType = PrimitiveType.Object;
        symbol.Links.FunctionOrConstructorChecked = true;

        Assert.Same(PrimitiveType.String, symbol.Type);
        Assert.True(symbol.IsTypeResolved);
        Assert.Same(symbol, symbol.Links.Target);
        Assert.NotNull(symbol.Links.Mapper);
        Assert.Same(PrimitiveType.Number, symbol.Links.NameType);
        Assert.Same(PrimitiveType.Object, symbol.Links.ContainingType);
        Assert.True(symbol.Links.FunctionOrConstructorChecked);
    }

    [Fact]
    public void ClearTypeCachePreservesPersistentSymbolIdentityAndDeclarationMetadata()
    {
        var symbol = new ValueSymbol("value", new TextSpan(4, 5))
        {
            IsConst = true,
            Type = PrimitiveType.String,
            IsTypeResolved = true,
            CheckFlags = CheckFlags.DeferredType,
        };
        symbol.Links.WriteType = PrimitiveType.Number;

        symbol.Links.ClearTypeCache();

        Assert.Equal("value", symbol.Name);
        Assert.Equal(new TextSpan(4, 5), symbol.Span);
        Assert.True(symbol.IsConst);
        Assert.Same(PrimitiveType.Any, symbol.Type);
        Assert.False(symbol.IsTypeResolved);
        Assert.Null(symbol.Links.WriteType);
        Assert.True(symbol.CheckFlags.IsDeferredType());
    }

    [Fact]
    public void MappedAndDeferredLinksRetainUpstreamShape()
    {
        var mapped = new MappedSymbolLinks
        {
            KeyType = PrimitiveType.String,
            SyntheticOrigin = new ValueSymbol("origin", default),
        };
        Assert.Same(PrimitiveType.String, mapped.KeyType);
        Assert.NotNull(mapped.SyntheticOrigin);

        var deferred = new DeferredSymbolLinks { Parent = PrimitiveType.Object };
        deferred.Constituents.Add(PrimitiveType.String);
        deferred.Constituents.Add(PrimitiveType.Number);
        deferred.WriteConstituents.Add(PrimitiveType.Boolean);

        Assert.Same(PrimitiveType.Object, deferred.Parent);
        Assert.Equal([PrimitiveType.String, PrimitiveType.Number], deferred.Constituents);
        Assert.Equal([PrimitiveType.Boolean], deferred.WriteConstituents);
    }
}
