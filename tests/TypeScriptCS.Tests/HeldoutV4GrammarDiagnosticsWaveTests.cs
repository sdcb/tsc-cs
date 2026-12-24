using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV4GrammarDiagnosticsWaveTests
{
    [Fact]
    public void ReportsComputedObjectLiteralGetterDiagnostics()
    {
        const string source = """
            var v = { public get [e]() { } };
            """;

        var diagnostics = Compile(source);
        Assert.Collection(
            diagnostics,
            modifier => Assert.Equal(
                (1, 11, 1042, "'public' modifier cannot be used here."),
                (modifier.Line, modifier.Column, modifier.Code, modifier.Message)),
            getter => Assert.Equal(
                (1, 22, 2378, "A 'get' accessor must return a value."),
                (getter.Line, getter.Column, getter.Code, getter.Message)),
            name => Assert.Equal(
                (1, 23, 2304, "Cannot find name 'e'."),
                (name.Line, name.Column, name.Code, name.Message)));
    }

    [Fact]
    public void ReportsExponentiationUnaryEarlySyntaxErrors()
    {
        const string source = """
            var t1 = 10;
            var t2 = 10;
            var s;

            // Error: early syntax error using ES7 SimpleUnaryExpression on left-hand side without ()
            // With templateHead
            `hello ${-t1 ** t2 - t1}`;
            `hello ${-++t1 ** t2 - t1}`;
            `hello ${-t1++ ** t2 - t1}`;
            `hello ${!t1 ** t2 ** --t1 }`;
            `hello ${typeof t1 ** t2 ** t1}`;
            `hello ${1 + typeof t1 ** t2 ** t1}`;

            `hello ${-t1 ** t2 - t1}${-t1 ** t2 - t1}`;
            `hello ${-++t1 ** t2 - t1}${-++t1 ** t2 - t1}`;
            `hello ${-t1++ ** t2 - t1}${-t1++ ** t2 - t1}`;
            `hello ${!t1 ** t2 ** --t1 }${!t1 ** t2 ** --t1 }`;
            `hello ${typeof t1 ** t2 ** t1}${typeof t1 ** t2 ** t1}`;
            `hello ${1 + typeof t1 ** t2 ** t1}${1 + typeof t1 ** t2 ** t1}`;

            `hello ${-t1 ** t2 - t1} hello world ${-t1 ** t2 - t1}`;
            `hello ${-++t1 ** t2 - t1} hello world ${-++t1 ** t2 - t1}`;
            `hello ${-t1++ ** t2 - t1} hello world ${-t1++ ** t2 - t1}`;
            `hello ${!t1 ** t2 ** --t1 } hello world ${!t1 ** t2 ** --t1 }`;
            `hello ${typeof t1 ** t2 ** t1} hello world ${typeof t1 ** t2 ** t1}`;
            `hello ${1 + typeof t1 ** t2 ** t1} hello world ${1 + typeof t1 ** t2 ** t1}`;
            """;

        var expected = new (int Line, int Column, string Operator)[]
        {
            (7, 10, "-"),
            (8, 10, "-"),
            (9, 10, "-"),
            (10, 10, "!"),
            (11, 10, "typeof"),
            (12, 14, "typeof"),
            (14, 10, "-"),
            (14, 27, "-"),
            (15, 10, "-"),
            (15, 29, "-"),
            (16, 10, "-"),
            (16, 29, "-"),
            (17, 10, "!"),
            (17, 31, "!"),
            (18, 10, "typeof"),
            (18, 34, "typeof"),
            (19, 14, "typeof"),
            (19, 42, "typeof"),
            (21, 10, "-"),
            (21, 40, "-"),
            (22, 10, "-"),
            (22, 42, "-"),
            (23, 10, "-"),
            (23, 42, "-"),
            (24, 10, "!"),
            (24, 44, "!"),
            (25, 10, "typeof"),
            (25, 47, "typeof"),
            (26, 14, "typeof"),
            (26, 55, "typeof"),
        };

        var diagnostics = Compile(source);
        Assert.Equal(expected.Length, diagnostics.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            var actual = diagnostics[i];
            Assert.Equal((expected[i].Line, expected[i].Column, 17006), (actual.Line, actual.Column, actual.Code));
            Assert.Equal(DiagnosticMessages.Format(17006, expected[i].Operator), actual.Message);
        }
    }

    [Fact]
    public void ReportsInvalidTypeParameterListRecoveryInTypeLiteral()
    {
        const string source = """
            var f: {
                x: number;
                <-
            };
            """;

        var diagnostics = Compile(source);
        Assert.Collection(
            diagnostics,
            typeParameter => Assert.Equal(
                (3, 6, 1139, "Type parameter declaration expected."),
                (typeParameter.Line, typeParameter.Column, typeParameter.Code, typeParameter.Message)),
            expression => Assert.Equal(
                (4, 1, 1109, "Expression expected."),
                (expression.Line, expression.Column, expression.Code, expression.Message)));
    }

    [Fact]
    public void ReportsAnonymousModuleNamespaceNameDiagnostics()
    {
        const string source =
            "module {\n" +
            "\texport var foo = 1;\n" +
            "\n" +
            "\tmodule {\n" +
            "\t\texport var bar = 1;\n" +
            "\t}\n" +
            "\n" +
            "\tvar bar = 2;\n" +
            "\n" +
            "\tmodule {\n" +
            "\t\tvar x = bar;\n" +
            "\t}\n" +
            "}\n";

        var diagnostics = Compile(source);
        Assert.Collection(
            diagnostics,
            first => Assert.Equal(
                (1, 8, 1437, "Namespace must be given a name."),
                (first.Line, first.Column, first.Code, first.Message)),
            second => Assert.Equal(
                (4, 9, 1437, "Namespace must be given a name."),
                (second.Line, second.Column, second.Code, second.Message)),
            third => Assert.Equal(
                (10, 9, 1437, "Namespace must be given a name."),
                (third.Line, third.Column, third.Code, third.Message)));
    }

    [Fact]
    public void AllowsLegalGettersExponentiationNamespacesAndTypeLiterals()
    {
        const string source = """
            var key = "bar";
            var obj = {
                get foo() { return 1; },
                get [key]() { return 2; },
                get throwing() { throw 1; },
                async method() { return 3; }
            };
            namespace N {
                export var foo = 1;
                namespace Inner {
                    export var bar = 1;
                }
            }
            var typed: { x: number; y: string; <T>(value: T): T; };
            var x = 1;
            var y = 2;
            var parenthesized = (-x) ** y;
            var updatedPrefix = ++x ** y;
            var updatedPostfix = x++ ** y;
            """;

        Assert.Empty(Compile(source));
    }

    [Fact]
    public void StillReportsExportModifiersInOrdinaryBlock()
    {
        const string source = """
            { export var foo = 1; }
            """;

        var diagnostic = Assert.Single(Compile(source));
        Assert.Equal((1, 3, 1184), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Modifiers cannot appear here.", diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2015",
                ["strict"] = false,
                ["noEmit"] = true,
                ["noErrorTruncation"] = true,
                ["skipDefaultLibCheck"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-v4-grammar-diagnostics", Guid.NewGuid().ToString("N"));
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
