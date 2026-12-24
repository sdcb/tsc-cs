using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class CommonJsImportElisionWaveTests
{
    [Fact]
    public void ElidesDefaultBindingThatIsOnlyUsedAsATypeBeforeSelectingImportHelper()
    {
        const string source = """
            import A, { isA } from './a';
            type X = A;
            console.log(isA());
            """ + "\n";

        Assert.Equal(
            """
            "use strict";
            Object.defineProperty(exports, "__esModule", { value: true });
            const a_1 = require("./a");
            console.log((0, a_1.isA)());
            """ + "\n",
            EmitJavaScript(source));
    }

    [Fact]
    public void KeepsImportStarWhenMixedDefaultAndNamedBindingsAreUsedAtRuntime()
    {
        const string source = """
            import A, { isA } from './a';
            console.log(A, isA());
            """ + "\n";

        var output = EmitJavaScript(source);
        Assert.Contains("const tslib_1 = require(\"tslib\");", output);
        Assert.Contains("const a_1 = tslib_1.__importStar(require(\"./a\"));", output);
        Assert.Contains("console.log(a_1.default, (0, a_1.isA)());", output);
    }

    private static string EmitJavaScript(string source)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        var options = new JavaScriptEmitOptions("commonjs", "es2015")
        {
            ImportHelpers = true,
        };
        return new JavaScriptEmitter(options).Emit(file);
    }
}
