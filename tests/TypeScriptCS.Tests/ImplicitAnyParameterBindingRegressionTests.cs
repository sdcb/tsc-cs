using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ImplicitAnyParameterBindingRegressionTests
{
    [Fact]
    public void ParameterImplicitAnyTracksEffectiveNoImplicitAny()
    {
        const string source = "const f = (x) => x;\nfunction g(y) { return y; }\n";
        Assert.Equal(
            [
                (1, 12, 7006, "Parameter 'x' implicitly has an 'any' type."),
                (2, 12, 7006, "Parameter 'y' implicitly has an 'any' type."),
            ],
            Compile(source, strict: false, noImplicitAny: true));

        Assert.DoesNotContain(
            Compile(source, strict: true, noImplicitAny: false),
            static diagnostic => diagnostic.Code == 7006);
    }

    [Fact]
    public void BindingPatternParametersReportEligibleTs7031Leaves()
    {
        Assert.Equal(
            [
                (1, 13, 7031, "Binding element 'x' implicitly has an 'any' type."),
                (1, 24, 7031, "Binding element 'z' implicitly has an 'any' type."),
            ],
            Compile("function f([x, {y = 1, z}]) {}\n", strict: false, noImplicitAny: true));
        Assert.Equal(
            [(1, 13, 7031, "Binding element 'x' implicitly has an 'any' type.")],
            Compile("const f = ({x}) => x;\n", strict: false, noImplicitAny: true));
        Assert.Equal(
            [(1, 17, 7031, "Binding element 'b' implicitly has an 'any' type.")],
            Compile("function f({a: {b}}) {}\n", strict: false, noImplicitAny: true));
        Assert.Equal(
            [(1, 15, 7031, "Binding element 'x' implicitly has an 'any' type.")],
            Compile("function f([, x]) {}\n", strict: false, noImplicitAny: true));
        Assert.Empty(Compile("function f({...rest}) {}\n", strict: false, noImplicitAny: true));
        Assert.Empty(Compile("function f([...rest]) {}\n", strict: false, noImplicitAny: true));
        Assert.Empty(Compile("function f({a = 1}) {}\n", strict: false, noImplicitAny: true));
    }

    [Fact]
    public void TypedDefaultedAndContextualBindingPatternParametersDoNotReport()
    {
        Assert.Empty(Compile("function f({x}: {x:number}) {}\n", strict: false, noImplicitAny: true));
        Assert.Empty(Compile("function f({x} = {x:1}) {}\n", strict: false, noImplicitAny: true));
        Assert.Empty(Compile("const f = ({x}: any) => x;\n", strict: false, noImplicitAny: true));
        Assert.Empty(Compile(
            "const f: (arg: {x:number}) => any = ({x}) => x;\n",
            strict: false,
            noImplicitAny: true));
        Assert.Empty(Compile(
            "const f: (arg: [number]) => any = ([x]) => x;\n",
            strict: false,
            noImplicitAny: true));
    }

    [Fact]
    public void RestParametersUseTs7019AndPatternRestReportsLeafTs7031()
    {
        Assert.Equal(
            [(1, 12, 7019, "Rest parameter 'xs' implicitly has an 'any[]' type.")],
            Compile("function f(...xs) {}\n", strict: false, noImplicitAny: true));
        Assert.Equal(
            [(1, 12, 7019, "Rest parameter 'ys' implicitly has an 'any[]' type.")],
            Compile("const g = (...ys) => {};\n", strict: false, noImplicitAny: true));
        Assert.Equal(
            [(1, 16, 7031, "Binding element 'x' implicitly has an 'any' type.")],
            Compile("function h(...[x]) {}\n", strict: false, noImplicitAny: true));
        Assert.Empty(Compile(
            "const f: (...xs: number[]) => any = (...xs) => 1;\n",
            strict: false,
            noImplicitAny: true));
    }

    [Fact]
    public void ContextualArityAndRestFollowCallbackSignatureRules()
    {
        Assert.Equal(
            [(1, 7, 2322), (1, 33, 7006), (1, 36, 7006)],
            Compile(
                "const f: (x: number) => void = (x, y) => {};\n",
                strict: false,
                noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 7, 2322), (1, 41, 7006), (1, 44, 7006)],
            Compile(
                "const f: (x: number) => void = function(x, y) {};\n",
                strict: false,
                noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 60, 2345), (1, 61, 7006), (1, 64, 7006)],
            Compile(
                "declare function call(cb: (x: number) => void): void; call((x, y) => {});\n",
                strict: false,
                noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 37, 2322), (1, 39, 7006), (1, 42, 7006)],
            Compile(
                "const o: { m(x: number): void } = { m(x, y) {} };\n",
                strict: false,
                noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());

        Assert.Empty(Compile(
            "const f: (x: number) => void = function(x, ...ys) {};\n",
            strict: false,
            noImplicitAny: true));
        Assert.Empty(Compile(
            "declare function call(cb: (x: number) => void): void; call(function(x, ...ys) {});\n",
            strict: false,
            noImplicitAny: true));
        Assert.Empty(Compile(
            "const f: () => void = function(...ys) {};\n",
            strict: false,
            noImplicitAny: true));
    }

    [Fact]
    public void ExplicitThisAndDefaultInitializersFollowContextRules()
    {
        Assert.Equal(
            [(1, 12, 7006), (1, 18, 7006)],
            Compile("function f(this, x) {}\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 20, 7006)],
            Compile("const f = function(this) {};\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 13, 7006), (1, 19, 7006)],
            Compile("class C { m(this, x) {} }\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 15, 7006), (1, 21, 7006)],
            Compile("const o = { m(this, x) {} };\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 21, 7006)],
            Compile("const o = { m(this, x) {} };\n", strict: true, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Empty(Compile(
            "const o: { m(x: number): void } = { m(this, x) {} };\n",
            strict: false,
            noImplicitAny: true));

        Assert.Equal(
            [(1, 12, 7006)],
            Compile("function f(x = null) {}\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 12, 7006)],
            Compile("function f(x = undefined) {}\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Empty(Compile("const f = (x = (undefined as any)) => x;\n", strict: false, noImplicitAny: true));
        Assert.Empty(Compile("function f(x = null) {}\n", strict: true, noImplicitAny: true));
        Assert.Empty(Compile("function f(x = null) {}\n", strict: true, noImplicitAny: false));
    }

    [Fact]
    public void ObjectLiteralMethodsAndBodylessSignaturesReportImplicitAny()
    {
        Assert.Equal(
            [(1, 15, 7006)],
            Compile("const o = { m(x) { return x; } };\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 16, 7031)],
            Compile("const o = { m({x}) { return x; } };\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 15, 7019)],
            Compile("const o = { m(...xs) { return xs; } };\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 21, 7006), (1, 32, 7031), (1, 49, 7019)],
            Compile(
                "const o = { async m(x) {}, *g({y}) {}, async *h(...zs) {} };\n",
                strict: false,
                noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());

        Assert.Equal(
            [(1, 12, 7006)],
            Compile("function f(x): void; function f(x: number) {}\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 31, 7006)],
            Compile("abstract class C { abstract m(x): void; }\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 21, 7006)],
            Compile("declare class C { m(x): void; }\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 17, 7006)],
            Compile("interface I { m(x): void; }\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 11, 7006)],
            Compile("type F = (x) => void;\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 12, 7031)],
            Compile("type F = ({x}) => void;\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 11, 7019)],
            Compile("type F = (...xs) => void;\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 21, 7031), (1, 25, 7019)],
            Compile("declare function f({x}, ...ys): void;\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 16, 7006)],
            Compile("interface I { (x): void; }\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 15, 7006)],
            Compile("type C = new (x) => object;\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
    }

    [Fact]
    public void ComputedBindingKeysAndArrayRestElementsMatchTs7031Rules()
    {
        Assert.Equal(
            [(1, 41, 2537, "Type '{}' has no matching index signature for type 'string'.")],
            Compile(
                "declare const key: string; function f({[key]: x}) { void x; }\n",
                strict: false,
                noImplicitAny: true));
        Assert.Equal(
            [(1, 20, 7031)],
            Compile("function f({['a']: x}) { void x; }\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 37, 7031)],
            Compile("const key = 'a'; function f({[key]: x}) { void x; }\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 54, 7031)],
            Compile(
                "declare const key: unique symbol; function f({[key]: x}) { void x; }\n",
                strict: false,
                noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());

        Assert.Equal(
            [(1, 13, 7031), (1, 19, 7031)],
            Compile("function f([x, ...rest]) { void x; void rest; }\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 23, 7031)],
            Compile("function f([x = 1, ...rest]) { void x; void rest; }\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 18, 7031)],
            Compile("function f([, ...rest]) { void rest; }\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 13, 7031), (1, 20, 7031)],
            Compile("function f([x, ...[y]]) { void x; void y; }\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 16, 7031)],
            Compile("function f(...[x]) { void x; }\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
    }

    [Fact]
    public void ComputedBindingKeyIndexErrorsAndExitCodesMatchOracleQuadrants()
    {
        const string indexSignatureMessage =
            "Type '{}' has no matching index signature for type 'string'.";
        var quadrants = new[] { (false, false), (false, true), (true, false), (true, true) };

        foreach (var source in new[]
        {
            "declare const key: string; function f({[key]: x}) { void x; }\n",
            "declare const key: string; function f({[key]: {x}}) { void x; }\n",
        })
        {
            foreach (var (strict, noImplicitAny) in quadrants)
            {
                var (exitCode, diagnostics) = CompileWithExit(source, strict, noImplicitAny);
                Assert.Equal(CompilerExitCodes.Diagnostics, exitCode);
                Assert.Equal([(1, 41, 2537, indexSignatureMessage)], diagnostics);
                Assert.DoesNotContain(diagnostics, static diagnostic => diagnostic.Code is 7006 or 7031);
            }
        }

        const string anyIndexMessage = "Type 'any' cannot be used as an index type.";
        foreach (var source in new[]
        {
            "declare const key: any; function f({[key]: x}) { void x; }\n",
            "declare const key: any; function f({[key]: {x}}) { void x; }\n",
        })
        {
            foreach (var (strict, noImplicitAny) in quadrants)
            {
                var (exitCode, diagnostics) = CompileWithExit(source, strict, noImplicitAny);
                Assert.Equal(CompilerExitCodes.Diagnostics, exitCode);
                Assert.Equal([(1, 38, 2538, anyIndexMessage)], diagnostics);
                Assert.DoesNotContain(diagnostics, static diagnostic => diagnostic.Code is 7006 or 7031);
            }
        }
    }

    [Fact]
    public void LegalComputedBindingKeysPreserveImplicitAnyAndExitSemantics()
    {
        const string implicitAnyMessage = "Binding element 'x' implicitly has an 'any' type.";
        foreach (var (source, column) in new[]
        {
            ("function f({['a']: x}) { void x; }\n", 20),
            ("const key = 'a'; function f({[key]: x}) { void x; }\n", 37),
        })
        {
            foreach (var (strict, noImplicitAny) in new[] { (false, false), (true, false) })
            {
                var (exitCode, diagnostics) = CompileWithExit(source, strict, noImplicitAny);
                Assert.Equal(CompilerExitCodes.Success, exitCode);
                Assert.Empty(diagnostics);
            }

            foreach (var (strict, noImplicitAny) in new[] { (false, true), (true, true) })
            {
                var (exitCode, diagnostics) = CompileWithExit(source, strict, noImplicitAny);
                Assert.Equal(CompilerExitCodes.Diagnostics, exitCode);
                Assert.Equal([(1, column, 7031, implicitAnyMessage)], diagnostics);
            }
        }
    }

    [Fact]
    public void SetterImplicitAnyTracksEffectiveNoImplicitAny()
    {
        Assert.Equal(
            [(1, 15, 7032), (1, 17, 7006)],
            Compile("class C { set p(x) {} }\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Empty(Compile("class C { set p(x) {} }\n", strict: true, noImplicitAny: false));
        Assert.Equal(
            [(1, 15, 7032), (1, 18, 7031)],
            Compile("class C { set p({x}) {} }\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 40, 7032), (1, 42, 7006)],
            Compile(
                "const o = { get p() { return 1; }, set q(x) {} };\n",
                strict: false,
                noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 17, 7032), (1, 20, 7031)],
            Compile("const o = { set p({x}) {} };\n", strict: false, noImplicitAny: true)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Empty(Compile("const o = { set p({x}) {} };\n", strict: true, noImplicitAny: false));
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(
        string source,
        bool strict,
        bool noImplicitAny) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2020",
            strict: strict,
            noImplicitAny: noImplicitAny,
            sortByFile: false);

    private static (
        int ExitCode,
        (int Line, int Column, int Code, string Message)[] Diagnostics) CompileWithExit(
        string source,
        bool strict,
        bool noImplicitAny)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var config = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["compilerOptions"] = new Dictionary<string, object?>
                {
                    ["target"] = "es2020",
                    ["module"] = "commonjs",
                    ["skipLibCheck"] = true,
                    ["noEmit"] = true,
                    ["strict"] = strict,
                    ["noImplicitAny"] = noImplicitAny,
                },
                ["files"] = new[] { "index.ts" },
            });
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);

            var project = ProjectLoader.Load(directory);
            var result = Compiler.CompileProject(project, emit: false);
            var diagnostics = result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate =>
                        candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (
                        position.Line + 1,
                        position.Character + 1,
                        diagnostic.Code,
                        diagnostic.Message);
                })
                .ToArray();
            return (
                CompilerExitCodes.FromResult(result, project.Options, emitRequested: false),
                diagnostics);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
