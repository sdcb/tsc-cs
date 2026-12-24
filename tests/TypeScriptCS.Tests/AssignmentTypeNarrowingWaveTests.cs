using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class AssignmentTypeNarrowingWaveTests
{
    [Fact]
    public void AssignmentDestructuringUsesDeclaredTypesAndUpdatesFlow()
    {
        const string source = """
            function test() {
                let x: string | number | boolean | RegExp;
                x = "";
                [x] = [true];
                const asBoolean: boolean = x;
                [x = ""] = [1];
                const asStringOrNumber: string | number = x;
                ({ x } = { x: true });
                const asBooleanAgain: boolean = x;
                ({ y: x } = { y: 1 });
                const asNumber: number = x;
                ({ x = "" } = { x: true });
                const asStringOrBoolean: string | boolean = x;
                ({ y: x = /a/ } = { y: 1 });
                const asNumberOrRegExp: number | RegExp = x;
                void asBoolean;
                void asStringOrNumber;
                void asBooleanAgain;
                void asNumber;
                void asStringOrBoolean;
                void asNumberOrRegExp;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ReportsTopLevelUninitializedArrayReadInForOf()
    {
        const string source = """
            let a: string[];
            let x: string;
            for (x of a) {
                x;
            }
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((3, 11, 2454), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Variable 'a' is used before being assigned.", diagnostic.Message);
    }

    [Fact]
    public void TopLevelAnnotatedUnionNarrowsToCompatibleArrayInitializer()
    {
        const string source = """
            type AOrArrA<T> = T | T[];
            const arr: AOrArrA<{ x?: "ok" }> = [{ x: "ok" }];
            arr.push({ x: "ok" });
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", noErrorTruncation: true, sortByFile: false);
}
