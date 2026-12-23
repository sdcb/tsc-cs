using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Project;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class DeclarationComputedProbeTests
{
    [Fact]
    public void DefaultExportExpansionKeepsReferencedClassesAndAvoidsNameCollisions()
    {
        Assert.Equal(
            "declare class A {\n}\ndeclare const _default: A;\nexport default _default;\n",
            EmitDeclaration("class A {}\nexport default new A();\n"));
        Assert.Equal(
            "declare var _default: number;\nexport { _default as d };\ndeclare const _default_1: number;\nexport default _default_1;\n",
            EmitDeclaration("var _default = 1;\nexport { _default as d };\nexport default 1 + 2;\n"));
    }

    [Fact]
    public void ExpandsExternalMappedIntersectionForDefaultPropertyExport()
    {
        using var project = TemporaryProject.Create(
            """
            { "compilerOptions": { "target": "es2015", "module": "commonjs", "declaration": true },
              "files": ["locale.d.ts", "instance.d.ts", "app.ts"] }
            """,
            ("locale.d.ts", "export type Locale = { weekdays: string };\nexport type CustomLocale = { weekdays: string };\nexport type key = \"ar\" | \"bg\";\n"),
            ("instance.d.ts", "import { Locale, CustomLocale, key as LocaleKey } from \"./locale\";\nexport interface FlatpickrFn { l10ns: { [k in LocaleKey]?: CustomLocale } & { default: Locale }; }\n"),
            ("app.ts", "import { FlatpickrFn } from \"./instance\";\nconst fp = { l10ns: {} } as FlatpickrFn;\nexport default fp.l10ns;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Empty(result.Diagnostics);
        Assert.Equal(
            "declare const _default: {\n" +
            "    ar?: import(\"./locale\").CustomLocale | undefined;\n" +
            "    bg?: import(\"./locale\").CustomLocale | undefined;\n" +
            "} & {\n" +
            "    default: import(\"./locale\").Locale;\n" +
            "};\n" +
            "export default _default;\n",
            File.ReadAllText(Path.Combine(project.Directory, "app.d.ts")));
    }

    [Fact]
    public void PreservesUntypedAmbientImportAndAnyComputedMethodShape()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2015",
                "module": "commonjs",
                "declaration": true
              },
              "files": ["ambient.d.ts", "main.ts"]
            }
            """,
            ("ambient.d.ts", "declare module \"abcdefgh\";\n"),
            ("main.ts", "import Test from \"abcdefgh\";\n\nexport class C {\n    [Test.someKey]() {};\n}\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Empty(result.Diagnostics);
        Assert.Equal(
            "import Test from \"abcdefgh\";\n" +
            "export declare class C {\n" +
            "    [Test.someKey]: () => void;\n" +
            "}\n",
            File.ReadAllText(Path.Combine(project.Directory, "main.d.ts")));
        Assert.Equal(
            "\"use strict\";\n" +
            "var __importDefault = (this && this.__importDefault) || function (mod) {\n" +
            "    return (mod && mod.__esModule) ? mod : { \"default\": mod };\n" +
            "};\n" +
            "Object.defineProperty(exports, \"__esModule\", { value: true });\n" +
            "exports.C = void 0;\n" +
            "const abcdefgh_1 = __importDefault(require(\"abcdefgh\"));\n" +
            "class C {\n" +
            "    [abcdefgh_1.default.someKey]() { }\n" +
            "    ;\n" +
            "}\n" +
            "exports.C = C;\n",
            File.ReadAllText(Path.Combine(project.Directory, "main.js")));
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory) => Directory = directory;

        public string Directory { get; }

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-declared-computed", Guid.NewGuid().ToString("N"));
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

    private static string EmitDeclaration(string source)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new DeclarationEmitter().Emit(file);
    }
}
