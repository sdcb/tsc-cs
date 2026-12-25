namespace TypeScriptCS.Tests;

public sealed class TypeQueryGlobalSymbolResolutionRegressionTests
{
    [Fact]
    public void ResolvesBundledGlobalValuesInQualifiedTypeQueries()
    {
        const string source = """
            const isArray: typeof Array.isArray = Array.isArray;
            const assign: typeof Object.assign = Object.assign;
            const toStr: typeof Object.prototype.toString = Object.prototype.toString;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void PreservesQualifiedGlobalMemberOverloadsAndPredicateTypes()
    {
        const string source = """
            const isArray: typeof Array.isArray = Array.isArray;
            const assign: typeof Object.assign = Object.assign;
            const toStr: typeof Object.prototype.toString = Object.prototype.toString;

            const pair = assign({ left: 1 }, { right: 'ok' });
            const left: number = pair.left;
            const right: string = pair.right;
            const triple = assign({ left: 1 }, { middle: 2 }, { right: true });
            const rightBool: boolean = triple.right;
            const rest = assign({}, {}, {}, {}, {});
            const wrongPair: { right: number } = pair;
            const wrongAssign: typeof Object.assign = (value: string) => value;
            const wrongIsArray: typeof Array.isArray = (value: number) => value > 0;
            const wrongToString: typeof Object.prototype.toString = (value: number) => value;

            function inspect(value: unknown): void {
              if (isArray(value)) {
                const wrongNarrow: number = value;
                void wrongNarrow;
              }
            }

            void left;
            void right;
            void rightBool;
            void rest;
            void inspect;
            void toStr;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022");

        Assert.Equal(
            [
                (11, 2322),
                (12, 2322),
                (13, 2322),
                (14, 2322),
                (18, 2322),
            ],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Code)));
        Assert.Contains("'{ left: 1; } & { right: string; }' is not assignable", diagnostics[0].Message);
        Assert.Contains(
            "type '<T extends {}, U>(target: T, source: U) => T & U'",
            diagnostics[1].Message);
        Assert.Contains("'(arg: any) => arg is any[]'", diagnostics[2].Message);
        Assert.Contains("type '() => string'", diagnostics[3].Message);
        Assert.Contains("Type 'any[]' is not assignable to type 'number'", diagnostics[4].Message);
    }

    [Fact]
    public void QualifiedTypeQueryPrefersLocalValuesOverBundledGlobals()
    {
        const string source = """
            const Array = { isArray: (value: number) => value.toFixed() };
            const localIsArray: typeof Array.isArray = Array.isArray;
            const localString: string = localIsArray(1);
            const wrongLocal: number = localIsArray(1);

            function inspectObjectShadow(): void {
              const Object = { assign: (value: number) => value.toString(16) };
              const localAssign: typeof Object.assign = Object.assign;
              const localHex: string = localAssign(255);
              const wrongHex: number = localAssign(255);
              void localHex;
              void wrongHex;
            }

            void localString;
            void wrongLocal;
            void inspectObjectShadow;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022");

        Assert.Equal(
            [
                (4, 2322),
                (10, 2322),
            ],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Code)));
    }
}
