namespace TypeScriptCS.Tests;

public sealed class NamespaceClassScopeRegressionTests
{
    [Fact]
    public void NamespaceClassMethodsResolveSameNamespaceValues()
    {
        const string source = """
            namespace NS {
              export function helper() { return 1; }
              export const x = helper();
              export function g(): C { return new C(); }
              export class C {
                static reverseIndexOf(items: any[], index: number): any {
                  return items[index];
                }
                clone(): C { return new C(); }
                f() { return helper(); }
                ast() { return C.reverseIndexOf([1], 0); }
              }
            }
            const y = NS.helper();
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015", strict: false));
    }

    [Fact]
    public void NamespaceClassMethodsObserveTypedNamespaceMembers()
    {
        const string source = """
            namespace NS {
              export function helper(): number { return 1; }
              export function text(): string { return "s"; }
              export const num = 42;
              export const annotated: number = 42;
              function localHelper(): number { return 2; }
              export class C {
                value: number = 1;
                clone(): C { return new C(); }
                f(): number { return helper(); }
                bad(): string { return helper(); }
                g(): string { return text(); }
                h(): string { return num; }
                s(): string { return annotated; }
                l(): number { return localHelper(); }
                lc(): C { return new C(); }
              }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(
            source,
            target: "es2015",
            strict: false);
        Assert.Collection(
            diagnostics,
            bad => Assert.Equal(11, bad.Line),
            h => Assert.Equal(13, h.Line),
            s => Assert.Equal(14, s.Line));
        Assert.All(diagnostics, diagnostic => Assert.Equal(2322, diagnostic.Code));
    }

    [Fact]
    public void NamespaceClassHeritageConstructorAndStaticMembersResolve()
    {
        const string source = """
            namespace Geo {
              export function make(): Base { return new Base(1); }
              export class Base {
                x: number = 1;
                constructor(public n: number) {}
                m(): number { return this.x; }
              }
              export class Derived extends Base {
                static count: number = 0;
                static make(): Derived { return new Derived(1); }
                constructor(n: number) {
                  super(n);
                  Base.make();
                }
                m(): number { return super.m() + 1; }
                useBase(): number { return make().m(); }
                other(): Derived { return new Derived(2); }
              }
              export class Generic<T> {
                v!: T;
                self(): Generic<T> { return this; }
                make(): Generic<T> { return new Generic<T>(); }
              }
              export interface I { a: number; }
              export class Impl implements I {
                a: number = 1;
                self(): Impl { return new Impl(); }
              }
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithLineCode(
            source,
            target: "es2015",
            strict: false));
        Assert.Equal((13, 2339), (diagnostic.Line, diagnostic.Code));
        Assert.Equal("Property 'make' does not exist on type 'typeof Base'.", diagnostic.Message);
    }

    [Fact]
    public void NestedAndDottedNamespaceClassesUseEnclosingValues()
    {
        const string source = """
            namespace Outer {
              export function out(): number { return 1; }
              export namespace Inner {
                export function inn(): number { return out(); }
                export const x = "s";
                export class InnerClass {
                  v(): number { return inn() + out(); }
                  make(): InnerClass { return new InnerClass(); }
                  o(): OuterClass { return new OuterClass(); }
                  bad(): number { return x; }
                }
              }
              export class OuterClass {
                val(): number { return out(); }
                make(): OuterClass { return new OuterClass(); }
                ix(): number { return Inner.x; }
              }
            }
            namespace Outer.Inner {
              export class DeepClass {
                f(): number { return inn() + out(); }
                g(): InnerClass { return new InnerClass(); }
                h(): DeepClass { return new DeepClass(); }
              }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(
            source,
            target: "es2015",
            strict: false);
        Assert.Collection(
            diagnostics,
            inner => Assert.Equal(10, inner.Line),
            outer => Assert.Equal(16, outer.Line));
        Assert.All(diagnostics, diagnostic => Assert.Equal(2322, diagnostic.Code));
    }

    [Fact]
    public void NamespaceImportAliasesInsideClassesResolveValuesAndTypes()
    {
        const string source = """
            namespace A {
              export class C { m(): number { return 1; } }
              export function helper(): number { return 1; }
              export namespace Inner {
                export class D { m(): number { return 2; } }
                export function fn(): number { return 3; }
              }
            }
            namespace B {
              import AC = A.C;
              import AH = A.helper;
              import ONS = A.Inner;
              export class D {
                bad1(): string { return new AC().m(); }
                bad2(): string { return AH(); }
                bad3(): string { return new ONS.D().m(); }
                bad4(): string { return ONS.fn(); }
                ok1(): AC { return new AC(); }
                ok2(): number { return AH() + new AC().m() + ONS.fn(); }
              }
            }
            namespace Cns {
              export import AliasC = A.C;
              export class E {
                bad(): string { return new AliasC().m(); }
                ok(): AliasC { return new AliasC(); }
              }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(
            source,
            target: "es2015",
            strict: false);
        Assert.Equal([14, 15, 16, 17, 25], diagnostics.Select(static diagnostic => diagnostic.Line).ToArray());
        Assert.All(diagnostics, diagnostic => Assert.Equal(2322, diagnostic.Code));
    }

    [Fact]
    public void MergedNamespacesShareMembersAcrossClassDeclarations()
    {
        const string source = """
            namespace M {
              export const a = 1;
              export function helper(): number { return a; }
              export class First {
                bad(): string { return a; }
                badH(): string { return helper(); }
                f(): Second { return new Second(); }
              }
            }
            namespace M {
              export function extra(): string { return "s"; }
              export class Second {
                bad(): string { return a; }
                bad2(): number { return extra(); }
                g(): First { return new First(); }
                h(): string { return helper(); }
              }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(
            source,
            target: "es2015",
            strict: false);
        Assert.Equal([5, 6, 13, 14, 16], diagnostics.Select(static diagnostic => diagnostic.Line).ToArray());
        Assert.All(diagnostics, diagnostic => Assert.Equal(2322, diagnostic.Code));
    }

    [Fact]
    public void NamespaceTypeOnlyNamesUsedAsValuesReportTS2693()
    {
        const string source = """
            namespace N {
              export interface I { a: number; }
              export type T = number;
              export enum E { A }
              export class C {
                fI() { return I; }
                fT() { return T; }
                fE() { return E.A; }
                fC() { return C; }
              }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(
            source,
            target: "es2015",
            strict: false);
        Assert.Collection(
            diagnostics,
            interfaceUse =>
            {
                Assert.Equal((6, 2693), (interfaceUse.Line, interfaceUse.Code));
                Assert.Contains("'I'", interfaceUse.Message, StringComparison.Ordinal);
            },
            aliasUse =>
            {
                Assert.Equal((7, 2693), (aliasUse.Line, aliasUse.Code));
                Assert.Contains("'T'", aliasUse.Message, StringComparison.Ordinal);
            });
    }

    [Fact]
    public void QualifiedNamespaceTypeOnlyMemberIsNotAValueProperty()
    {
        const string source = """
            namespace O {
              export interface I { a: number; }
              export type T = number;
              export class C {
                fi() { return O.I; }
                ft() { return O.T; }
              }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(
            source,
            target: "es2015",
            strict: false);
        Assert.Collection(
            diagnostics,
            interfaceAccess =>
            {
                Assert.Equal((5, 2339), (interfaceAccess.Line, interfaceAccess.Code));
                Assert.Equal("Property 'I' does not exist on type 'typeof O'.", interfaceAccess.Message);
            },
            aliasAccess =>
            {
                Assert.Equal((6, 2339), (aliasAccess.Line, aliasAccess.Code));
                Assert.Equal("Property 'T' does not exist on type 'typeof O'.", aliasAccess.Message);
            });
    }

    [Fact]
    public void NamespaceClassFieldsComputedKeysAndStaticBlocksSeeNamespaceScope()
    {
        const string source = """
            namespace Props {
              export const key = "k";
              export function val(): number { return 1; }
              export class P {
                field = val();
                static sfield = val();
                static { val(); }
                [key]: number = 2;
                m() { return val(); }
              }
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015", strict: false));
    }

    [Fact]
    public void NamespaceClassMethodsInferUnannotatedNamespaceConstantsInIsolation()
    {
        const string source = """
            namespace N {
              export function helper(): number { return 1; }
              export const num = 42;
              export class C {
                m(): number { return 1; }
                a(): string { return fromHelper; }
                b(): string { return fromVar; }
                c(): string { return fromProp; }
                d(): string { return fromNew.m(); }
              }
              export const fromHelper = helper();
              export const fromNew = new C();
              export const fromVar = num;
              export const fromProp = fromNew.m();
            }
            namespace S {
              export function helper(): number { return 1; }
              export const f: typeof helper = helper;
              export class C {
                g(): string { return f(); }
                h(): string {
                  const helper = "local";
                  return f;
                }
              }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(
            source,
            target: "es2015",
            strict: false);
        Assert.Equal([6, 7, 8, 9, 20, 23], diagnostics.Select(static diagnostic => diagnostic.Line).ToArray());
        Assert.All(diagnostics, diagnostic => Assert.Equal(2322, diagnostic.Code));
        Assert.Equal("Type '() => number' is not assignable to type 'string'.", diagnostics[^1].Message);
    }

    [Fact]
    public void NamespaceClassInferenceKeepsTypePositionNamesTypeOnly()
    {
        const string source = """
            namespace N {
              export class C { x: number = 1; }
              export const c = ({} as C);
              export const c2 = <C>{};
              export function generic<T>(): T { return {} as T; }
              export const g = generic<C>();
              export class D {
                bad1(): string { return c.x; }
                bad2(): string { return c2.x; }
                bad3(): string { return g.x; }
              }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(
            source,
            target: "es2015",
            strict: false);
        Assert.Equal([8, 9, 10], diagnostics.Select(static diagnostic => diagnostic.Line).ToArray());
        Assert.All(diagnostics, diagnostic => Assert.Equal(2322, diagnostic.Code));
    }
}

