using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class OptionalArgumentWaveTests
{
    [Fact]
    public void AcceptsUnionWithUndefinedForOptionalObjectAndFunctionParameters()
    {
        const string source = """
            interface Options { value: number }
            declare function takeOptions(options?: Options): void;
            declare function takeCallback(callback?: () => void): void;
            declare const maybeOptions: Options | undefined;
            declare const maybeCallback: (() => void) | undefined;
            takeOptions(maybeOptions);
            takeCallback(maybeCallback);
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void RejectsPresentUnionMemberIncompatibleWithOptionalParameter()
    {
        const string source = """
            declare function takeOptions(options?: { value: number }): void;
            declare const wrong: { value: string } | { value: number } | undefined;
            takeOptions(wrong);
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2345, diagnostic.Code);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2022");
}

