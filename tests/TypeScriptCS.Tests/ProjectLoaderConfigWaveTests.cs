using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ProjectLoaderConfigWaveTests
{
    [Fact]
    public void ExtendsInheritsOptionsAndResolvesRelativePathsPerLayer()
    {
        using var project = TemporaryProject.Create(
            [
                ("tsconfig.base.json", """
                    {
                      "compilerOptions": {
                        "target": "es2020",
                        "strict": true,
                        "baseUrl": ".",
                        "paths": { "@lib/*": ["lib/*"] },
                        "rootDir": ".",
                        "outDir": "${configDir}/out"
                      }
                    }
                    """),
                ("app/tsconfig.json", """
                    {
                      "extends": "../tsconfig.base.json",
                      "compilerOptions": { "strict": false, "module": "esnext" }
                    }
                    """),
                ("lib/value.ts", "export const value = 1;\n"),
                ("app/src/index.ts", "import { value } from '@lib/value';\nvoid value;\n"),
            ]);

        var loaded = ProjectLoader.Load(Path.Combine(project.Directory, "app"));

        Assert.Equal("es2020", loaded.Options.Target);
        Assert.False(loaded.Options.EffectiveStrict);
        Assert.Equal("esnext", loaded.Options.Module);
        Assert.Equal(project.Directory, loaded.Options.BaseUrl);
        Assert.Equal(project.Directory, loaded.Options.PathsBasePath);
        Assert.Equal(project.Directory, loaded.Options.RootDir);
        Assert.Equal(Path.Combine(project.Directory, "app", "out"), loaded.Options.OutDir);
        Assert.Equal([Path.Combine(project.Directory, "app", "src", "index.ts")], loaded.SourceFiles);

        var containing = loaded.SourceFiles[0];
        var resolved = new ModuleResolver(loaded.Options).Resolve(containing, "@lib/value");
        Assert.NotNull(resolved);
        Assert.Equal(Path.Combine(project.Directory, "lib", "value.ts"), resolved.FilePath);
    }

    [Fact]
    public void ExtendsRebasesInheritedIncludePatternsAgainstTheOriginatingConfig()
    {
        using var project = TemporaryProject.Create(
            [
                ("tsconfig.base.json", """
                    { "include": ["shared/**/*.ts"] }
                    """),
                ("app/tsconfig.json", """
                    { "extends": "../tsconfig.base.json" }
                    """),
                ("shared/a.ts", "export const a = 1;\n"),
                ("app/src/ignored.ts", "export const b = 2;\n"),
            ]);

        var loaded = ProjectLoader.Load(Path.Combine(project.Directory, "app"));

        Assert.Equal([Path.Combine(project.Directory, "shared", "a.ts")], loaded.SourceFiles);
    }

    [Fact]
    public void IncludeDirectoryImplicitlyRecursesAndExcludeMatchesSubtrees()
    {
        using var project = TemporaryProject.Create(
            [
                ("tsconfig.json", """
                    { "include": ["src"], "exclude": ["dist"] }
                    """),
                ("src/a.ts", "export const a = 1;\n"),
                ("src/deep/b.ts", "export const b = 2;\n"),
                ("src/dist/nested.ts", "export const nested = 3;\n"),
                ("src/node_modules/pkg/index.ts", "export const pkg = 4;\n"),
                ("src/.hidden/secret.ts", "export const secret = 5;\n"),
                ("dist/output.ts", "export const output = 6;\n"),
                ("other/outside.ts", "export const outside = 7;\n"),
            ]);

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.Equal(
            [
                Path.Combine(project.Directory, "src", "a.ts"),
                Path.Combine(project.Directory, "src", "deep", "b.ts"),
                Path.Combine(project.Directory, "src", "dist", "nested.ts"),
            ],
            loaded.SourceFiles);
    }

    [Fact]
    public void ExplicitFilesUnionWithIncludeAndEmptyFilesYieldNoSources()
    {
        using var project = TemporaryProject.Create(
            [
                ("tsconfig.json", """
                    { "files": ["one.ts"], "include": ["more"] }
                    """),
                ("one.ts", "export const one = 1;\n"),
                ("more/two.ts", "export const two = 2;\n"),
                ("empty.json", """{ "files": [] }"""),
                ("other.ts", "export const other = 3;\n"),
            ]);

        var loaded = ProjectLoader.Load(project.Directory);
        Assert.Equal(
            [
                Path.Combine(project.Directory, "more", "two.ts"),
                Path.Combine(project.Directory, "one.ts"),
            ],
            loaded.SourceFiles);

        var empty = ProjectLoader.Load(Path.Combine(project.Directory, "empty.json"));
        Assert.Empty(empty.SourceFiles);
    }

    [Fact]
    public void ExtendsArrayAppliesLaterConfigsAndOwnOptionsLast()
    {
        using var project = TemporaryProject.Create(
            [
                ("a.json", """{ "compilerOptions": { "target": "es2020", "strict": true } }"""),
                ("b.json", """{ "compilerOptions": { "target": "es2022", "strict": false } }"""),
                ("tsconfig.json", """{ "extends": ["./a.json", "./b.json"], "compilerOptions": { "module": "esnext" } }"""),
            ]);

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.Equal("es2022", loaded.Options.Target);
        Assert.False(loaded.Options.EffectiveStrict);
        Assert.Equal("esnext", loaded.Options.Module);
    }

    [Fact]
    public void CircularExtendsFailsWithConfigError()
    {
        using var project = TemporaryProject.Create(
            [
                ("a.json", """{ "extends": "./b.json" }"""),
                ("b.json", """{ "extends": "./a.json" }"""),
            ]);

        var exception = Assert.Throws<IOException>(() => ProjectLoader.Load(Path.Combine(project.Directory, "a.json")));
        Assert.Contains("Circularity detected", exception.Message);
    }

    [Fact]
    public void ConfigDirTemplateWorksInFilesAndOutDirOutsideProjectIsExcluded()
    {
        using var project = TemporaryProject.Create(
            [
                ("base.json", """
                    { "include": ["shared"] }
                    """),
                ("packages/app/tsconfig.json", """
                    {
                      "extends": "../../base.json",
                      "compilerOptions": { "outDir": "../../shared/out" },
                      "files": ["${configDir}/extra.ts"]
                    }
                    """),
                ("shared/a.ts", "export const a = 1;\n"),
                ("shared/out/generated.ts", "export const generated = 2;\n"),
                ("packages/app/extra.ts", "export const extra = 3;\n"),
            ]);

        var loaded = ProjectLoader.Load(Path.Combine(project.Directory, "packages", "app"));

        Assert.Equal(
            [
                Path.Combine(project.Directory, "packages", "app", "extra.ts"),
                Path.Combine(project.Directory, "shared", "a.ts"),
            ],
            loaded.SourceFiles);
    }

    [Fact]
    public void ExtendsResolvesPackageExportsFromNodeModules()
    {
        using var project = TemporaryProject.Create(
            [
                ("node_modules/@scope/tsconfig/package.json", """
                    { "name": "@scope/tsconfig", "exports": { ".": "./base.json" } }
                    """),
                ("node_modules/@scope/tsconfig/base.json", """
                    { "compilerOptions": { "target": "es2021", "strict": false } }
                    """),
                ("tsconfig.json", """
                    { "extends": "@scope/tsconfig", "compilerOptions": { "module": "esnext" } }
                    """),
            ]);

        var loaded = ProjectLoader.Load(project.Directory);

        Assert.Equal("es2021", loaded.Options.Target);
        Assert.False(loaded.Options.EffectiveStrict);
        Assert.Equal("esnext", loaded.Options.Module);
    }

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public static TemporaryProject Create(params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-project-loader", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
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
