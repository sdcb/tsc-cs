using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class EmitCommentFidelityWaveTests
{
    [Fact]
    public void PreservesCommentsBetweenVariableDeclarators()
    {
        const string source = """
            var A = 1,
                // first comment
                B = 2,
                C = 3;
            """ + "\n";
        const string expected =
            "\"use strict\";\n" +
            "var A = 1, \n" +
            "// first comment\n" +
            "B = 2, C = 3;\n";

        Assert.Equal(expected, Emit(source));
    }

    [Fact]
    public void KeepsInlineCommentAfterBinaryOperatorBeforeContinuation()
    {
        const string source = """
            function check(a: boolean, b: boolean) {
                return a && // allow duplicate
                    b;
            }
            """ + "\n";
        const string expected = """
            "use strict";
            function check(a, b) {
                return a && // allow duplicate
                    b;
            }
            """ + "\n";

        Assert.Equal(expected, Emit(source));
    }

    [Fact]
    public void PreservesCommentBetweenThenAndElseClauses()
    {
        const string source = """
            function choose(x: number) {
                if (x)
                    return 1;
                // fallback
                else
                    return 2;
            }
            """ + "\n";
        const string expected = """
            "use strict";
            function choose(x) {
                if (x)
                    return 1;
                // fallback
                else
                    return 2;
            }
            """ + "\n";

        Assert.Equal(expected, Emit(source));
    }

    [Fact]
    public void PreservesCommentsBetweenJsxAttributes()
    {
        const string source = """
            const view = <label
                id="a"
                // Screen reader only
                style={srOnly}
            />;
            """ + "\n";

        var output = Emit(source, jsx: "react");

        Assert.Contains("// Screen reader only", output);
        Assert.Contains("style: srOnly", output);
    }

    [Fact]
    public void PreservesCommentAfterDeclarationEquals()
    {
        const string source = """
            function compute() {
                const result =
                    // explanation
                    1;
                return result;
            }
            """ + "\n";
        const string expected =
            "\"use strict\";\n" +
            "function compute() {\n" +
            "    const result = \n" +
            "    // explanation\n" +
            "    1;\n" +
            "    return result;\n" +
            "}\n";

        Assert.Equal(expected, Emit(source));
    }

    [Fact]
    public void PreservesCommentAfterObjectPropertyColon()
    {
        const string source = """
            const options = {
                value:
                    // reason
                    42,
            };
            """ + "\n";
        const string expected =
            "\"use strict\";\n" +
            "const options = {\n" +
            "    value: \n" +
            "    // reason\n" +
            "    42,\n" +
            "};\n";

        Assert.Equal(expected, Emit(source));
    }

    [Fact]
    public void PreservesCommentAfterIfOpeningParenthesis()
    {
        const string source = """
            function check(x: number) {
                if (
                    // check x
                    x > 0
                ) {
                    return 1;
                }
                return 0;
            }
            """ + "\n";
        const string expected = """
            "use strict";
            function check(x) {
                if (
                // check x
                x > 0) {
                    return 1;
                }
                return 0;
            }
            """ + "\n";

        Assert.Equal(expected, Emit(source));
    }

    [Fact]
    public void IgnoresDotsInsideCommentsWhenLocatingPropertyAccessOperator()
    {
        const string source = """
            function take(value: any) {
                return value.items
                    // trailing period in comment.
                    .slice(0);
            }
            """ + "\n";
        const string expected = """
            "use strict";
            function take(value) {
                return value.items
                    // trailing period in comment.
                    .slice(0);
            }
            """ + "\n";

        Assert.Equal(expected, Emit(source));
    }

    private static string Emit(string source, string? jsx = null)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.tsx"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        var options = new JavaScriptEmitOptions("esnext", "es2018");
        if (jsx is not null)
        {
            options = options with
            {
                Jsx = jsx,
                JsxFactory = "React.createElement",
                JsxFragmentFactory = "React.Fragment",
            };
        }

        return new JavaScriptEmitter(options).Emit(file);
    }
}
