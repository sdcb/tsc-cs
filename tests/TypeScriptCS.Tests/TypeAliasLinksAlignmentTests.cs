using TypeScriptCS.Diagnostics;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class TypeAliasLinksAlignmentTests
{
    [Fact]
    public void AliasCachesLiveInLinksAndClearWithoutChangingDeclarationIdentity()
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(
            SourceText.FromString("type Box<T> = { value: T }; type Pair = [number, string];"),
            diagnostics);
        var model = new Checker(file, diagnostics).Check();
        Assert.Empty(model.Diagnostics.Diagnostics);

        var pair = Assert.IsType<TypeAliasSymbol>(model.Types["Pair"]);
        var resolved = pair.Type;
        Assert.Same(pair, Assert.IsType<TypeAliasSymbol>(model.Types["Pair"]));
        Assert.Same(resolved, pair.Links.DeclaredType);

        var box = Assert.IsType<TypeAliasSymbol>(model.Types["Box"]);
        _ = box.Instantiate([PrimitiveType.String]);
        Assert.NotNull(box.Links.Instantiations);
        Assert.NotEmpty(box.Links.Instantiations!);
        Assert.Equal("Box", box.Name);

        box.Links.ClearTypeCache();
        Assert.Null(box.Links.DeclaredType);
        Assert.Null(box.Links.Instantiations);
        Assert.Equal("Box", box.Name);

        var rehydrated = box.Instantiate([PrimitiveType.Number]);
        Assert.NotNull(rehydrated);
        Assert.NotNull(box.Links.Instantiations);
    }
}
