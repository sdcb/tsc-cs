using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ParenthesizedTrailingCommentRegressionTests
{
    [Fact]
    public void PreservesTrailingLineCommentInsideParentheses()
    {
        const string source = """
            const shouldTransform =
              a &&
              !(
                (b || c) // don't transform binary data // don't transform streams
              );
            """ + "\n";

        const string expected = """
            "use strict";
            const shouldTransform = a &&
                !((b || c) // don't transform binary data // don't transform streams
                );
            """ + "\n";

        Assert.Equal(expected, Emit(source));
    }

    [Fact]
    public void PreservesDetachedClassLeadingCommentInSynthesizedConstructor()
    {
        const string source = """
            class C {
              // header

              /** doc a */
              a: number;

              // section b
              /** doc b */
              b: number = 1;
            }
            """ + "\n";

        const string expected = """
            "use strict";
            class C {
                constructor() {
                    // header
                    // section b
                    /** doc b */
                    this.b = 1;
                }
            }
            """ + "\n";

        Assert.Equal(expected, Emit(source));
    }

    private static string Emit(string source)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new JavaScriptEmitter(new JavaScriptEmitOptions("commonjs", "es2018")).Emit(file);
    }
}
