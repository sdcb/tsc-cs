using TypeScriptCS.Diagnostics;

namespace TypeScriptCS.Tests;

public sealed class V8FlowNarrowingRegressionTests
{
    [Fact]
    public void OptionalNeverDiscriminantWithIntersectionNarrowsDisjointUnion()
    {
        const string source = """
            // Somehow this being an intersection matters.
            type FooAndBaz = { foo: unknown } & { baz: unknown };

            type Disjoint =
             | { readonly value: string; readonly err?: never; }
             | { readonly value?: never; readonly err: FooAndBaz; };

            function test1(result: Disjoint): string {
                if (result.err) {
                    throw result.err;
                }
                // Error, should OK
                return result.value;
            }

            type TrivialIntersection = { a: 1 } & { a: 1 };

            function want0(x: 0) {}

            function test2(a: 0 | TrivialIntersection) {
                if (a === 0) {
                    want0(a); // Fails, but expect to work
                }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void OptionalNeverDiscriminantNarrowsPlainObjectUnion()
    {
        const string source = """
            type Disjoint =
              | { readonly value: string; readonly err?: never }
              | { readonly value?: never; readonly err: { foo: unknown } };

            function test1(result: Disjoint): string {
              if (result.err) {
                throw result.err;
              }
              return result.value;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void TypeofUndefinedDiscriminantPropertyNarrowsDeclaredUnion()
    {
        const string source = """
            declare const a: { error: { prop: string }, result: undefined } | { error: undefined, result: { prop: number } }

            if (typeof a.error === 'undefined') {
                a.result.prop; // number
            }
            else {
                a.error.prop; // string
            }

            if (typeof a.error !== 'undefined') {
                a.error.prop; // string
            }
            else {
                a.result.prop; // number
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void LiteralAndObjectDiscriminantConstituentsNarrowBothBranches()
    {
        const string source = """
            type Shape = { kind: "circle"; radius: number } | { kind: { tag: "square" }; side: number };
            function area(shape: Shape): number {
              if (shape.kind === "circle") {
                return shape.radius;
              }
              return shape.side;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void NonLiteralPropertyDoesNotNarrowUnion()
    {
        const string source = """
            type U = { kind: string; s: string } | { kind: number; n: number };
            function f(u: U): string {
              if (typeof u.kind === "string") {
                return u.s;
              }
              return "x";
            }
            """;

        var diagnostic = Assert.Single(CompileCheckWithLines(source));
        Assert.Equal((4, 2339), (diagnostic.Line, diagnostic.Code));
    }

    [Fact]
    public void OptionalObjectPropertyIsNotADiscriminant()
    {
        const string source = """
            type U = { v: string; err?: { a: 1 } } | { v?: never; err: { b: 2 } };
            function f(u: U): string {
              if (u.err) {
                throw u.err;
              }
              return u.v;
            }
            """;

        var diagnostic = Assert.Single(CompileCheckWithLines(source));
        Assert.Equal((6, 2322), (diagnostic.Line, diagnostic.Code));
    }

    [Fact]
    public void DiscriminantNarrowingStillReportsAssignabilityErrorsInImpossibleBranch()
    {
        const string source = """
            type FooAndBaz = { foo: unknown } & { baz: unknown };
            type Disjoint =
              | { readonly value: string; readonly err?: never }
              | { readonly value?: never; readonly err: FooAndBaz };

            function test(result: Disjoint): string {
              if (result.err) {
                return result.value;
              }
              return result.value;
            }
            """;

        var diagnostic = Assert.Single(CompileCheckWithLines(source));
        Assert.Equal((8, 2322), (diagnostic.Line, diagnostic.Code));
        Assert.Equal("Type 'undefined' is not assignable to type 'string'.", diagnostic.Message);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2015");

    private static (int Line, int Code, string Message)[] CompileCheckWithLines(string source) =>
        TestCompiler.CompileDiagnosticsWithLineCode(source, target: "es2015");
}

