using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV6StrictModeRegressionTests
{
    [Fact]
    public void ReportsEvalParameterInStrictFunctionExpression()
    {
        var diagnostics = CompileCheck("""
            "use strict";
            var v = function f(eval) {
            };
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((2, 20, 1100), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Invalid use of 'eval' in strict mode.", diagnostic.Message);
    }

    [Fact]
    public void PreservesSloppyModeBindingsOutsideStrictContexts()
    {
        var diagnostics = CompileStrictModeDiagnostics("""
            var v = function f(eval) {
                return eval;
            };
            var w = function arguments(arguments) {
                return arguments;
            };
            var obj = { set value(eval) {} };
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void PropagatesScriptAndFunctionStrictModeToBindings()
    {
        var diagnostics = CompileStrictModeDiagnostics("""
            "use strict";
            function f(eval) {}
            var { arguments } = { arguments: 1 };
            try {} catch (eval) {}
            var obj = { set foo(arguments) {} };
            function outer(eval) {
                "use strict";
                var arguments = 1;
                function inner(arguments) {}
            }
            """);

        Assert.Equal(
            [
                (2, 12, 1100, "Invalid use of 'eval' in strict mode."),
                (3, 7, 1100, "Invalid use of 'arguments' in strict mode."),
                (4, 15, 1100, "Invalid use of 'eval' in strict mode."),
                (5, 21, 1100, "Invalid use of 'arguments' in strict mode."),
                (6, 16, 1100, "Invalid use of 'eval' in strict mode."),
                (8, 9, 1100, "Invalid use of 'arguments' in strict mode."),
                (9, 20, 1100, "Invalid use of 'arguments' in strict mode."),
            ],
            diagnostics);
    }

    [Fact]
    public void ReportsClassAndExternalModuleStrictModeDiagnostics()
    {
        var classDiagnostics = CompileStrictModeDiagnostics("""
            class C {
                constructor(eval: any) {}
                method(arguments: any) {}
                field = (eval: any) => 1;
                static { var arguments = 1; }
            }
            """);

        var classMessage = "Code contained in a class is evaluated in JavaScript's strict mode which does not allow this use of '{0}'. For more information, see https://developer.mozilla.org/en-US/docs/Web/JavaScript/Reference/Strict_mode.";
        Assert.Equal(
            [
                (2, 17, 1210, string.Format(classMessage, "eval")),
                (3, 12, 1210, string.Format(classMessage, "arguments")),
                (4, 14, 1210, string.Format(classMessage, "eval")),
                (5, 18, 1210, string.Format(classMessage, "arguments")),
            ],
            classDiagnostics);

        var moduleDiagnostics = CompileStrictModeDiagnostics("""
            export {};
            var eval = 1;
            function f(arguments: any) {}
            class C { m(eval: any) {} }
            """);

        Assert.Equal(
            [
                (2, 5, 1215, "Invalid use of 'eval'. Modules are automatically in strict mode."),
                (3, 12, 1215, "Invalid use of 'arguments'. Modules are automatically in strict mode."),
                (4, 13, 1210, string.Format(classMessage, "eval")),
            ],
            moduleDiagnostics);
    }

    [Fact]
    public void ReportsStrictModeBindingGrammarInTypePositionsAndAmbientVariables()
    {
        var diagnostics = CompileStrictModeDiagnostics("""
            "use strict";
            declare function ambientFunction(eval: any): void;
            declare function arguments(x: any): void;
            declare class AmbientClass { method(arguments: any): void; }
            declare function patterned({ eval }: any): void;
            declare var arguments: any;
            interface I { [eval: string]: any; }
            type Fn = (arguments: any) => void;
            """);

        Assert.Equal(
            [
                (5, 30, 1100, "Invalid use of 'eval' in strict mode."),
                (6, 13, 1100, "Invalid use of 'arguments' in strict mode."),
                (7, 16, 1100, "Invalid use of 'eval' in strict mode."),
                (8, 12, 1100, "Invalid use of 'arguments' in strict mode."),
            ],
            diagnostics);
    }

    [Fact]
    public void ReportsStrictModeAssignmentAndUpdateTargets()
    {
        var diagnostics = CompileStrictModeDiagnostics("""
            "use strict";
            eval = 1;
            arguments += 1;
            eval++;
            --arguments;
            """);

        Assert.Equal(
            [
                (2, 1, 1100, "Invalid use of 'eval' in strict mode."),
                (3, 1, 1100, "Invalid use of 'arguments' in strict mode."),
                (4, 1, 1100, "Invalid use of 'eval' in strict mode."),
                (5, 3, 1100, "Invalid use of 'arguments' in strict mode."),
            ],
            diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileStrictModeDiagnostics(string source) =>
        CompileCheck(source)
            .Where(static diagnostic => diagnostic.Code is 1100 or 1210 or 1215)
            .ToArray();

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["strict"] = false,
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v6-strict-mode", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

