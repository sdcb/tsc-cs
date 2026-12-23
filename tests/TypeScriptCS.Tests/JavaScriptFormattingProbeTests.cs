using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class JavaScriptFormattingProbeTests
{
    [Fact]
    public void PreservesArrowBodyCommentsObjectParenthesesAndDeclarationFormatting()
    {
        const string source = """
            export const f = (x: number) =>
              // keep
              ({} as any);
            export const v = 1;
            export class C {
              readonly type = v; // field comment
            }
            function empty() {
            }
            var [, , z] = [0, 1, 2];
            """;

        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var output = new JavaScriptEmitter(new JavaScriptEmitOptions("commonjs", "es2015")).Emit(file);

        Assert.Equal(
            "\"use strict\";\n" +
            "Object.defineProperty(exports, \"__esModule\", { value: true });\n" +
            "exports.C = exports.v = exports.f = void 0;\n" +
            "const f = (x) => \n" +
            "// keep\n" +
            "({});\n" +
            "exports.f = f;\n" +
            "exports.v = 1;\n" +
            "class C {\n" +
            "    constructor() {\n" +
            "        this.type = exports.v; // field comment\n" +
            "    }\n" +
            "}\n" +
            "exports.C = C;\n" +
            "function empty() {\n" +
            "}\n" +
            "var [, , z] = [0, 1, 2];\n",
            output);
    }
}
