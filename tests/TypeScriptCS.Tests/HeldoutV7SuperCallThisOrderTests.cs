namespace TypeScriptCS.Tests;

public sealed class HeldoutV7SuperCallThisOrderTests
{
    [Fact]
    public void ReportsThisArgumentEvaluatedBeforeSuperCall()
    {
        const string source = """
            class Base {
                constructor(c) { }
            }
            class D extends Base {
                private _t;
                constructor() {
                    super(this);
                }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", sortByFile: false);

        Assert.Equal([(2, 17, 7006), (5, 13, 7008), (7, 15, 17009)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "'super' must be called before accessing 'this' in the constructor of a derived class.",
            diagnostics[2].Message);
    }

    [Fact]
    public void AllowsThisAfterSuperOrInBothBranches()
    {
        const string source = """
            declare const flag: boolean;
            class Base { }
            class D extends Base {
                x = 1;
                constructor() {
                    if (flag) super(); else super();
                    this.x = 2;
                }
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }

    [Fact]
    public void EvaluatesForInAndForOfRightHandSideBeforeTargetAndBindingDefaults()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            class Base { }
            class Derived extends Base {
                x!: any;
                constructor() {
                    for (this.x of [super()]) {}
                    this;
                }
            }
            """, target: "es2015"));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            class Base { }
            class Derived extends Base {
                x!: string;
                constructor() {
                    for (this.x in (super(), { a: 1 })) {}
                    this;
                }
            }
            """, target: "es2015"));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            class Base { }
            class Derived extends Base {
                x!: number;
                constructor() {
                    for (const [y = this.x] of (super(), [[] as (number | undefined)[][]])) {}
                    this;
                }
            }
            """, target: "es2015"));

        Assert.Equal(
            [17009],
            TestCompiler.CompileDiagnosticsWithPositions("""
                class Base { }
                class Derived extends Base {
                    x!: any;
                    constructor() {
                        for (const [y = super()] of [[this as any]]) {}
                    }
                }
                """, target: "es2015")
                .Select(static diagnostic => diagnostic.Code).ToArray());

        Assert.Equal(
            [17009],
            TestCompiler.CompileDiagnosticsWithPositions("""
                class Base { }
                class Derived extends Base {
                    x!: any;
                    constructor() {
                        for (this.x of [] as any[]) {}
                        super();
                    }
                }
                """, target: "es2015")
                .Select(static diagnostic => diagnostic.Code).ToArray());

    }

    [Fact]
    public void ImplementsClausesAreTypeSideAndDoNotInjectThisBeforeSuper()
    {
        var implementsThis = TestCompiler.CompileDiagnosticsWithPositions("""
            class B {}
            interface I {}
            class D extends B {
              constructor() {
                class C implements this.I {}
                super();
                void C;
              }
            }
            """, target: "es2015");
        Assert.DoesNotContain(implementsThis, static diagnostic => diagnostic.Code == 17009);

        var implementsCall = TestCompiler.CompileDiagnosticsWithPositions("""
            declare function foo(value: any): any;
            class B {}
            class D extends B {
              constructor() {
                class C implements foo(this) {}
                super();
                void C;
              }
            }
            """, target: "es2015");
        Assert.DoesNotContain(implementsCall, static diagnostic => diagnostic.Code == 17009);

        var extendsThis = TestCompiler.CompileDiagnosticsWithPositions("""
            class B {}
            class D extends B {
              constructor() {
                class C extends this {}
                super();
                void C;
              }
            }
            """, target: "es2015");
        Assert.Contains(extendsThis, static diagnostic => diagnostic.Code == 17009);
    }
}
