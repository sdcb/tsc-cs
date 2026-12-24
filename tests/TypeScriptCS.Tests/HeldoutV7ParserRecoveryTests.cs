using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV7ParserRecoveryTests
{
    [Fact]
    public void RecoversMissingMethodBodyBraceAtNextClassMember()
    {
        const string source = """
            class C  {
                private a(): boolean {

                private b(): boolean {
                }
            }
            """;
        var (sourceText, diagnostics, file) = Parse(source + "\n");

        var diagnostic = Assert.Single(diagnostics.Diagnostics);
        Assert.Equal(1128, diagnostic.Code);
        Assert.Equal("Declaration or statement expected.", diagnostic.Message);
        var position = sourceText.GetLinePosition(diagnostic.Span.Start);
        Assert.Equal(4, position.Line + 1);
        Assert.Equal(5, position.Character + 1);
        var declaration = Assert.IsType<ClassDeclarationSyntax>(Assert.Single(file.Statements));
        Assert.Equal(2, declaration.Members.Count);
        Assert.All(declaration.Members, static member => Assert.IsType<MethodDeclarationSyntax>(member));
    }

    [Fact]
    public void ReportsThisParameterSyntaxDiagnosticsWithOracleRecovery()
    {
        // Materialized lines 168-172 of thisTypeInFunctionsNegative.ts.
        const string source = """
            function modifiers(async this: C): number { return this.n; }
            function restParam(...this: C): number { return this.n; }
            function optional(this?: C): number { return this.n; }
            function decorated(@deco() this: C): number { return this.n; }
            function initializer(this: C = new C()): number { return this.n; }
            """;
        const string modifierMessage = "Neither decorators nor modifiers may be applied to 'this' parameters.";
        const string commaMessage = "',' expected.";
        var (sourceText, diagnostics, _) = Parse(source + "\n");

        AssertDiagnostics(
            sourceText,
            diagnostics,
            (1, 20, 1433, modifierMessage),
            (2, 23, 1359, "Identifier expected. 'this' is a reserved word that cannot be used here."),
            (3, 23, 1005, commaMessage),
            (4, 20, 1433, modifierMessage),
            (5, 30, 1005, commaMessage),
            (5, 32, 1359, "Identifier expected. 'new' is a reserved word that cannot be used here."),
            (5, 37, 1005, commaMessage),
            (5, 38, 1109, "Expression expected."),
            (5, 39, 1005, "';' expected."),
            (5, 40, 1128, "Declaration or statement expected."),
            (5, 42, 1434, "Unexpected keyword or identifier."));
    }

    [Fact]
    public void AcceptsClosedClassMethodsAndValidThisParameters()
    {
        const string source = """
            class C {
                private a(): boolean {
                    return true;
                }

                private b(): boolean {
                    return true;
                }

                method(this: C, value: number): number {
                    return value;
                }
            }

            function first(this: C, async: number, ...rest: number[]): number {
                return async + rest.length;
            }
            """;
        var (_, diagnostics, _) = Parse(source + "\n");

        Assert.Empty(diagnostics.Diagnostics);
    }

    private static void AssertDiagnostics(
        SourceText source,
        DiagnosticBag diagnostics,
        params (int Line, int Column, int Code, string Message)[] expected)
    {
        Assert.Equal(expected.Length, diagnostics.Diagnostics.Count);
        for (var index = 0; index < expected.Length; index++)
        {
            var diagnostic = diagnostics.Diagnostics[index];
            var position = source.GetLinePosition(diagnostic.Span.Start);
            Assert.Equal(expected[index], (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message));
        }
    }

    private static (SourceText Source, DiagnosticBag Diagnostics, SourceFileSyntax File) Parse(string text)
    {
        var source = SourceText.FromString(text, "index.ts");
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(source, diagnostics);
        return (source, diagnostics, file);
    }
}

