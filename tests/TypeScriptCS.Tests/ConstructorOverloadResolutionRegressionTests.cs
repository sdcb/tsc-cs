namespace TypeScriptCS.Tests;

public sealed class ConstructorOverloadResolutionRegressionTests
{
    [Fact]
    public void ResolvesDirectAndNamespacedClassConstructorOverloads()
    {
        const string source = """
            declare class Position {
              constructor(line: number, character: number);
            }
            declare class MyRange {
              constructor(start: Position, end: Position);
              constructor(startLine: number, startCharacter: number, endLine: number, endCharacter: number);
            }
            const r = new MyRange(1, 2, 3, 4);
            const r2 = new MyRange(new Position(1, 2), new Position(3, 4));

            declare namespace api {
              class Position {
                constructor(line: number, character: number);
              }
              class Range {
                constructor(start: Position, end: Position);
                constructor(startLine: number, startCharacter: number, endLine: number, endCharacter: number);
              }
            }
            const a = new api.Range(1, 2, 3, 4);
            const b = new api.Range(new api.Position(1, 2), new api.Position(3, 4));
            void r; void r2; void a; void b;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void SelectsOptionalAndRestConstructorOverloads()
    {
        const string source = """
            declare class C {
              constructor(a: string, b?: number);
              constructor(...xs: boolean[]);
            }
            new C("x");
            new C("x", 1);
            new C(true, false, true);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void EnforcesTupleRestArityAndElementTypes()
    {
        const string source = """
            declare class Pair {
              constructor(...xs: [string, number]);
            }
            declare class ArrayElement {
              constructor(...xs: [string[]]);
            }
            new Pair("x", 1);
            new ArrayElement(["x"]);
            new Pair();
            new Pair("x", 1, 2);
            new ArrayElement("x");
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);

        Assert.Collection(
            diagnostics,
            static diagnostic =>
            {
                Assert.Equal(2554, diagnostic.Code);
                Assert.Contains("Expected 2 arguments, but got 0.", diagnostic.Message);
            },
            static diagnostic =>
            {
                Assert.Equal(2554, diagnostic.Code);
                Assert.Contains("Expected 2 arguments, but got 3.", diagnostic.Message);
            },
            static diagnostic =>
            {
                Assert.Equal(2345, diagnostic.Code);
                Assert.Contains("Argument of type 'string' is not assignable to parameter of type 'string[]'.", diagnostic.Message);
            });
    }

    [Fact]
    public void ResolvesInterfaceConstructSignaturesAndLiteralOverloadOrder()
    {
        const string source = """
            interface ShortResult { kind: "short"; }
            interface LongResult { kind: "long"; }
            interface Factory {
              new (value: string): ShortResult;
              new (value: "literal"): LongResult;
              new (value: number, extra: number): ShortResult;
            }
            declare const Factory: Factory;
            const literal: LongResult = new Factory("literal");
            const text: ShortResult = new Factory("other");
            const numbers: ShortResult = new Factory(1, 2);
            void literal; void text; void numbers;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void InheritsOverloadedConstructSignaturesFromGenericBase()
    {
        const string source = """
            declare class Base<T> {
              constructor(value: T);
              constructor(value: T, count: number);
            }
            declare class Derived<T> extends Base<T> {}
            declare class Fixed extends Base<number> {}
            const a: Derived<string> = new Derived<string>("x");
            const b: Derived<number> = new Derived(1, 2);
            const c: Fixed = new Fixed(3);
            new Fixed("wrong");
            void a; void b; void c;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("Argument of type 'string' is not assignable to parameter of type 'number'.", diagnostic.Message);
    }

    [Fact]
    public void HidesConstructorImplementationSignatureWhenOverloadsExist()
    {
        const string source = """
            class C {
              constructor(value: string);
              constructor(value: number | string) {}
            }
            new C(1);
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("Argument of type 'number' is not assignable to parameter of type 'string'.", diagnostic.Message);
    }

    [Fact]
    public void ReportsSingleArgumentDiagnosticWhenOneOverloadHasMatchingArity()
    {
        const string source = """
            declare class C {
              constructor(value: string);
              constructor(value: number, count: number);
            }
            new C(true);
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("Argument of type 'boolean' is not assignable to parameter of type 'string'.", diagnostic.Message);
    }

    [Fact]
    public void ReportsLastOverloadChainWhenCandidatesHaveMatchingArity()
    {
        const string source = """
            declare class C {
              constructor(x: string, y: string);
              constructor(x: number, y: number);
            }
            new C(true, false);
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2769, diagnostic.Code);
        Assert.Contains("No overload matches this call.", diagnostic.Message);
        Assert.Contains("The last overload gave the following error.", diagnostic.Message);
        Assert.Contains("Argument of type 'boolean' is not assignable to parameter of type 'number'.", diagnostic.Message);
    }

    [Fact]
    public void ReportsAggregateConstructorArityDiagnostics()
    {
        const string source = """
            declare class C {
              constructor(a: string, b: string);
              constructor(a: number, b: number, c: number, d: number);
            }
            new C();
            new C(1, 2, 3);
            new C(1, 2, 3, 4, 5);
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);

        Assert.Collection(
            diagnostics,
            static diagnostic =>
            {
                Assert.Equal(2554, diagnostic.Code);
                Assert.Equal("Expected 2-4 arguments, but got 0.", diagnostic.Message);
            },
            static diagnostic =>
            {
                Assert.Equal(2575, diagnostic.Code);
                Assert.Equal(
                    "No overload expects 3 arguments, but overloads do exist that expect either 2 or 4 arguments.",
                    diagnostic.Message);
            },
            static diagnostic =>
            {
                Assert.Equal(2554, diagnostic.Code);
                Assert.Equal("Expected 2-4 arguments, but got 5.", diagnostic.Message);
            });
    }

    [Fact]
    public void ResolvesOverloadedConstructorsOnDirectClassExpressions()
    {
        const string source = """
            const a = new (class {
              constructor(x: string);
              constructor(x: number, y: number);
              constructor(x: string | number, y?: number) {}
            })(1, 2);
            const b = new (class {
              constructor(x: string);
              constructor(x: number, y: number);
              constructor(x: string | number, y?: number) {}
            })("ok");
            new (class {
              constructor(x: string);
              constructor(x: number, y: number);
              constructor(x: string | number, y?: number) {}
            })(true);
            void a; void b;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("Argument of type 'boolean' is not assignable to parameter of type 'string'.", diagnostic.Message);
    }

    [Fact]
    public void PreservesOverloadedClassIdentityInInstanceofBranches()
    {
        const string source = """
            declare namespace api {
              class Range {
                readonly start: number;
                readonly end: number;
                constructor(start: number, end: number);
                constructor(start: number, startCharacter: number, end: number, endCharacter: number);
              }
              interface Item {
                range?: Range | { inserting: Range; replacing: Range };
              }
            }
            declare const item: api.Item;
            if (item.range) {
              const range = item.range instanceof api.Range ? item.range : item.range.replacing;
              void range;
            }

            class Box<T> {
              readonly value: T;
              constructor(value: T);
              constructor(value: T, extra: number);
              constructor(value: T, extra?: number) { this.value = value; }
            }
            class Other { other = 1; }
            function unwrap(x: Box<string> | Other) {
              if (x instanceof Box) {
                const value: string = x.value;
                void value;
              }
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }
}
