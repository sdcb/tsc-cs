using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ModernStatementEmitterTests
{
    [Fact]
    public void EmitsSwitchAndTryStatementsWithTypesErased()
    {
        const string source =
            "export function f(x: number): string {\n" +
            "    switch (x) {\n" +
            "        case 1:\n" +
            "            return \"one\";\n" +
            "        default:\n" +
            "            break;\n" +
            "    }\n" +
            "    try {\n" +
            "        return String(x);\n" +
            "    } catch (e) {\n" +
            "        return \"err\";\n" +
            "    } finally {\n" +
            "        console.log(\"done\");\n" +
            "    }\n" +
            "}\n";

        Assert.Equal(
            "export function f(x) {\n" +
            "    switch (x) {\n" +
            "        case 1:\n" +
            "            return \"one\";\n" +
            "        default:\n" +
            "            break;\n" +
            "    }\n" +
            "    try {\n" +
            "        return String(x);\n" +
            "    }\n" +
            "    catch (e) {\n" +
            "        return \"err\";\n" +
            "    }\n" +
            "    finally {\n" +
            "        console.log(\"done\");\n" +
            "    }\n" +
            "}\n",
            Emit(source));
    }

    [Fact]
    public void SkipsAmbientDeclarationsInJavaScript()
    {
        const string source =
            "declare var globalValue: number;\n" +
            "declare function ambient(): void;\n" +
            "declare class Ambient {}\n" +
            "namespace N {\n" +
            "    export declare var hidden: number;\n" +
            "    export var visible = 1;\n" +
            "}\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "var N;\n" +
            "(function (N) {\n" +
            "    N.visible = 1;\n" +
            "})(N || (N = {}));\n",
            Emit(source));
    }

    [Fact]
    public void PreservesSyncArrowParenthesesAndParenthesizesAsyncParameter()
    {
        const string source = "const f = (x: number) => x;\nconst g = x => x;\nconst h = async x => x;\n";

        Assert.Equal(
            "\"use strict\";\n" +
            "const f = (x) => x;\n" +
            "const g = x => x;\n" +
            "const h = async (x) => x;\n",
            Emit(source));
    }

    private static string Emit(string text)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(text, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new JavaScriptEmitter().Emit(file);
    }
}
