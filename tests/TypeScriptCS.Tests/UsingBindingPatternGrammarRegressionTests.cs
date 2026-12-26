namespace TypeScriptCS.Tests;

public sealed class UsingBindingPatternGrammarRegressionTests
{
    [Fact]
    public void UsingObjectBindingPatternsReportTS1492WithoutRestrictedLetTS2480()
    {
        const string source = """
            declare const r: any;
            using {x: let} = r;
            export {};
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);

        Assert.Equal(
            [
                (2, 7, 1492, "'using' declarations may not have binding patterns."),
                (2, 11, 1214, "Identifier expected. 'let' is a reserved word in strict mode. Modules are automatically in strict mode."),
            ],
            diagnostics);

        const string shorthand = """
            declare const r: any;
            using {let} = r;
            export {};
            """;

        var shorthandDiagnostics = TestCompiler.CompileDiagnosticsWithPositions(shorthand);
        Assert.Equal(
            [
                (2, 7, 1492, "'using' declarations may not have binding patterns."),
                (2, 8, 1214, "Identifier expected. 'let' is a reserved word in strict mode. Modules are automatically in strict mode."),
            ],
            shorthandDiagnostics);
    }

    [Fact]
    public void UsingAndAwaitUsingBindingPatternsReportOnlyTS1492ForPlainNames()
    {
        const string usingSource = """
            declare const r: any;
            using {x} = r;
            export {};
            """;

        Assert.Equal(
            [(2, 7, 1492, "'using' declarations may not have binding patterns.")],
            TestCompiler.CompileDiagnosticsWithPositions(usingSource));

        const string awaitUsingSource = """
            declare const r: any;
            async function f() { await using {x} = r; }
            export {};
            """;

        Assert.Equal(
            [(2, 34, 1492, "'await using' declarations may not have binding patterns.")],
            TestCompiler.CompileDiagnosticsWithPositions(awaitUsingSource));
    }
}
