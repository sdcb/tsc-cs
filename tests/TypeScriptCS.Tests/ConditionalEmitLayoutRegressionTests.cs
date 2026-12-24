using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ConditionalEmitLayoutRegressionTests
{
    [Fact]
    public void KeepsLoweredNullishConditionLayoutDistinctFromParenthesizedCondition()
    {
        const string source = """
            export function pick(value: boolean | undefined) {
              return {
                direct:
                  value ?? true
                    ? "yes"
                    : "no",
                parenthesized:
                  (value ?? true)
                    ? "yes"
                    : "no",
              };
            }
            """ + "\n";

        const string expected = """
            export function pick(value) {
                return {
                    direct: (value !== null && value !== void 0 ? value : true) ? "yes"
                        : "no",
                    parenthesized: (value !== null && value !== void 0 ? value : true)
                        ? "yes"
                        : "no",
                };
            }
            """ + "\n";

        Assert.Equal(expected, Emit(source));
    }

    private static string Emit(string source)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "es2018")).Emit(file);
    }
}
