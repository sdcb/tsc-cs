namespace TypeScriptCS.Tests;

public sealed class HeldoutV7CapturedUnassignedTests
{
    [Fact]
    public void ReportsCapturedTopLevelVariableWithNoAssignment()
    {
        const string source = """
            export {};
            let cond: boolean;
            function f() {
                while (cond) {}
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            sortByFile: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((4, 12, 2454), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Variable 'cond' is used before being assigned.", diagnostic.Message);
    }

    [Fact]
    public void AllowsCapturedVariableAssignedBeforeFunctionDeclaration()
    {
        const string source = """
            export {};
            let cond: boolean;
            cond = true;
            function f() {
                while (cond) {}
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }

    [Fact]
    public void ParameterShadowDoesNotInheritOuterUnassignedState()
    {
        const string source = """
            export {};
            let cond: boolean;
            function f(cond: boolean) {
                while (cond) {}
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }

    [Fact]
    public void NestedFunctionAssignedInSiblingCallbackDoesNotReportUnassigned()
    {
        const string source = """
            export {};
            const register = () => {
                let container: string;
                const setup = () => { container = "ready"; };
                const test = function() { return container.length; };
                setup();
                return test();
            };
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }

    [Fact]
    public void FunctionReadingLaterConstDeclarationDoesNotReportUnassigned()
    {
        const string source = """
            export {};
            export function readValue() {
                return laterValue();
            }
            const laterValue = () => 1;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }
}
