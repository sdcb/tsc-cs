using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV5DecoratorAndExponentiationRegressionTests
{
    [Fact]
    public void ReportsArithmeticOperandErrorsForTemplateStringsInCompoundExponentiation()
    {
        const string source = """
            var a = 1 ** `${ 3 }`;
            var b = 1 ** `2${ 3 }`;
            var c = 1 ** `${ 3 }4`;
            var d = 1 ** `2${ 3 }4`;
            var e = `${ 3 }` ** 5;
            var f = `2${ 3 }` ** 5;
            var g = `${ 3 }4` ** 5;
            var h = `2${ 3 }4` ** 5;

            var k = 10;
            k **= `${ 3 }`;
            k **= `2${ 3 }`;
            k **= `2${ 3 }4`;
            kj **= `2${ 3 }4`;
            """;

        var diagnostics = CompileCheck(source, target: "es6");
        const string leftMessage = "The left-hand side of an arithmetic operation must be of type 'any', 'number', 'bigint' or an enum type.";
        const string rightMessage = "The right-hand side of an arithmetic operation must be of type 'any', 'number', 'bigint' or an enum type.";
        Assert.Equal(
            [
                (1, 14, 2363, rightMessage),
                (2, 14, 2363, rightMessage),
                (3, 14, 2363, rightMessage),
                (4, 14, 2363, rightMessage),
                (5, 9, 2362, leftMessage),
                (6, 9, 2362, leftMessage),
                (7, 9, 2362, leftMessage),
                (8, 9, 2362, leftMessage),
                (11, 7, 2363, rightMessage),
                (12, 7, 2363, rightMessage),
                (13, 7, 2363, rightMessage),
                (14, 1, 2304, "Cannot find name 'kj'."),
                (14, 8, 2363, rightMessage),
            ],
            diagnostics);
    }

    [Fact]
    public void AcceptsNumericOperandsInCompoundExponentiation()
    {
        const string source = """
            var k = 10;
            k **= 2;
            k **= 2 ** 3;
            """;

        Assert.Empty(CompileCheck(source, target: "es6"));
    }

    [Fact]
    public void ReportsLegacyClassDecoratorGenericInvocationMismatch()
    {
        const string source = """
            interface I<T> {
                prototype: T,
                m: () => T
            }
            function dec<T>(c: I<T>) { }

            @dec
            class C {
                _brand: any;
                static m() {}
            }
            """;

        var diagnostics = CompileCheck(source, experimentalDecorators: true);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((7, 2, 1238), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Unable to resolve signature of class decorator when called as an expression.\n" +
            "  Argument of type 'typeof C' is not assignable to parameter of type 'I<C>'.\n" +
            "    The types returned by 'm()' are incompatible between these types.\n" +
            "      Type 'void' is not assignable to type 'C'.",
            diagnostic.Message);
    }

    [Fact]
    public void AcceptsLegacyClassDecoratorWithCompatibleConstructorType()
    {
        const string source = """
            interface I<T> {
                prototype: T,
                m: () => T
            }
            function dec<T>(c: I<T>) { }

            @dec
            class C {
                _brand: any;
                static m(): C { return new C(); }
            }
            """;

        Assert.Empty(CompileCheck(source, experimentalDecorators: true));
    }

    [Fact]
    public void AcceptsLegacyClassDecoratorReturningExplicitClassConstructorType()
    {
        const string source = """
            class C {
                static m() {}
            }
            declare function decExact(target: typeof C): typeof C;

            @decExact
            class D {
                static m() {}
            }
            """;

        Assert.Empty(CompileCheck(source, experimentalDecorators: true));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        string target = "es2015",
        bool experimentalDecorators = false)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = target,
            ["noErrorTruncation"] = true,
            ["skipDefaultLibCheck"] = true,
            ["noEmit"] = true,
        };
        if (experimentalDecorators)
        {
            compilerOptions["experimentalDecorators"] = true;
        }

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-heldout-v5-decorator-exponentiation",
            Guid.NewGuid().ToString("N"));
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
