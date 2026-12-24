namespace TypeScriptCS.Tests;

public sealed class HeldoutV7ClassAccessorVisibilityTests
{
    [Fact]
    public void ResolvesStaticAndInstanceAccessorsWithImplicitAnySetter()
    {
        const string source = """
            class C {
                x: string;
                get y() { return null; }
                set y(x) { }
                foo() { }

                static a: string;
                static get b() { return null; }
                static set b(x) { }
                static foo() { }
            }

            var c: C;
            c.x;
            c.y;
            c.y = 1;
            c.foo();

            C.a;
            C.b();
            C.b = 1;
            C.foo();
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015", strict: false));
    }

    [Fact]
    public void StillRejectsIncompatibleGetterPropertyAssignment()
    {
        const string source = """
            class C {
                get y() { return 1; }
                set y(x) { }
            }
            var c: C;
            c.y = 'bad';
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", strict: false, sortByFile: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((6, 1, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
    }
}
