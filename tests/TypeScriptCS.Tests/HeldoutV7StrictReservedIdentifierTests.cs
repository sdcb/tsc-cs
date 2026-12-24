namespace TypeScriptCS.Tests;

public sealed class HeldoutV7StrictReservedIdentifierTests
{
    [Fact]
    public void ReportsStrictReservedWordInClassConstructorParameter()
    {
        const string source = """
            "use strict";

            class test {
                constructor (static) { }
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", strict: false, sortByFile: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((4, 18, 1213), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Identifier expected. 'static' is a reserved word in strict mode. Class definitions are automatically in strict mode.",
            diagnostic.Message);
    }

    [Fact]
    public void ReportsStrictReservedWordInScriptAndExternalModuleContexts()
    {
        var script = TestCompiler.CompileDiagnosticsWithPositions("var static = 1;", target: "es2015", strict: false, sortByFile: false);
        var scriptDiagnostic = Assert.Single(script);
        Assert.Equal((1, 5, 1212), (scriptDiagnostic.Line, scriptDiagnostic.Column, scriptDiagnostic.Code));

        var module = TestCompiler.CompileDiagnosticsWithPositions(
            "export {};\nvar static = 1;",
            target: "es2015",
            strict: false,
            sortByFile: false);
        var moduleDiagnostic = Assert.Single(module);
        Assert.Equal((2, 5, 1214), (moduleDiagnostic.Line, moduleDiagnostic.Column, moduleDiagnostic.Code));
    }
}
