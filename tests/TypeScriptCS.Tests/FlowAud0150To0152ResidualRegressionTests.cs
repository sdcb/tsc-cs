namespace TypeScriptCS.Tests;

public sealed class FlowAud0150To0152ResidualRegressionTests
{
    [Fact]
    public void DeepNamespacedObjectAndFunctionConstructorsRetainClassIdentity()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            namespace A.B { export class Object { objectValue = 1; } }
            class X { x = 1; }
            declare let objectValue: X | A.B.Object;
            if (objectValue.constructor === A.B.Object) {
              objectValue.objectValue;
            }

            namespace C.D { export class Function { functionValue = 2; } }
            declare let functionValue: X | C.D.Function;
            if (functionValue.constructor === C.D.Function) {
              functionValue.functionValue;
            }
            """));
    }

    [Fact]
    public void GlobalObjectAndFunctionRemainRecognizedByBuiltinSymbolIdentity()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare let objectValue: any;
            if (objectValue instanceof Object) {
              const objectText: string = objectValue;
            }

            declare let functionValue: any;
            if (functionValue instanceof Function) {
              const functionText: string = functionValue;
            }
            """));
    }

    [Fact]
    public void NestedSameNamedInstanceofFalseBranchKeepsOnlyOtherClass()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            namespace N1 { export namespace Deep { export class A { a = 1; } } }
            namespace N2 { export namespace Deep { export class A { b = 2; } } }
            declare let value: N1.Deep.A | N2.Deep.A;
            if (!(value instanceof N2.Deep.A)) {
              const narrowed: N1.Deep.A = value;
              narrowed.a;
            }
            """));
    }

    [Fact]
    public void ReverseInstanceofDiagnosticUsesQualifiedClassNames()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            namespace N1 { export class A { a = 1; } }
            namespace N2 { export class A { b = 2; } }
            declare let value: N1.A | N2.A;
            if (!(value instanceof N2.A)) {
              const narrowed: N2.A = value;
            }
            """));

        Assert.Equal((5, 9, 2741), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Property 'b' is missing in type 'N1.A' but required in type 'N2.A'.",
            diagnostic.Message);
    }

    [Fact]
    public void InstanceofDerivationResolvesNamespaceQualifiedBaseSymbols()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            namespace N1 {
              export class Base { n1 = 1; }
              export class Sub extends Base { s1 = 2; }
            }
            namespace N2 {
              export class Base { n2 = 2; }
              export class Sub extends Base { s2 = 3; }
            }
            declare let value: N1.Sub | N2.Sub;
            if (value instanceof N2.Base) {
              const narrowed: N2.Sub = value;
              narrowed.n2;
            }
            """));

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            namespace N1 { export class Base { baseValue = 1; } }
            namespace N2 { export class Sub extends N1.Base { subValue = 2; } }
            class Other { otherValue = 3; }
            declare let value: N1.Base | N2.Sub | Other;
            if (!(value instanceof N1.Base)) {
              const narrowed: Other = value;
              narrowed.otherValue;
            }
            """));
    }

    [Fact]
    public void InstanceofIntersectionPrefersExplicitPrototypeOverConstructReturn()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            interface A { a: number; }
            interface P { p: number; }
            interface Q { q: number; }
            declare const Ctor: { prototype: P } & (new () => Q);
            declare let value: A | P | Q;
            if (value instanceof Ctor) {
              const narrowed: P = value;
              narrowed.p;
            }
            """));

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            interface A { a: number; }
            interface P { p: number; }
            interface Q { q: number; }
            declare const Ctor: { prototype: P } & (new () => Q);
            declare let value: A | P | Q;
            if (value instanceof Ctor) {
              const narrowed: Q = value;
            }
            """));
        Assert.Equal(2741, diagnostic.Code);
        Assert.Equal(
            "Property 'q' is missing in type 'P' but required in type 'Q'.",
            diagnostic.Message);
    }

    [Fact]
    public void CallableIntersectionWithoutConstructSignatureDoesNotNarrowConstructor()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            interface A { a: number; }
            interface B { b: number; }
            declare const Callable: (() => void) & { prototype: B };
            declare let value: A | B;
            if (value.constructor === Callable) {
              const narrowed: B = value;
            }
            """));

        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'A | B' is not assignable to type 'B'.", diagnostic.Message);
    }

    [Fact]
    public void AliasConstBaseHeritageKeepsTypedInstanceofBranches()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            class Base { base = 1; }
            class Other { other = 2; }
            const Alias = Base;
            class Sub extends Alias { sub = 3; }
            declare let value: Sub | Other;
            if (value instanceof Base) {
              const narrowed: Sub = value;
              narrowed.sub;
            }
            if (!(value instanceof Base)) {
              const narrowed: Other = value;
              narrowed.other;
            }
            """));
    }

    [Fact]
    public void DynamicConstructSignatureBaseHeritageKeepsTypedInstanceofBranches()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            class Base { base = 1; }
            class Other { other = 2; }
            declare const BaseCtor: new () => Base;
            class DynamicSub extends BaseCtor { own = 3; }
            declare let value: DynamicSub | Other;
            if (value instanceof Base) {
              const narrowed: DynamicSub = value;
              narrowed.own;
            }
            if (!(value instanceof Base)) {
              const narrowed: Other = value;
              narrowed.other;
            }
            """));
    }

    [Fact]
    public void AliasConstBaseHeritageKeepsValueAccessInInstanceofBranches()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            class Base { base = 1; }
            class Other { other = 2; }
            const Alias = Base;
            class Sub extends Alias { sub = 3; }
            declare let value: Sub | Other;
            if (value instanceof Base) {
              value.sub;
            }
            if (!(value instanceof Base)) {
              value.other;
            }
            """));
    }

    [Fact]
    public void ClassExpressionBaseHeritageKeepsValueAccessInInstanceofBranches()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            class Base { base = 1; }
            class Other { other = 2; }
            const DynamicBase = class extends Base { mixed = 3; };
            class Sub extends DynamicBase { own = 4; }
            declare let value: Sub | Other;
            if (value instanceof Base) {
              value.own;
            }
            if (!(value instanceof Base)) {
              value.other;
            }
            """));
    }

    [Fact]
    public void DynamicConstructSignatureBaseHeritageKeepsValueAccessInInstanceofBranches()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            class Base { base = 1; }
            class Other { other = 2; }
            declare const BaseCtor: new () => Base;
            class DynamicSub extends BaseCtor { own = 3; }
            declare let value: DynamicSub | Other;
            if (value instanceof Base) {
              value.own;
            }
            if (!(value instanceof Base)) {
              value.other;
            }
            """));
    }

    [Fact]
    public void MixinFactoryHeritageKeepsValueAccessInInstanceofBranches()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            class Base { base = 1; }
            class Other { other = 2; }
            function Mixin(BaseCtor: new (...args: any[]) => Base) {
              return class extends Base { mixed = 3; };
            }
            class Mixed extends Mixin(Base) { own = 4; }
            declare let value: Mixed | Other;
            if (value instanceof Base) {
              value.own;
            }
            if (!(value instanceof Base)) {
              value.other;
            }
            """));
    }

    [Fact]
    public void DistinctGenericClassDisplaysRemainUnqualified()
    {
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics("""
            namespace N1 { export class A<T> { a = 1; } }
            namespace N2 { export class A<T> { b = 2; } }
            declare let value: N1.A<string> | N2.A<number>;
            if (!(value instanceof N2.A)) {
              const wrong: N2.A<number> = value;
            }
            """));

        Assert.Equal(2741, diagnostic.Code);
        Assert.Equal(
            "Property 'b' is missing in type 'A<string>' but required in type 'A<number>'.",
            diagnostic.Message);
    }

    [Fact]
    public void NonCollidingClassDisplaysRemainShortAfterInstanceofNarrowing()
    {
        var uniqueNamespace = Assert.Single(TestCompiler.CompileDiagnostics("""
            namespace N1 { export class A { a = 1; } }
            namespace N2 { export class B { b = 2; } }
            declare let value: N1.A | N2.B;
            if (!(value instanceof N1.A)) {
              const wrong: string = value;
            }
            """));
        Assert.Equal("Type 'B' is not assignable to type 'string'.", uniqueNamespace.Message);

        var sameNamespace = Assert.Single(TestCompiler.CompileDiagnostics("""
            namespace N1 {
              export class Base { b = 1; }
              export class Sub extends Base { s = 2; }
            }
            declare let value: N1.Sub;
            if (value instanceof N1.Base) {
              const wrong: string = value;
            }
            """));
        Assert.Equal("Type 'Sub' is not assignable to type 'string'.", sameNamespace.Message);

        var crossNamespaceUnion = Assert.Single(TestCompiler.CompileDiagnostics("""
            namespace N1 {
              export class Root { root = 1; }
              export class L1 extends Root { l1 = 2; }
            }
            namespace N2 {
              export class L2 extends N1.L1 { l2 = 3; }
              export class L3 extends N2.L2 { l3 = 4; }
            }
            declare let value: N1.L1 | N2.L3;
            if (value instanceof N2.L2) {
              const narrowed: N2.L3 = value;
              narrowed.l3;
            }
            if (!(value instanceof N2.L2)) {
              const narrowed: N1.L1 = value;
              narrowed.l1;
            }
            """));
        Assert.Equal(2322, crossNamespaceUnion.Code);
        Assert.Contains(
            "Type 'L2 | L3' is not assignable to type 'L3'.",
            crossNamespaceUnion.Message);
    }

    [Fact]
    public void CollisionQualificationDoesNotMutateSharedClassDisplays()
    {
        var diagnostics = TestCompiler.CompileDiagnostics("""
            namespace N1 { export class A { a = 1; } }
            namespace N2 { export class A { b = 2; } }
            namespace N3 { export class B { c = 3; } }
            declare let pair: N1.A | N2.A;
            if (!(pair instanceof N2.A)) {
              const wrongPair: N2.A = pair;
            }
            declare let other: N3.B;
            const wrongOther: string = other;
            """);

        Assert.Equal(2, diagnostics.Count);
        Assert.Contains(
            diagnostics,
            diagnostic => diagnostic.Code == 2741 &&
                diagnostic.Message == "Property 'b' is missing in type 'N1.A' but required in type 'N2.A'.");
        Assert.Contains(
            diagnostics,
            diagnostic => diagnostic.Code == 2322 &&
                diagnostic.Message == "Type 'B' is not assignable to type 'string'.");
    }

    [Fact]
    public void OptionalPrototypeNarrowsToItsNonNullableInstanceType()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            interface A { a: number; }
            interface P { p: number; }
            interface Q { q: number; }
            declare const Ctor: { prototype?: P } & (new () => Q);
            declare let value: A | P | Q;
            if (value instanceof Ctor) {
              const optional: P | undefined = value;
              optional.p;
              const exact: P = value;
              exact.p;
            }
            """));
    }

    [Fact]
    public void MixedPrototypeUnionMapsEachConstructorConstituent()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            interface A { a: number; }
            interface P { p: number; }
            interface Q { q: number; }
            interface R { r: number; }
            declare const Ctor:
              | (({ prototype: any } & (new () => Q)))
              | (({ prototype: P } & (new () => R)));
            declare let value: A | P | Q | R;
            if (value instanceof Ctor) {
              const narrowed: P | Q = value;
              narrowed;
            }
            """));
    }

    [Fact]
    public void InstanceofDistinguishesSameNamedInterfacesBySymbolIdentity()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            namespace N1 { export interface A { a: number; } }
            namespace N2 { export interface A { b: number; } }
            declare const Ctor: new () => N1.A;
            declare let value: N1.A | N2.A;
            if (value instanceof Ctor) {
              const narrowed: N1.A = value;
              narrowed.a;
            }
            """));

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            namespace N1 { export interface A { a: number; } }
            namespace N2 { export interface A { b: number; } }
            declare const Ctor: new () => N1.A;
            declare let value: N1.A | N2.A;
            if (!(value instanceof Ctor)) {
              value.b;
            }
            """));
    }
}
