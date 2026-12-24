using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ContextualGenericInstantiationRegressionTests
{
    [Fact]
    public void FixesContextualParametersFromFixedLiteralTypeArguments()
    {
        const string source = """
            declare var f10: <T>(x: T, b: () => (a: T) => void, y: T) => T;
            f10('', () => a => a.foo, '');
            var r9 = f10('', () => (a => a.foo), 1);
            """;

        var diagnostics = CompileCheck(source, strict: false);

        Assert.Equal(
            [
                (2, 22, 2339, "Property 'foo' does not exist on type 'string'."),
                (3, 32, 2339, "Property 'foo' does not exist on type '\"\"'."),
                (3, 38, 2345, "Argument of type '1' is not assignable to parameter of type '\"\"'."),
            ],
            diagnostics);
    }

    [Fact]
    public void ReportsDisjointGenericSignatureInstantiationAndMergedVarDeclarations()
    {
        const string source = """
            // TypeScript Spec, section 4.12.2:
            // If e is an expression of a function type that contains exactly one generic call signature and no other members,
            // and T is a function type with exactly one non - generic call signature and no other members, then any inferences
            // made for type parameters referenced by the parameters of T's call signature are fixed, and e's type is changed
            // to a function type with e's call signature instantiated in the context of T's call signature (section 3.8.5).

            declare function foo<T>(cb: (x: number, y: string) => T): T;
            declare function bar<T, U, V>(x: T, y: U, cb: (x: T, y: U) => V): V;
            declare function baz<T, U>(x: T, y: T, cb: (x: T, y: T) => U): U;

            declare function g<T>(x: T, y: T): T;
            declare function h<T, U>(x: T, y: U): T[] | U[];

            var a: number;
            var a = bar(1, 1, g);      // Should be number
            var a = baz(1, 1, g);      // Should be number

            var b: number | string;
            var b = foo(g);            // Error, number and string are disjoint types
            var b = bar(1, "one", g);  // Error, number and string are disjoint types
            var b = bar("one", 1, g);  // Error, number and string are disjoint types
            var b = baz(b, b, g);      // Should be number | string

            var d: number[] | string[];
            var d = foo(h);            // Should be number[] | string[]
            var d = bar(1, "one", h);  // Should be number[] | string[]
            var d = bar("one", 1, h);  // Should be number[] | string[]
            var d = baz(d, d, g);      // Should be number[] | string[]
            """;

        var diagnostics = CompileCheck(source, strict: null);

        const string numberFailure =
            "Argument of type '<T>(x: T, y: T) => T' is not assignable to parameter of type '(x: number, y: string) => number'.\n" +
            "  Types of parameters 'y' and 'y' are incompatible.\n" +
            "    Type 'string' is not assignable to type 'number'.";
        const string stringFailure =
            "Argument of type '<T>(x: T, y: T) => T' is not assignable to parameter of type '(x: string, y: number) => string'.\n" +
            "  Types of parameters 'y' and 'y' are incompatible.\n" +
            "    Type 'number' is not assignable to type 'string'.";
        const string bMismatch =
            "Subsequent variable declarations must have the same type.  Variable 'b' must be of type 'string | number', but here has type 'unknown'.";

        Assert.Equal(
            [
                (19, 5, 2403, bMismatch),
                (19, 13, 2345, numberFailure),
                (20, 5, 2403, bMismatch),
                (20, 23, 2345, numberFailure),
                (21, 5, 2403, bMismatch),
                (21, 23, 2345, stringFailure),
            ],
            diagnostics);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source, bool? strict)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2015",
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (strict is not null)
        {
            compilerOptions["strict"] = strict;
        }

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-contextual-generic-instantiation",
            Guid.NewGuid().ToString("N"));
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

