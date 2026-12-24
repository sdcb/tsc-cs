namespace TypeScriptCS.Tests;

public sealed class HeldoutV8PrivateIdentifierAccessTests
{
    [Fact]
    public void RestrictsInheritedPrivateIdentifierAccessToDeclaringClass()
    {
        const string source = """
            class Base {
                #prop: number = 123;
                static method(x: Derived) {
                    console.log(x.#prop);
                }
            }
            class Derived extends Base {
                static method(x: Derived) {
                    console.log(x.#prop);
                }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: false,
            sortByFile: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((9, 23, 18013), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Property '#prop' is not accessible outside class 'Base' because it has a private identifier.",
            diagnostic.Message);
    }

    [Fact]
    public void ReportsPrivateIdentifierAccessOutsideAnyClassBody()
    {
        const string source = """
            class C {
                #value = 1;
            }
            const instance = new C();
            instance.#value;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: false,
            sortByFile: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((5, 10, 18013), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Property '#value' is not accessible outside class 'C' because it has a private identifier.",
            diagnostic.Message);
    }

    [Fact]
    public void AllowsPrivateIdentifierAccessInsideClassAccessors()
    {
        const string source = """
            class C {
                #value?: string;
                get value(): string {
                    return this.#value ?? '';
                }
                set value(next: string) {
                    this.#value = next;
                }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: true,
            sortByFile: false);

        Assert.Empty(diagnostics);
    }
}
