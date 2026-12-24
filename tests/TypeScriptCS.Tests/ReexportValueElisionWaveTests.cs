using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ReexportValueElisionWaveTests
{
    [Fact]
    public void CommonJsElidesPureTypeDefaultAndNamedReexportsAndKeepsRuntimeValues()
    {
        using var project = TemporaryProject.Create(
            CommonJsConfig(),
            ("src/types.ts", """
                export interface Shape { width: number }
                export type Name = string;
                type DefaultType = { value: number };
                export default DefaultType;
                """),
            ("src/values.ts", """
                export const count = 1;
                export class Box { value = count; }
                export enum Kind { One }
                export function make(): number { return count; }
                const answer = 42;
                export default answer;
                """),
            ("src/index.ts", """
                export { Shape, Name, default as DefaultType } from "./types";
                export { default as DefaultValue, count, Box, Kind, make } from "./values";
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        var emitted = File.ReadAllText(Path.Combine(project.Directory, "out", "index.js"));
        Assert.DoesNotContain("require(\"./types\")", emitted);
        Assert.DoesNotContain("Shape", emitted);
        Assert.DoesNotContain("Name", emitted);
        Assert.DoesNotContain("DefaultType", emitted);
        Assert.Contains("var values_1 = require(\"./values\");", emitted);
        Assert.Contains("Object.defineProperty(exports, \"DefaultValue\"", emitted);
        Assert.Contains("Object.defineProperty(exports, \"count\"", emitted);
        Assert.Contains("Object.defineProperty(exports, \"Box\"", emitted);
        Assert.Contains("Object.defineProperty(exports, \"Kind\"", emitted);
        Assert.Contains("Object.defineProperty(exports, \"make\"", emitted);
    }

    [Fact]
    public void CommonJsElidesLocalTypeExportsAndTypeOnlyImportUses()
    {
        using var project = TemporaryProject.Create(
            CommonJsConfig(),
            ("src/types.ts", """
                export interface Contract { id: number }
                export type Alias = string;
                """),
            ("src/index.ts", """
                import { Contract, Alias } from "./types";
                interface LocalContract { name: string }
                const localValue = 7;
                export { Contract, Alias, LocalContract, localValue };
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        var emitted = File.ReadAllText(Path.Combine(project.Directory, "out", "index.js"));
        Assert.DoesNotContain("require(\"./types\")", emitted);
        Assert.DoesNotContain("Contract", emitted);
        Assert.DoesNotContain("Alias", emitted);
        Assert.DoesNotContain("LocalContract", emitted);
        Assert.Contains("exports.localValue = void 0;", emitted);
        Assert.Contains("const localValue = 7;", emitted);
        Assert.Contains("exports.localValue = localValue;", emitted);
    }

    [Fact]
    public void CommonJsFollowsRuntimeValueAliasesAndStarExportBoundaries()
    {
        using var project = TemporaryProject.Create(
            CommonJsConfig(),
            ("src/target.ts", """
                export interface Pure { x: number }
                export type Alias = string;
                export const value = 1;
                export class RuntimeClass {}
                export enum RuntimeEnum { One }
                """),
            ("src/alias.ts", """
                export { Pure as AliasPure, Alias as AliasType, value as AliasValue } from "./target";
                """),
            ("src/star.ts", "export * from \"./target\";\n"),
            ("src/type-star.ts", "export type * from \"./target\";\n"),
            ("src/priority-star.ts", """
                export type * from "./target";
                export * from "./target";
                """),
            ("src/index.ts", """
                export { AliasPure, AliasType, AliasValue } from "./alias";
                export { Pure as StarPure, value as StarValue } from "./star";
                export { Pure as TypeStarPure, value as TypeStarValue } from "./type-star";
                export { Pure as PriorityPure, value as PriorityValue } from "./priority-star";
                import type * as TypeOnlyNamespace from "./star";
                export { TypeOnlyNamespace };
                export * as RuntimeNamespace from "./target";
                """));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        var emitted = File.ReadAllText(Path.Combine(project.Directory, "out", "index.js"));
        Assert.DoesNotContain("AliasPure", emitted);
        Assert.DoesNotContain("AliasType", emitted);
        Assert.DoesNotContain("StarPure", emitted);
        Assert.DoesNotContain("TypeStarPure", emitted);
        Assert.DoesNotContain("TypeStarValue", emitted);
        Assert.DoesNotContain("PriorityPure", emitted);
        Assert.DoesNotContain("TypeOnlyNamespace", emitted);
        Assert.DoesNotContain("require(\"./type-star\")", emitted);
        Assert.Contains("Object.defineProperty(exports, \"AliasValue\"", emitted);
        Assert.Contains("Object.defineProperty(exports, \"StarValue\"", emitted);
        Assert.Contains("Object.defineProperty(exports, \"PriorityValue\"", emitted);
        Assert.Contains("exports.RuntimeNamespace = __importStar(require(\"./target\"));", emitted);

        var priorityStar = File.ReadAllText(Path.Combine(project.Directory, "out", "priority-star.js"));
        Assert.Contains("__exportStar(require(\"./target\"), exports);", priorityStar);
    }

    [Fact]
    public void CommonJsHonorsConstEnumPreservationForValueAliases()
    {
        using (var project = TemporaryProject.Create(
                   CommonJsConfig(preserveConstEnums: false),
                   ("src/modes.ts", "export const enum Mode { On }\n"),
                   ("src/index.ts", "export { Mode as RenamedMode } from \"./modes\";\n")))
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
            Assert.False(result.HasErrors, FormatDiagnostics(result));
            var emitted = File.ReadAllText(Path.Combine(project.Directory, "out", "index.js"));
            Assert.DoesNotContain("RenamedMode", emitted);
            Assert.DoesNotContain("require(\"./modes\")", emitted);
        }

        using (var project = TemporaryProject.Create(
                   CommonJsConfig(preserveConstEnums: true),
                   ("src/modes.ts", "export const enum Mode { On }\n"),
                   ("src/index.ts", "export { Mode as RenamedMode } from \"./modes\";\n")))
        {
            var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));
            Assert.False(result.HasErrors, FormatDiagnostics(result));
            var emitted = File.ReadAllText(Path.Combine(project.Directory, "out", "index.js"));
            Assert.Contains("var modes_1 = require(\"./modes\");", emitted);
            Assert.Contains("Object.defineProperty(exports, \"RenamedMode\"", emitted);
        }
    }

    private static string CommonJsConfig(bool preserveConstEnums = false) => $$"""
        {
          "compilerOptions": {
            "target": "es2018",
            "module": "commonjs",
            "moduleResolution": "bundler",
            "strict": true,
            "rootDir": "src",
            "outDir": "out",
            "skipLibCheck": true,
            "types": []{{(preserveConstEnums ? ",\n    \"preserveConstEnums\": true" : string.Empty)}}
          },
          "include": ["src/**/*.ts"]
        }
        """;

    private static string FormatDiagnostics(CompilationResult result) =>
        string.Join(Environment.NewLine, result.Diagnostics.Select(static diagnostic => diagnostic.Message));

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-reexport-wave", Guid.NewGuid().ToString("N"));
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
