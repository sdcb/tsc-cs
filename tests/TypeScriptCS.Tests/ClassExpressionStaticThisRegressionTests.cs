namespace TypeScriptCS.Tests;

public sealed class ClassExpressionStaticThisRegressionTests
{
    [Fact]
    public void ClassExpressionStaticAccessorsBindThisToClassValueType()
    {
        const string source = """
            const C = class {
              static other = 1;
              static get value() { return this.other; }
              static set value(v: number) { this.other = v; }
              static method() { return this.other; }
            };
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void ClassExpressionStaticSideInheritsBaseClassStaticMembers()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            class B {
              static other = 1;
            }
            const C = class extends B {
              static get value() { return this.other; }
              static set value(v: number) { this.other = v; }
              static method() { return this.other; }
            };
            const direct: number = C.other;
            const called: number = C.method();
            """));

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            class A {
              static base = "s";
            }
            const Base = class extends A {
              static middle = 2;
            };
            const C = class extends Base {
              static get value() { return this.middle; }
            };
            const middle: number = C.middle;
            """));

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            class B {
              static other = 1;
            }
            const C = class extends B {};
            const bad: string = C.other;
            """));
        Assert.Equal(2322, diagnostic.Code);
    }

    [Fact]
    public void ClassExpressionStaticGettersExposeInferredReturnTypes()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            const C = class {
              static other = 1;
              static get value() { return this.other; }
              static set value(v: number) { this.other = v; }
            };
            const direct: number = C.value;
            """));

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            const C = class { static get s() { return "x"; } };
            const s: number = C.s;
            """));
        Assert.Equal(2322, diagnostic.Code);

        var readonlyDiagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            const C = class { static get s() { return "x"; } };
            C.s = "y";
            """));
        Assert.Equal(2540, readonlyDiagnostic.Code);
    }

    [Fact]
    public void ClassExpressionStaticGetterSetterPairsAllowWritesAndTemplateGettersWidenToString()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            const C = class {
              static _v = 1;
              static get value() { return this._v; }
              static set value(v: number) { this._v = v; }
            };
            C.value = 2;
            """));

        var templateDiagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            const C = class {
              static name = "x";
              static get label() {
                return `item:${this.name}`;
              }
            };
            const good: string = C.label;
            const bad: number = C.label;
            """));
        Assert.Equal(2322, templateDiagnostic.Code);

        var incompatiblePair = TestCompiler.CompileDiagnostics("""
            const C = class {
              static get value() { return 1; }
              static set value(v: string) {}
            };
            C.value = 1;
            """);
        Assert.Contains(incompatiblePair, static diagnostic => diagnostic.Code == 2540);
    }
}
