using TypeScriptCS.Diagnostics;

namespace TypeScriptCS.Tests;

public sealed class MutableDiscriminantAliasFlowRegressionTests
{
    [Fact]
    public void AliasedMutableObjectDiscriminantDoesNotBecomeNeverAfterAssignment()
    {
        const string source = """
            type Obj = { kind: "foo"; foo: string } | { kind: { x: 1 }; bar: number };
            function f(obj: Obj) {
              const isFoo = obj.kind === "foo";
              obj.kind = { x: 1 };
              if (isFoo) {
                obj.foo;
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void AliasedMutableObjectDiscriminantStillReportsInvalidComplementAccess()
    {
        const string source = """
            type Obj = { kind: "foo"; foo: string } | { kind: { x: 1 }; bar: number };
            function f(obj: Obj) {
              const isFoo = obj.kind === "foo";
              obj.kind = { x: 1 };
              if (isFoo) {
                obj.foo;
              } else {
                obj.foo;
              }
            }
            """;

        var diagnostic = Assert.Single(CompileCheckWithPositions(source));
        Assert.Equal((8, 9, 2339), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Property 'foo' does not exist on type '{ kind: { x: 1; }; bar: number; }'.",
            diagnostic.Message);
    }

    [Fact]
    public void AliasedMutableLiteralDiscriminantNarrowsBothBranchesAfterAssignment()
    {
        const string source = """
            type Obj = { kind: "foo"; foo: string } | { kind: "bar"; bar: number };
            function f(obj: Obj) {
              const isFoo = obj.kind === "foo";
              obj.kind = "bar";
              if (isFoo) {
                obj.foo;
              } else {
                obj.bar;
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void DirectDiscriminantComparisonAfterAssignmentUsesDeclaredUnion()
    {
        const string source = """
            type Obj = { kind: "foo"; foo: string } | { kind: { x: 1 }; bar: number };
            function f(obj: Obj) {
              obj.kind = { x: 1 };
              if (obj.kind === "foo") {
                obj.foo;
              } else {
                obj.bar;
              }
            }
            """;

        var diagnostic = Assert.Single(CompileCheckWithPositions(source));
        Assert.Equal((4, 7, 2367), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
    }

    [Fact]
    public void AssignmentFlowTypeRemainsVisibleToPropertyReads()
    {
        const string source = """
            type Obj = { kind: "foo"; foo: string } | { kind: { x: 1 }; bar: number };
            function f(obj: Obj) {
              const isFoo = obj.kind === "foo";
              obj.kind = { x: 1 };
              const current: { x: 1 } = obj.kind;
              if (isFoo) {
                obj.foo;
                current;
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2015", strict: null);

    private static (int Line, int Column, int Code, string Message)[] CompileCheckWithPositions(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", strict: null);
}

