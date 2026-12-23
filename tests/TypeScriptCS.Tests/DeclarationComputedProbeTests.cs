using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class DeclarationComputedProbeTests
{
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
}
