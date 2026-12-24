using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class R5TypeOnlyModuleEmitTests
{
    [Fact]
    public void TypeOnlyReexportsEmitEmptyModuleMarkerAndKeepRuntimeReexports()
    {
        using var project = TemporaryProject.Create(
            NonVerbatimEsmConfig,
            ("src/types.ts", "export type Foo = string;\nexport interface Bar { x: number }\n"),
            ("src/values.ts", "export type Foo = string;\nexport const value = 1;\nexport function fn() { return value; }\n"),
            ("src/index.ts", "export { Foo, Bar } from './types';\nexport { value, Foo as ValueType } from './values';\n"),
            ("src/path-index.ts", "/** Re-export public API */\n\nexport { Foo } from './types';\n"),
            ("src/log.ts", "import { Foo } from './types';\nconsole.log(1);\n"),
            ("src/mixed-import.ts", "import { Foo, value } from './values';\ndeclare let x: Foo;\nconsole.log(value, x);\n"),
            ("src/local-type-export.ts", "type Local = number;\nexport { Local };\nconsole.log(1);\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal("export {};\n", Emit(project, "types"));
        Assert.Equal("export { value } from './values';\n", Emit(project, "index"));
        Assert.Equal("/** Re-export public API */\nexport {};\n", Emit(project, "path-index"));
        Assert.Equal("console.log(1);\nexport {};\n", Emit(project, "log"));
        Assert.Equal("import { value } from './values';\nconsole.log(value, x);\n", Emit(project, "mixed-import"));
        Assert.Equal("console.log(1);\nexport {};\n", Emit(project, "local-type-export"));
    }

    [Fact]
    public void VerbatimModuleSyntaxPreservesTypeOnlySideEffectImportsAndValueImports()
    {
        using var project = TemporaryProject.Create(
            VerbatimEsmConfig,
            ("src/types.ts", "export type Foo = string;\nexport const value = 1;\n"),
            ("src/type-only-import.ts", "import {type Foo} from './types.js';\ndeclare let x: Foo;\nconsole.log(x);\n"),
            ("src/type-statement.ts", "import type {Foo} from './types.js';\nconsole.log(1);\n"),
            ("src/mixed.ts", "import {type Foo, value} from './types.js';\nconsole.log(value);\n"),
            ("src/value-reexport.ts", "export {value} from './types.js';\nexport {type Foo} from './types.js';\n"),
            ("src/verbatim-unused.ts", "import {value} from './types.js';\nconsole.log(1);\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal("import {} from './types.js';\nconsole.log(x);\n", Emit(project, "type-only-import"));
        Assert.Equal("console.log(1);\nexport {};\n", Emit(project, "type-statement"));
        Assert.Equal("import { value } from './types.js';\nconsole.log(value);\n", Emit(project, "mixed"));
        Assert.Equal(
            "export { value } from './types.js';\nexport {} from './types.js';\n",
            Emit(project, "value-reexport"));
        Assert.Equal("import { value } from './types.js';\nconsole.log(1);\n", Emit(project, "verbatim-unused"));
    }

    [Fact]
    public void OrdinaryValueImportsAndExportsAreNotElided()
    {
        using var project = TemporaryProject.Create(
            NonVerbatimEsmConfig,
            ("src/values.ts", "export const value = 1;\nexport function fn() { return value; }\n"),
            ("src/index.ts",
                "import { value, fn } from './values';\n" +
                "export const answer = fn() + value;\n" +
                "export { value };\n" +
                "export { fn as run } from './values';\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(
            "import { value, fn } from './values';\n" +
            "export const answer = fn() + value;\n" +
            "export { value };\n" +
            "export { fn as run } from './values';\n",
            Emit(project, "index"));
    }

    private const string NonVerbatimEsmConfig = """
        {
          "compilerOptions": {
            "target": "es2018",
            "module": "esnext",
            "moduleResolution": "bundler",
            "strict": true,
            "skipLibCheck": true,
            "types": [],
            "rootDir": "src",
            "outDir": "out"
          },
          "include": ["src/**/*.ts"]
        }
        """;

    private const string VerbatimEsmConfig = """
        {
          "compilerOptions": {
            "target": "esnext",
            "module": "esnext",
            "moduleResolution": "bundler",
            "verbatimModuleSyntax": true,
            "strict": true,
            "skipLibCheck": true,
            "types": [],
            "rootDir": "src",
            "outDir": "out"
          },
          "include": ["src/**/*.ts"]
        }
        """;

    private static string Emit(TemporaryProject project, string fileName) =>
        File.ReadAllText(Path.Combine(project.Directory, "out", fileName + ".js"));

    private static string FormatDiagnostics(CompilationResult result) =>
        string.Join(Environment.NewLine, result.Diagnostics.Select(static diagnostic => diagnostic.Message));

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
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

        public void Dispose()
        {
            try
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}

