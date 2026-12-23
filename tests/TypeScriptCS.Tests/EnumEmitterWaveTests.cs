using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class EnumEmitterWaveTests
{
    [Fact]
    public void FoldsConstantEnumValuesAndOmitsComputedDeclarationInitializers()
    {
        const string source = """
            declare function f(): number;
            enum E {
                A = +0,
                B,
                C = 1 << 2,
                D = "x" + "y",
                E = D
            }
            enum F {
                A = f(),
                B = A + 1
            }
            """ + "\n";

        Assert.Equal(
            """
            "use strict";
            var E;
            (function (E) {
                E[E["A"] = 0] = "A";
                E[E["B"] = 1] = "B";
                E[E["C"] = 4] = "C";
                E["D"] = "xy";
                E["E"] = "xy";
            })(E || (E = {}));
            var F;
            (function (F) {
                F[F["A"] = f()] = "A";
                F[F["B"] = F.A + 1] = "B";
            })(F || (F = {}));
            """ + "\n",
            EmitJavaScript(source));

        Assert.Equal(
            """
            declare function f(): number;
            declare enum E {
                A = 0,
                B = 1,
                C = 4,
                D = "xy",
                E = "xy"
            }
            declare enum F {
                A,
                B
            }
            """ + "\n",
            EmitDeclaration(source));
    }

    private static string EmitJavaScript(string source)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new JavaScriptEmitter().Emit(file);
    }

    private static string EmitDeclaration(string source)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new DeclarationEmitter().Emit(file);
    }
}
