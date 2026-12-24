using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class EmitterCommentFormattingWaveTests
{
    [Fact]
    public void PreservesFullBlockCommentContainingNestedCommentMarker()
    {
        const string source = """
            class C {
                /**
                 * top
                 * ```ts
                 * /**
                 * inner
                 *+/
                 * ```
                 */
                static value = 1;
            }
            """ + "\n";

        var output = EmitJavaScript(source, "es2018");
        Assert.Contains("/**\n * top\n * ```ts\n * /**\n * inner\n *+/\n * ```\n */", output);
        Assert.Contains("C.value = 1;", output);
    }

    [Fact]
    public void KeepsSameLineCommentsOnEmptySwitchClauses()
    {
        const string source = """
            switch (value) {
                case 32: // space
                case 9: // tab
                    break;
            }
            """ + "\n";

        Assert.Equal(
            """
            "use strict";
            switch (value) {
                case 32: // space
                case 9: // tab
                    break;
            }
            """ + "\n",
            EmitJavaScript(source));
    }

    [Fact]
    public void FormatsEmptyForSectionsAndKeepsDoWhileOnClosingBraceLine()
    {
        const string source = """
            declare let i: number, n: number;
            for (;;) { break; }
            for (; i < n; i++) { break; }
            for (i = 0;;) { break; }
            do {
                i++;
            } while (i < n);
            """ + "\n";

        var output = EmitJavaScript(source);
        Assert.Contains("for (;;) {", output);
        Assert.Contains("for (; i < n; i++) {", output);
        Assert.Contains("for (i = 0;;) {", output);
        Assert.Contains("} while (i < n);", output);
    }

    [Fact]
    public void DoesNotInsertSpaceAfterOpeningParenthesisBeforeLeadingBlockComment()
    {
        const string source = """
            declare function make(value: unknown): void;
            make(/*component*/ undefined);
            """ + "\n";

        Assert.Contains("make(/*component*/ undefined);", EmitJavaScript(source));
    }

    private static string EmitJavaScript(string source, string target = "es2022")
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", target)).Emit(file);
    }
}
