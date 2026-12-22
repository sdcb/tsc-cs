using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class PackageModuleResolverTests
{
    [Fact]
    public void ResolvesTypesEntryFromAncestorNodeModules()
    {
        using var tree = new TemporaryTree();
        var importer = tree.Write("src/nested/index.ts", "export {};");
        tree.Write("node_modules/pkg/package.json", "{\"name\":\"pkg\",\"types\":\"types/index.d.ts\"}");
        var declaration = tree.Write("node_modules/pkg/types/index.d.ts", "export declare const value: number;");

        var resolved = ModuleResolver.Default.Resolve(importer, "pkg");

        Assert.NotNull(resolved);
        Assert.Equal(Path.GetFullPath(declaration), resolved.FilePath);
        Assert.True(resolved.IsDeclarationFile);
        Assert.False(resolved.MappedFromJavaScript);
    }

    [Fact]
    public void PrefersTypesConditionInExportsForScopedPackage()
    {
        using var tree = new TemporaryTree();
        var importer = tree.Write("src/index.ts", "export {};");
        tree.Write(
            "node_modules/@scope/pkg/package.json",
            "{\"name\":\"@scope/pkg\",\"exports\":{\".\":{\"import\":\"./lib/index.js\",\"types\":\"./lib/index.d.ts\"}}}");
        var declaration = tree.Write("node_modules/@scope/pkg/lib/index.d.ts", "export declare const x: string;");

        var resolved = ModuleResolver.Default.Resolve(importer, "@scope/pkg");

        Assert.NotNull(resolved);
        Assert.Equal(Path.GetFullPath(declaration), resolved.FilePath);
    }

    [Fact]
    public void ResolvesSubpathAndMapsJavaScriptMainToTypeScript()
    {
        using var tree = new TemporaryTree();
        var importer = tree.Write("src/index.ts", "export {};");
        tree.Write("node_modules/pkg/package.json", "{\"name\":\"pkg\",\"main\":\"./dist/index.js\"}");
        var mainSource = tree.Write("node_modules/pkg/dist/index.ts", "export const root = 1;");
        var subpathSource = tree.Write("node_modules/pkg/sub/feature.ts", "export const feature = 1;");

        var main = ModuleResolver.Default.Resolve(importer, "pkg");
        var subpath = ModuleResolver.Default.Resolve(importer, "pkg/sub/feature");

        Assert.NotNull(main);
        Assert.Equal(Path.GetFullPath(mainSource), main.FilePath);
        Assert.True(main.MappedFromJavaScript);
        Assert.NotNull(subpath);
        Assert.Equal(Path.GetFullPath(subpathSource), subpath.FilePath);
    }

    [Fact]
    public void KeepsRelativeResolutionAndRejectsParentTraversalInPackageSpecifiers()
    {
        using var tree = new TemporaryTree();
        var importer = tree.Write("src/nested/index.ts", "export {};");
        var sibling = tree.Write("src/value.ts", "export const value = 1;");

        var relative = ModuleResolver.Default.Resolve(importer, "../value");
        var traversal = ModuleResolver.Default.Resolve(importer, "pkg/../secret");

        Assert.NotNull(relative);
        Assert.Equal(Path.GetFullPath(sibling), relative.FilePath);
        Assert.Null(traversal);
    }

    [Fact]
    public void CompilerLinksTypesFromBareNodeModulesPackage()
    {
        using var tree = new TemporaryTree();
        tree.Write("tsconfig.json", "{\"compilerOptions\":{\"strict\":true,\"noEmit\":true},\"files\":[\"src/index.ts\"]}");
        tree.Write("src/index.ts", "import { value } from 'pkg';\nexport const result: number = value;\n");
        tree.Write("node_modules/pkg/package.json", "{\"name\":\"pkg\",\"types\":\"index.d.ts\"}");
        tree.Write("node_modules/pkg/index.d.ts", "export declare const value: number;\n");

        var result = Compiler.CompileProject(ProjectLoader.Load(tree.Root));

        Assert.False(result.HasErrors);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void CompilerResolvesTsconfigPathAliasesBeforePackages()
    {
        using var tree = new TemporaryTree();
        tree.Write(
            "tsconfig.json",
            "{\"compilerOptions\":{\"strict\":true,\"noEmit\":true,\"baseUrl\":\".\",\"paths\":{\"@/*\":[\"missing/*\",\"src/*\"]}},\"files\":[\"src/index.ts\"]}");
        tree.Write("src/index.ts", "import { value } from '@/value';\nexport const result: number = value;\n");
        tree.Write("src/value.ts", "export const value: number = 7;\n");

        var project = ProjectLoader.Load(tree.Root);
        var result = Compiler.CompileProject(project);

        Assert.NotEmpty(project.Options.Paths);
        Assert.False(result.HasErrors);
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void CompilerResolvesPackageJsonImportsSubpaths()
    {
        using var tree = new TemporaryTree();
        tree.Write("tsconfig.json", "{\"compilerOptions\":{\"strict\":true,\"noEmit\":true},\"files\":[\"src/index.ts\"]}");
        tree.Write("package.json", "{\"name\":\"app\",\"imports\":{\"#internal/*\":{\"types\":\"./src/internal/*.ts\",\"default\":\"./dist/*.js\"}}}");
        tree.Write("src/index.ts", "import { secret } from '#internal/value';\nexport const result: number = secret;\n");
        tree.Write("src/internal/value.ts", "export const secret: number = 9;\n");

        var result = Compiler.CompileProject(ProjectLoader.Load(tree.Root));

        Assert.False(result.HasErrors);
        Assert.Empty(result.Diagnostics);
    }

    private sealed class TemporaryTree : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "typescriptcs-package-tests", Guid.NewGuid().ToString("N"));

        public TemporaryTree()
        {
            Directory.CreateDirectory(_root);
        }

        public string Root => _root;

        public string Write(string relativePath, string content)
        {
            var path = Path.Combine(_root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            return path;
        }

        public void Dispose()
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
