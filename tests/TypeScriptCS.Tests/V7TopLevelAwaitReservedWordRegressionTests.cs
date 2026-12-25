using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class V7TopLevelAwaitReservedWordRegressionTests
{
    [Theory]
    [InlineData("es2022")]
    [InlineData("esnext")]
    public void InternalImportEqualsAwaitAliasInScriptDoesNotReportTs1262(string moduleKind)
    {
        const string source = """
            declare namespace foo { const await: any; }

            // await allowed in import=namespace when not a module
            import await = foo.await;
            """;

        var (file, diagnostics) = Parse(source);

        Assert.False(file.IsExternalModule);
        Assert.Empty(diagnostics);
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "esnext",
            strict: false,
            noErrorTruncation: true,
            module: moduleKind,
            sortByFile: false));
    }

    [Theory]
    [InlineData("es2022")]
    [InlineData("esnext")]
    public void InternalImportEqualsAwaitAliasInExternalModuleReportsTs1262(string moduleKind)
    {
        const string source = """
            declare namespace foo { const await: any; }
            export {};
            import await = foo.await;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "esnext",
            strict: false,
            noErrorTruncation: true,
            module: moduleKind,
            sortByFile: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((3, 8, 1262), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Identifier expected. 'await' is a reserved word at the top-level of a module.",
            diagnostic.Message);
    }

    [Fact]
    public void TrailingExportStillMarksInternalImportEqualsAwaitAliasAsModule()
    {
        const string source = """
            declare namespace foo { const await: any; }
            import await = foo.await;
            export {};
            """;

        var (file, diagnostics) = Parse(source);

        Assert.True(file.IsExternalModule);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(1262, diagnostic.Code);
        Assert.Equal(5, diagnostic.Span.Length);
    }

    [Fact]
    public void ExportedInternalImportEqualsAwaitAliasRemainsInExternalModuleContext()
    {
        const string source = """
            declare namespace foo { const await: any; }
            export import await = foo.await;
            """;

        var (file, diagnostics) = Parse(source);

        Assert.True(file.IsExternalModule);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(1262, diagnostic.Code);
        Assert.Equal(5, diagnostic.Span.Length);
    }

    [Fact]
    public void ExternalModuleReferenceImportEqualsStillMarksFileAsModule()
    {
        const string source = "import await = require(\"./foo\");\n";

        var (file, diagnostics) = Parse(source);

        Assert.True(file.IsExternalModule);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(1262, diagnostic.Code);
        Assert.Equal(5, diagnostic.Span.Length);
    }

    private static (SourceFileSyntax File, IReadOnlyList<Diagnostic> Diagnostics) Parse(string source)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        return (file, diagnostics.Diagnostics);
    }
}

