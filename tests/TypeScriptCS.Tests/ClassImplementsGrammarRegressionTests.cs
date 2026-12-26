namespace TypeScriptCS.Tests;

public sealed class ClassImplementsGrammarRegressionTests
{
    private const string InvalidTargetMessage =
        "A class can only implement an identifier/qualified-name with optional type arguments.";

    [Fact]
    public void InvalidThisImplementsTargetOnClassDeclarationReportsOnlyTS2500()
    {
        const string source = """
            class B {}
            interface I {}
            class D extends B {
              constructor() {
                class C implements this.I {}
                super();
                void C;
              }
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2500, diagnostic.Code);
        Assert.Equal(InvalidTargetMessage, diagnostic.Message);
        Assert.Equal("this.I", source.Substring(diagnostic.Span.Start, diagnostic.Span.Length));
    }

    [Fact]
    public void InvalidCallImplementsTargetOnClassDeclarationReportsOnlyTS2500()
    {
        const string source = """
            declare function foo(x: unknown): any;
            class B {}
            class D extends B {
              constructor() {
                class C implements foo(this) {}
                super();
                void C;
              }
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2500, diagnostic.Code);
        Assert.Equal(InvalidTargetMessage, diagnostic.Message);
        Assert.Equal("foo(this)", source.Substring(diagnostic.Span.Start, diagnostic.Span.Length));
    }

    [Fact]
    public void InvalidImplementsTargetsOnClassExpressionsReportOnlyTS2500()
    {
        const string thisSource = """
            class B {}
            interface I {}
            class D extends B {
              constructor() {
                const C = class implements this.I {};
                super();
                void C;
              }
            }
            """;
        var thisDiagnostic = Assert.Single(TestCompiler.CompileDiagnostics(thisSource));
        Assert.Equal(2500, thisDiagnostic.Code);
        Assert.Equal(InvalidTargetMessage, thisDiagnostic.Message);
        Assert.Equal("this.I", thisSource.Substring(thisDiagnostic.Span.Start, thisDiagnostic.Span.Length));

        const string callSource = """
            declare function foo(x: unknown): any;
            class B {}
            class D extends B {
              constructor() {
                const C = class implements foo(this) {};
                super();
                void C;
              }
            }
            """;
        var callDiagnostic = Assert.Single(TestCompiler.CompileDiagnostics(callSource));
        Assert.Equal(2500, callDiagnostic.Code);
        Assert.Equal(InvalidTargetMessage, callDiagnostic.Message);
        Assert.Equal("foo(this)", callSource.Substring(callDiagnostic.Span.Start, callDiagnostic.Span.Length));
    }

    [Fact]
    public void ValidQualifiedImplementsTargetRemainsAccepted()
    {
        const string source = """
            namespace N {
              export interface I {}
            }
            class B {}
            class D extends B implements N.I {}
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }
}
