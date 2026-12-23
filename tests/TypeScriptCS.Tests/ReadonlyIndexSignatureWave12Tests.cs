using TypeScriptCS.Diagnostics;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ReadonlyIndexSignatureWave12Tests
{
    [Fact]
    public void InterfaceAndTypeLiteralIndexSignaturesPreserveReadonlyModifier()
    {
        const string source = """
            interface ReadonlyIndex { readonly [key: string]: string }
            interface MutableIndex { [key: string]: number }
            type ReadonlyAlias = { readonly [key: string]: boolean }
            type MutableAlias = { [key: string]: unknown }
            """;

        var model = ParseAndCheck(source);

        var readonlyInterface = Assert.IsType<ObjectType>(Assert.IsType<InterfaceSymbol>(model.Types["ReadonlyIndex"]).Type);
        Assert.True(Assert.Single(readonlyInterface.IndexSignatures).IsReadonly);

        var mutableInterface = Assert.IsType<ObjectType>(Assert.IsType<InterfaceSymbol>(model.Types["MutableIndex"]).Type);
        Assert.False(Assert.Single(mutableInterface.IndexSignatures).IsReadonly);

        var readonlyAlias = Assert.IsType<ObjectType>(Assert.IsType<TypeAliasSymbol>(model.Types["ReadonlyAlias"]).Type);
        Assert.True(Assert.Single(readonlyAlias.IndexSignatures).IsReadonly);

        var mutableAlias = Assert.IsType<ObjectType>(Assert.IsType<TypeAliasSymbol>(model.Types["MutableAlias"]).Type);
        Assert.False(Assert.Single(mutableAlias.IndexSignatures).IsReadonly);
    }

    private static SemanticModel ParseAndCheck(string source)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source), diagnostics);
        var model = new Checker(file, diagnostics).Check();
        Assert.Empty(model.Diagnostics.Diagnostics);
        return model;
    }
}
