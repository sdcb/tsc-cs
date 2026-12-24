using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class CommonJsEnumExportWaveTests
{
    [Fact]
    public void IntegratesDirectExportAssignmentIntoEnumInitializer()
    {
        var diagnostics = new DiagnosticBag();
        var source = SourceText.FromString(
            "export enum Direction { Up, Down = 2, Left = -1 }\n",
            "enum.ts");
        var file = Parser.ParseSourceFile(source, diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var output = new JavaScriptEmitter(new JavaScriptEmitOptions("commonjs", "es2015")).Emit(file);

        Assert.Equal(
            string.Join(
                "\n",
                "\"use strict\";",
                "Object.defineProperty(exports, \"__esModule\", { value: true });",
                "exports.Direction = void 0;",
                "var Direction;",
                "(function (Direction) {",
                "    Direction[Direction[\"Up\"] = 0] = \"Up\";",
                "    Direction[Direction[\"Down\"] = 2] = \"Down\";",
                "    Direction[Direction[\"Left\"] = -1] = \"Left\";",
                "})(Direction || (exports.Direction = Direction = {}));") + "\n",
            output);
    }
}
