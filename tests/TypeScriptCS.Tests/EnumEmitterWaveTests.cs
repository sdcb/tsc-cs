using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Project;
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

    [Fact]
    public void FoldsRadixNegativeAndTemplateEnumValues()
    {
        const string source = """
            enum G {
                Hex = 0x10,
                Bin = 0b10,
                Neg = -3,
                HexNext,
                Tem = `a${2}b`,
                NumStr = `${3}x`
            }
            """ + "\n";

        Assert.Equal(
            """
            "use strict";
            var G;
            (function (G) {
                G[G["Hex"] = 16] = "Hex";
                G[G["Bin"] = 2] = "Bin";
                G[G["Neg"] = -3] = "Neg";
                G[G["HexNext"] = -2] = "HexNext";
                G["Tem"] = "a2b";
                G["NumStr"] = "3x";
            })(G || (G = {}));
            """ + "\n",
            EmitJavaScript(source));

        Assert.Equal(
            """
            declare enum G {
                Hex = 16,
                Bin = 2,
                Neg = -3,
                HexNext = -2,
                Tem = "a2b",
                NumStr = "3x"
            }
            """ + "\n",
            EmitDeclaration(source));
    }

    [Fact]
    public void ReportsEnumMemberDelimiterDiagnostic()
    {
        var diagnostics = new DiagnosticBag();
        _ = Parser.ParseSourceFile(
            SourceText.FromString("enum BrokenEnum { A B, C = }\n", "index.ts"),
            diagnostics);

        Assert.Contains(diagnostics.Diagnostics, diagnostic => diagnostic.Code == 1357);
        Assert.DoesNotContain(diagnostics.Diagnostics, diagnostic => diagnostic.Code == 1005 && diagnostic.Message == "',' expected.");
    }

    [Fact]
    public void EmitsMergedEnumsWithOneVariableDeclarationAndSharedConstants()
    {
        const string source = """
            export enum Animals { Cat = 1 }
            export enum Animals { Dog = 2 }
            export enum Animals { CatDog = Cat | Dog }
            """ + "\n";

        Assert.Equal(
            """
            export var Animals;
            (function (Animals) {
                Animals[Animals["Cat"] = 1] = "Cat";
            })(Animals || (Animals = {}));
            (function (Animals) {
                Animals[Animals["Dog"] = 2] = "Dog";
            })(Animals || (Animals = {}));
            (function (Animals) {
                Animals[Animals["CatDog"] = 3] = "CatDog";
            })(Animals || (Animals = {}));
            """ + "\n",
            EmitJavaScript(source));
    }

    [Fact]
    public void EmitsBlockScopedEnumsWithLetAtTopLevelWithVar()
    {
        const string source = """
            { enum Block { A } }
            enum Top { A }
            """ + "\n";

        Assert.Equal(
            """
            "use strict";
            {
                let Block;
                (function (Block) {
                    Block[Block["A"] = 0] = "A";
                })(Block || (Block = {}));
            }
            var Top;
            (function (Top) {
                Top[Top["A"] = 0] = "A";
            })(Top || (Top = {}));
            """ + "\n",
            EmitJavaScript(source));
    }

    [Fact]
    public void PreservesConstEnumAtRuntimeWhenIsolatedModulesIsEnabled()
    {
        const string source = "const enum E { A, B = 2 }\nconsole.log(E.A, E.B);\n";
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-const-enum-isolated",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                "{\"compilerOptions\":{\"target\":\"es2018\",\"module\":\"commonjs\",\"isolatedModules\":true},\"files\":[\"index.ts\"]}");
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            Assert.Empty(result.Diagnostics);
            var outputPath = Assert.Single(result.EmittedFiles);
            var output = File.ReadAllText(outputPath);
            Assert.Contains("var E;", output);
            Assert.Contains("E[E[\"A\"] = 0] = \"A\";", output);
            Assert.Contains("console.log(E.A, E.B);", output);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void FoldsOnlyEntityNameQualifiedConstants()
    {
        const string source = """
            namespace N { export const X = 1; }
            enum Direct { A = N.X, B }
            enum Element { A = N["X"], B }
            enum ParenthesizedReceiver { A = (N).X, B }
            enum ParenthesizedInitializer { A = (N.X), B }
            """ + "\n";

        var javaScript = EmitJavaScript(source);

        Assert.Contains("Direct[Direct[\"A\"] = 1] = \"A\";", javaScript);
        Assert.Contains("Direct[Direct[\"B\"] = 2] = \"B\";", javaScript);
        Assert.Contains("Element[Element[\"A\"] = N[\"X\"]] = \"A\";", javaScript);
        Assert.Contains("Element[Element[\"B\"] = void 0] = \"B\";", javaScript);
        Assert.Contains("ParenthesizedReceiver[ParenthesizedReceiver[\"A\"] = (N).X] = \"A\";", javaScript);
        Assert.Contains("ParenthesizedReceiver[ParenthesizedReceiver[\"B\"] = void 0] = \"B\";", javaScript);
        Assert.Contains("ParenthesizedInitializer[ParenthesizedInitializer[\"A\"] = 1] = \"A\";", javaScript);
        Assert.Contains("ParenthesizedInitializer[ParenthesizedInitializer[\"B\"] = 2] = \"B\";", javaScript);
    }

    [Fact]
    public void PreservesEnumRootElementAccessAndConstEnumValues()
    {
        const string source = """
            namespace N { export const X = 1; }
            const enum Invalid { A = N["X"], B }
            const enum Root { X = 7 }
            const enum FromRoot { Y = Root["X"], Z }
            console.log(FromRoot.Y, FromRoot.Z);
            """ + "\n";
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var javaScript = new JavaScriptEmitter(new JavaScriptEmitOptions { PreserveConstEnums = true }).Emit(file);

        Assert.Contains("Invalid[Invalid[\"A\"] = N[\"X\"]] = \"A\";", javaScript);
        Assert.Contains("Invalid[Invalid[\"B\"] = void 0] = \"B\";", javaScript);
        Assert.Contains("FromRoot[FromRoot[\"Y\"] = 7] = \"Y\";", javaScript);
        Assert.Contains("FromRoot[FromRoot[\"Z\"] = 8] = \"Z\";", javaScript);
        Assert.Contains("console.log(7 /* FromRoot.Y */, 8 /* FromRoot.Z */);", javaScript);
    }

    [Fact]
    public void PreservesImportNamespaceElementAccessUnderIsolatedModules()
    {
        const string source = """
            import * as N from "./m";
            enum E { A = N["X"], B }
            console.log(E.A, E.B);
            """ + "\n";
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-enum-entity-name-isolated",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                "{\"compilerOptions\":{\"target\":\"es2022\",\"module\":\"commonjs\",\"isolatedModules\":true},\"files\":[\"index.ts\"]}");
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            File.WriteAllText(Path.Combine(directory, "m.ts"), "export const X = 1;\n");

            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == 1061);
            Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == 18056);
            var output = File.ReadAllText(result.EmittedFiles.Single(path => path.EndsWith("index.js", StringComparison.Ordinal)));
            Assert.Contains("E[E[\"A\"] = N[\"X\"]] = \"A\";", output);
            Assert.Contains("E[E[\"B\"] = void 0] = \"B\";", output);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void KeepsLeadingDocCommentsOnEnumMembers()
    {
        const string source = """
            enum E {
                /** first member */
                A,
                /** second member */
                B
            }
            """ + "\n";

        Assert.Equal(
            """
            "use strict";
            var E;
            (function (E) {
                /** first member */
                E[E["A"] = 0] = "A";
                /** second member */
                E[E["B"] = 1] = "B";
            })(E || (E = {}));
            """ + "\n",
            EmitJavaScript(source));
    }

    [Fact]
    public void KeepsLeadingDocCommentsOnTransformedStaticFields()
    {
        const string source = """
            class C {
                /** retained field */
                static value = 1;
            }
            """ + "\n";

        Assert.Equal(
            """
            "use strict";
            class C {
            }
            /** retained field */
            C.value = 1;
            """ + "\n",
            EmitJavaScript(source, target: "es2018"));
    }

    private static string EmitJavaScript(string source, string target = "es2022")
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", target)).Emit(file);
    }

    private static string EmitDeclaration(string source)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new DeclarationEmitter().Emit(file);
    }
}
