using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class DeclarationExtensionMatrixRegressionTests
{
    [Fact]
    public void MjsEntryAcceptsOnlyDmtsDeclarations()
    {
        Assert.Contains(
            Compile(
                ("tsconfig.json", TypesConfig("pkg")),
                ("main.ts", "export {};\n"),
                ("node_modules/@types/pkg/package.json", PackageJson("@types/pkg", "./entry.mjs")),
                ("node_modules/@types/pkg/entry.d.ts", "declare const wrong: string;\n")).Diagnostics,
            static diagnostic => diagnostic.Code == 2688);

        Assert.False(Compile(
            ("tsconfig.json", TypesConfig("pkg")),
            ("main.ts", "export {};\n"),
            ("node_modules/@types/pkg/package.json", PackageJson("@types/pkg", "./entry.mjs")),
            ("node_modules/@types/pkg/entry.d.mts", "declare const right: string;\n")).HasErrors);
    }

    [Fact]
    public void ExtensionlessPackageEntryDoesNotProbeMtsDeclarations()
    {
        Assert.Contains(
            Compile(
                ("tsconfig.json", TypesConfig("pkg")),
                ("main.ts", "export {};\n"),
                ("node_modules/@types/pkg/package.json", PackageJson("@types/pkg", "./index")),
                ("node_modules/@types/pkg/index.mts", "export const wrong = 1;\n")).Diagnostics,
            static diagnostic => diagnostic.Code == 2688);

        Assert.False(Compile(
            ("tsconfig.json", TypesConfig("pkg")),
            ("main.ts", "export {};\n"),
            ("node_modules/@types/pkg/package.json", PackageJson("@types/pkg", "./index")),
            ("node_modules/@types/pkg/index.d.ts", "declare const right: string;\n")).HasErrors);
    }

    [Fact]
    public void TypeRootExtensionlessEntryDoesNotProbeDmtsDeclarations()
    {
        const string config = """
            {
              "compilerOptions": {
                "strict": true,
                "noEmit": true,
                "types": ["foo"],
                "typeRoots": ["types"]
              },
              "files": ["main.ts"]
            }
            """;
        Assert.Contains(
            Compile(
                ("tsconfig.json", config),
                ("main.ts", "export {};\n"),
                ("types/foo.d.mts", "declare const wrong: string;\n")).Diagnostics,
            static diagnostic => diagnostic.Code == 2688);

        Assert.False(Compile(
            ("tsconfig.json", config),
            ("main.ts", "export {};\n"),
            ("types/foo.d.ts", "declare const right: string;\n")).HasErrors);
    }

    private static string TypesConfig(string typeName) =>
        $$"""
            {
              "compilerOptions": { "strict": true, "noEmit": true, "types": ["{{typeName}}"] },
              "files": ["main.ts"]
            }
            """;

    private static string PackageJson(string name, string types) =>
        $$"""
            { "name": "{{name}}", "version": "1.0.0", "types": "{{types}}" }
            """;

    private static CompilationResult Compile(params (string Path, string Content)[] files)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-declaration-extensions",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
