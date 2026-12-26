namespace TypeScriptCS.Tests;

public sealed class InterfacePrimitiveHeritageRegressionTests
{
    private const string PrimitiveMessage =
        "An interface cannot extend a primitive type like '{0}'. It can only extend other named object types.";
    private const string InvalidHeritageMessage =
        "An interface can only extend an object type or intersection of object types with statically known members.";

    [Theory]
    [InlineData("any")]
    [InlineData("string")]
    [InlineData("number")]
    [InlineData("boolean")]
    [InlineData("never")]
    [InlineData("unknown")]
    public void InterfaceExtendingPrimitiveKeywordReportsTs2840(string primitive)
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            $"interface Bad extends {primitive} {{}}\n",
            strict: false,
            sortByFile: false);

        Assert.Equal(
            [(1, 23, 2840, string.Format(PrimitiveMessage, primitive))],
            diagnostics);
    }

    [Theory]
    [InlineData("type X = number;", "X")]
    [InlineData("type X = 1;", "X")]
    [InlineData("enum X { A }", "X")]
    public void InterfaceExtendingNonObjectAliasOrEnumReportsTs2312(string declaration, string alias)
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            declaration + "\ninterface Bad extends " + alias + " {}\n",
            strict: false,
            sortByFile: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2312, diagnostic.Code);
        Assert.Equal(InvalidHeritageMessage, diagnostic.Message);
        Assert.Equal(2, diagnostic.Line);
    }

    [Fact]
    public void InterfaceExtendingNamedObjectTypesRemainsValid()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            """
            interface Base { a: number }
            interface Extra { b: string }
            interface Good extends Base, Extra {}
            type Both = Base & Extra;
            interface AlsoGood extends Both {}
            """,
            strict: false,
            sortByFile: false));
    }

    [Fact]
    public void TypeAliasResolvingToAnyIsValidInterfaceHeritage()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "type X = any;\ninterface Bad extends X {}\n",
            strict: false,
            sortByFile: false));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "type X = any | number;\ninterface Bad extends X {}\n",
            strict: false,
            sortByFile: false));
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            "type X = any & { tag: 1 };\ninterface Bad extends X {}\n",
            strict: false,
            sortByFile: false));

        Assert.Equal(
            [(1, 23, 2840, string.Format(PrimitiveMessage, "any"))],
            TestCompiler.CompileDiagnosticsWithPositions(
                "interface Bad extends any {}\n",
                strict: false,
                sortByFile: false));
    }
}
