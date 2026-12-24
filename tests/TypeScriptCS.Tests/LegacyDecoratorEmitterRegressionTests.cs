using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Project;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class LegacyDecoratorEmitterRegressionTests
{
    [Fact]
    public void CommonJsLegacyClassExportsPrecedeDecoratorsAndUseEnumMetadata()
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), """
                {
                  "compilerOptions": {
                    "target": "es2015",
                    "module": "commonjs",
                    "strict": false,
                    "experimentalDecorators": true,
                    "emitDecoratorMetadata": true,
                    "skipDefaultLibCheck": true,
                    "types": [],
                    "outDir": "out"
                  },
                  "files": ["index.ts"]
                }
                """);
            File.WriteAllText(Path.Combine(directory, "index.ts"), """
                declare function dec(...args: any[]): any;
                export enum Kind { A, B }
                @dec
                export class Custom {
                    @dec
                    type: Kind;
                }
                """);

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: true);
            Assert.Empty(result.Diagnostics);
            var output = File.ReadAllText(Path.Combine(directory, "out", "index.js"));

            Assert.Contains("class Custom {\n}", output);
            Assert.Contains("__metadata(\"design:type\", Number)", output);
            Assert.DoesNotContain("design:paramtypes", output);
            Assert.DoesNotContain("export { Custom }", output);
            Assert.True(output.IndexOf("exports.Custom = Custom;", StringComparison.Ordinal) <
                        output.IndexOf("__decorate([", StringComparison.Ordinal));
            Assert.Contains("exports.Custom = Custom = __decorate([", output);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void StaticFieldTrailingCommentsAndAssertedTemplatePrecedenceMatchOracle()
    {
        const string source =
            "export class Flags {\n" +
            "    static A = 'a'; // done\n" +
            "}\n" +
            "declare const version: unknown;\n" +
            "const versionStr = version ? (`${version}` as \"4\" | \"6\") : undefined;\n" +
            "void versionStr;\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var output = new JavaScriptEmitter(new JavaScriptEmitOptions("commonjs", "es2015")).Emit(syntax);

        Assert.Contains("Flags.A = 'a'; // done", output);
        Assert.Contains("version ? `${version}` : undefined", output);
        Assert.DoesNotContain("version ? (`${version}`)", output);
    }
}
