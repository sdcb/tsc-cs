namespace TypeScriptCS.Tests;

public sealed class ConstructorNarrowingKindRegressionTests
{
    [Fact]
    public void PlainPrototypeObjectIsNotAValidConstructorNarrowingCandidate()
    {
        var diagnostics = TestCompiler.CompileDiagnostics("""
            interface A { a: number; }
            interface B { b: number; }
            declare const fake: { prototype: B };
            declare let value: A | B;
            if (value.constructor === fake) {
              const narrowed: B = value;
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'A | B' is not assignable to type 'B'.", diagnostic.Message);
    }

    [Fact]
    public void ClassConstructorStillNarrowsConstructorComparison()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            interface A { a: number; }
            class B { b = 1; }
            declare let value: A | B;
            if (value.constructor === B) {
              const narrowed: B = value;
            }
            """));
    }

    [Fact]
    public void ConstructorComparisonRespectsClassSymbolIdentity()
    {
        var unrelated = TestCompiler.CompileDiagnostics("""
            class A { a = 1; }
            class B { a = 1; }
            declare let value: A;
            if (value.constructor === B) {
              value.a;
            }
            """);
        var unrelatedDiagnostic = Assert.Single(unrelated);
        Assert.Equal(2339, unrelatedDiagnostic.Code);
        Assert.Contains("type 'never'", unrelatedDiagnostic.Message);

        var subclass = TestCompiler.CompileDiagnostics("""
            class Base { b = 1; }
            class Sub extends Base { s = 2; }
            declare let value: Base | Sub;
            if (value.constructor === Base) {
              value.s;
            }
            """);
        var subclassDiagnostic = Assert.Single(subclass);
        Assert.Equal(2339, subclassDiagnostic.Code);
        Assert.Contains("type 'Base'", subclassDiagnostic.Message);

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            class A { a = 1; }
            declare let value: A;
            if (value.constructor === A) {
              value.a;
            }
            """));
    }

    [Fact]
    public void NamespacedObjectIsNotTreatedAsIntrinsicObjectInFlow()
    {
        var instanceofDiagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            namespace N { export class Object { x = 1; } }
            declare let value: any;
            if (value instanceof N.Object) {
              const narrowed: string = value;
            }
            """));
        Assert.Equal(2322, instanceofDiagnostic.Code);
        Assert.Contains("not assignable to type 'string'", instanceofDiagnostic.Message);

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            namespace N { export class Object { x = 1; } }
            class A { a = 1; }
            declare let value: A | N.Object;
            if (value.constructor === N.Object) {
              value.x;
            }
            """));

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare let value: any;
            if (value instanceof Object) {
              const narrowed: string = value;
            }
            """));
    }

    [Fact]
    public void InstanceofUsesClassSymbolsAndSupportsConstructableIntersections()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            namespace N1 { export class A { a = 1; } }
            namespace N2 { export class A { b = 2; } }
            declare let value: N1.A | N2.A;
            if (value instanceof N2.A) {
              const narrowed: N2.A = value;
            }
            """));

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            interface A { a: number; }
            interface B { b: number; }
            declare const C: { prototype: B } & (new () => B);
            declare let value: A | B;
            if (value instanceof C) {
              const narrowed: B = value;
            }
            """));
    }
}

