using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class GenericUnionConstraintInferenceTests
{
    [Fact]
    public void ContextualSpreadAcceptsUnionWithFunctionAndUndefined()
    {
        const string source = """
            type CSS = {opacity?: number};
            type CSSFn = (args: {side: string; placement: string}) => CSS;
            type CSSStylesProperty = CSS | CSSFn;
            declare function execWithArgsOrReturn<Value extends object | undefined, SidePlacement>(
              valueOrFn: Value | ((args: SidePlacement) => Value),
              args: SidePlacement,
            ): Value;
            declare const unstable_common: CSSStylesProperty | undefined;
            const fnArgs: {side: string; placement: string} = {side: 'top', placement: 'top'};
            const styles: CSS = {...execWithArgsOrReturn(unstable_common, fnArgs)};
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ContextualSpreadAcceptsDirectGenericTypeParameterInference()
    {
        const string source = """
            type CSS = {opacity?: number};
            declare function pass<Value extends object | undefined>(value: Value): Value;
            declare const maybe: CSS | undefined;
            const styles: CSS = {...pass(maybe)};
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ContextualReturnPreservesUndefinedInsteadOfNarrowingArgument()
    {
        const string source = """
            type CSS = {opacity?: number};
            type CSSFn = (args: {side: string; placement: string}) => CSS;
            type CSSStylesProperty = CSS | CSSFn;
            declare function execWithArgsOrReturn<Value extends object | undefined, SidePlacement>(
              valueOrFn: Value | ((args: SidePlacement) => Value),
              args: SidePlacement,
            ): Value;
            declare const unstable_common: CSSStylesProperty | undefined;
            const fnArgs: {side: string; placement: string} = {side: 'top', placement: 'top'};
            const styles: CSS = execWithArgsOrReturn(unstable_common, fnArgs);
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("CSS | undefined", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("not assignable to type 'CSS'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ContextualSpreadRejectsUndefinedAgainstObjectConstraint()
    {
        const string source = """
            type CSS = {opacity?: number};
            type FnArgs = {side: string; placement: string};
            declare function execObjectOnly<Value extends object, SidePlacement>(
              valueOrFn: Value | ((args: SidePlacement) => Value),
              args: SidePlacement,
            ): Value;
            declare const maybeStyles: CSS | ((args: FnArgs) => CSS) | undefined;
            declare const fnArgs: FnArgs;
            const styles: CSS = {...execObjectOnly(maybeStyles, fnArgs)};
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("CSS", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("undefined", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ContextualReturnRejectsIncompatibleFunctionParameter()
    {
        const string source = """
            type CSS = {opacity?: number};
            type FnArgs = {side: string; placement: string};
            declare function execWithArgsOrReturn<Value extends object | undefined, SidePlacement>(
              valueOrFn: Value | ((args: SidePlacement) => Value),
              args: SidePlacement,
            ): Value;
            declare const invalidParam: CSS | ((args: {side: number; placement: string}) => CSS) | undefined;
            declare const fnArgs: FnArgs;
            const result: CSS | undefined = execWithArgsOrReturn(invalidParam, fnArgs);
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("FnArgs", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("side", diagnostic.Message, StringComparison.Ordinal);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-generic-union-constraint", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
