using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ParserConstructorFieldRecoveryRegressionTests
{
    [Fact]
    public void ReportsOracleRecoveryForUnquotedConstructorFields()
    {
        Assert.Equal([(1, 23, 1005)], Compile("class C { constructor = 1; }"));
        Assert.Equal([(1, 22, 1005)], Compile("class C { constructor: number; }"));
        Assert.Equal([(1, 22, 1005)], Compile("class C { constructor; }"));
        Assert.Equal(
            [(1, 23, 1005), (1, 25, 1068), (1, 34, 1128)],
            Compile("class C { constructor = () => 1; }"));
        Assert.Equal([(2, 1, 1005)], Compile("class C { constructor\n= 1; }"));
        Assert.Equal([(1, 31, 1005)], Compile("class C { constructor /* c */ = 1; }"));
        Assert.Equal(
            [(1, 22, 1005), (1, 23, 1068)],
            Compile("class C { constructor?: number; }"));
    }

    [Fact]
    public void RecoveredConstructorFieldSkipsModifierNoiseButValidConstructorKeepsGrammarChecks()
    {
        Assert.Equal([(1, 30, 1005)], Compile("class C { static constructor = 1; }"));
        Assert.Equal([(1, 31, 1005)], Compile("class C { readonly constructor: number; }"));
        Assert.Equal([(1, 29, 1005)], Compile("class C { async constructor = 1; }"));
        Assert.Equal([(1, 31, 1005)], Compile("class C { declare constructor = 1; }"));

        Assert.Equal([(1, 11, 1089)], Compile("class C { static constructor() {} }"));
        Assert.Equal([(1, 11, 1024)], Compile("class C { readonly constructor() {} }"));
    }

    [Fact]
    public void PreservesLegalConstructorFormsAndMissingBodyShape()
    {
        Assert.Empty(Compile("class C { constructor() {} }"));
        Assert.Empty(Compile("class C { constructor(x: number) {} }"));
        Assert.Empty(Compile("class C { [\"constructor\"] = 1; }"));
        Assert.Empty(Compile("class C { \"constructor\"() {} }"));
        Assert.Equal([(1, 11, 18006)], Compile("class C { \"constructor\" = 1; }"));

        var (_, diagnostics, file) = Parse("class C { constructor = 1; }");
        Assert.Equal([1005], diagnostics.Diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        var declaration = Assert.IsType<ClassDeclarationSyntax>(Assert.Single(file.Statements));
        Assert.Equal(2, declaration.Members.Count);
        var constructor = Assert.IsType<ConstructorDeclarationSyntax>(declaration.Members[0]);
        Assert.NotNull(constructor.Body);
        Assert.Empty(constructor.Body.Statements);
        Assert.Equal(0, constructor.Body.Span.Length);
        Assert.IsType<PropertyDeclarationSyntax>(declaration.Members[1]);
    }

    [Fact]
    public void RecoversClassExpressionFollowedByIfStatement()
    {
        Assert.Equal(
            [
                (1, 17, 1005, "'{' expected."),
                (1, 20, 1005, "'(' expected."),
                (1, 22, 1005, "')' expected."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions(
                    "const C = class if {};",
                    target: "esnext",
                    module: "esnext")
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code, diagnostic.Message))
                .ToArray());
    }

    private static (int Line, int Column, int Code)[] Compile(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "esnext", module: "esnext")
            .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
            .ToArray();

    private static (SourceText Source, DiagnosticBag Diagnostics, SourceFileSyntax File) Parse(string text)
    {
        var source = SourceText.FromString(text);
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(source, diagnostics);
        return (source, diagnostics, file);
    }
}
