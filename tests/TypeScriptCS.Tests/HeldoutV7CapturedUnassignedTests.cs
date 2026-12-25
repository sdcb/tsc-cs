namespace TypeScriptCS.Tests;

public sealed class HeldoutV7CapturedUnassignedTests
{
    private static readonly IReadOnlyDictionary<string, string> AllowedCases = new Dictionary<string, string>
    {
        ["AllowsCapturedVariableAssignedBeforeFunctionDeclaration"] = """
            export {};
            let cond: boolean;
            cond = true;
            function f() {
                while (cond) {}
            }
            """,
        ["ParameterShadowDoesNotInheritOuterUnassignedState"] = """
            export {};
            let cond: boolean;
            function f(cond: boolean) {
                while (cond) {}
            }
            """,
        ["NestedFunctionAssignedInSiblingCallbackDoesNotReportUnassigned"] = """
            export {};
            const register = () => {
                let container: string;
                const setup = () => { container = "ready"; };
                const test = function() { return container.length; };
                setup();
                return test();
            };
            """,
        ["FunctionReadingLaterConstDeclarationDoesNotReportUnassigned"] = """
            export {};
            export function readValue() {
                return laterValue();
            }
            const laterValue = () => 1;
            """,
        ["CapturedTopLevelVariableAssignedAfterFunctionDeclaration"] = """
            export {};
            let cond: boolean;
            function f() {
                while (cond) {}
            }
            cond = true;
            """,
    };

    public static TheoryData<string> AllowedCaseNames => new(AllowedCases.Keys);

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

    [Theory]
    [MemberData(nameof(AllowedCaseNames))]
    public void AllowsCapturedVariableWithoutUnassignedDiagnostic(string caseName)
    {
        var source = AllowedCases[caseName];

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }
}
