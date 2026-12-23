using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Project;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ModuleEmitterGroundTruthTests
{
    [Fact]
    public void ModuleAugmentationAndReferencePathMergeWithoutRecursingOnCyclicTypes()
    {
        const string config = """
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "commonjs",
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["b.ts"]
            }
            """;
        using var project = TemporaryProject.Create(
            config,
            ("node_modules/math2d/index.d.ts", """
                export as namespace Math2d;
                export interface Point { x: number; y: number; }
                export class Vector implements Point {
                    x: number;
                    y: number;
                    constructor(x: number, y: number);
                    translate(dx: number, dy: number): Vector;
                }
                export function getLength(p: Vector): number;
                """),
            ("math2d-augment.d.ts", """
                import * as Math2d from 'math2d';
                declare module 'math2d' {
                    interface Vector {
                        reverse(): Math2d.Point;
                    }
                }
                """),
            ("b.ts", """
                /// <reference path="math2d-augment.d.ts" />
                import * as m from 'math2d';
                let v = new m.Vector(3, 2);
                let magnitude = m.getLength(v);
                let p: m.Point = v.translate(5, 5);
                p = v.reverse();
                var t = p.x;
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void ReferenceLibrariesAreLoadedAndNoLibReportsMissingGlobalTypes()
    {
        const string withDom = """
            {
              "compilerOptions": {
                "target": "esnext",
                "module": "commonjs",
                "lib": ["esnext"],
                "declaration": true,
                "skipLibCheck": true
              },
              "files": ["file1.ts"]
            }
            """;
        using (var project = TemporaryProject.Create(
                   withDom,
                   ("file1.ts", """
                       /// <reference lib="dom" />
                       export declare const elem: HTMLElement;
                       """)))
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
            Assert.Empty(result.Diagnostics);
            var emitted = File.ReadAllText(Path.Combine(project.Directory, "file1.js"));
            Assert.Contains("/// <reference lib=\"dom\" />", emitted);
        }

        const string noLib = """
            {
              "compilerOptions": {
                "target": "esnext",
                "module": "commonjs",
                "noLib": true,
                "declaration": true,
                "skipLibCheck": true
              },
              "files": ["fakelib.ts", "file1.ts"]
            }
            """;
        using (var project = TemporaryProject.Create(
                   noLib,
                   ("fakelib.ts", """
                       interface Object { }
                       interface Array<T> { }
                       interface String { }
                       interface Boolean { }
                       interface Number { }
                       interface Function { }
                       interface RegExp { }
                       interface IArguments { }
                       """),
                   ("file1.ts", """
                       /// <reference lib="dom" />
                       export declare interface HTMLElement { field: string; }
                       export const elem: HTMLElement = { field: 'a' };
                       """)))
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
            Assert.Equal(
                [("CallableFunction", 2318), ("NewableFunction", 2318)],
                result.Diagnostics
                    .Where(static diagnostic => diagnostic.Code == 2318)
                    .Select(static diagnostic => (diagnostic.Message.Split('\'')[1], diagnostic.Code))
                    .ToArray());
            var emitted = File.ReadAllText(Path.Combine(project.Directory, "file1.js"));
            Assert.Contains("/// <reference lib=\"dom\" />", emitted);
        }
    }

    [Fact]
    public void CommonJsElidesUnusedImportsAndUsesOracleTempNamesAndCallShape()
    {
        const string source =
            "import { unused } from './unused';\n" +
            "import pkg from './package.json';\n" +
            "import { directive } from './lit.js';\n" +
            "export const name = pkg.name;\n" +
            "export const value = directive();\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var emitted = new JavaScriptEmitter(new JavaScriptEmitOptions("commonjs", "es2020")).Emit(syntax);
        Assert.DoesNotContain("require(\"./unused\")", emitted);
        Assert.Contains("const package_json_1 = __importDefault(require(\"./package.json\"));", emitted);
        Assert.Contains("const lit_js_1 = require(\"./lit.js\");", emitted);
        Assert.Contains("exports.value = (0, lit_js_1.directive)();", emitted);
    }

    [Fact]
    public void EsmRetainsImportReferencedByInterfaceComputedPropertyName()
    {
        const string source =
            "import { matcher } from './patterns';\n" +
            "import { unused } from './unused';\n" +
            "export interface Matcher { [matcher](): void; }\n";
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);

        var emitted = new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "esnext")).Emit(syntax);
        Assert.Contains("import { matcher } from './patterns';", emitted);
        Assert.DoesNotContain("unused", emitted);
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory) => Directory = directory;

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-ground-truth", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
