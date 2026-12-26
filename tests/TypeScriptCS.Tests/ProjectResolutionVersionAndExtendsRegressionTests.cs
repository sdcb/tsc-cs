using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ProjectResolutionVersionAndExtendsRegressionTests
{
    [Theory]
    [InlineData("", true)]
    [InlineData("*", true)]
    [InlineData("x", true)]
    [InlineData("7", true)]
    [InlineData("7.x", true)]
    [InlineData("7.1.x", true)]
    [InlineData("7.0.x", false)]
    [InlineData("7.1", true)]
    [InlineData("7.1.0-dev", true)]
    [InlineData("7.1.0", false)]
    [InlineData(">=7.0.0-0", true)]
    [InlineData(">=7.0.0", true)]
    [InlineData(">=7.1.0-0", true)]
    [InlineData(">=7.1.0", false)]
    [InlineData("^7.0.0", true)]
    [InlineData("^7.1.0", false)]
    [InlineData("^7.1.0-0", true)]
    [InlineData("~7.1.0-0", true)]
    [InlineData("~7.1.0", false)]
    [InlineData("~7.0", true)]
    [InlineData(">7.0.0", true)]
    [InlineData(">7.1.0", false)]
    [InlineData(">7.x", false)]
    [InlineData("<=7.1.x", true)]
    [InlineData("<=7.1.0-dev", true)]
    [InlineData("<=7.1.0-0", false)]
    [InlineData("7.0.0 - 8.0.0", true)]
    [InlineData("7.0.0 - 7.1.0", true)]
    [InlineData("7.0 - 7.1", true)]
    [InlineData("7.1.0-dev+build", true)]
    [InlineData(">=7.1.0-01", true)]
    [InlineData(">=7.1.0-0.0", true)]
    [InlineData(">=7.0.0 <8.0.0", true)]
    [InlineData(">=7.0.0\t<8.0.0", true)]
    [InlineData("7.0.0\t<8.0.0", false)]
    [InlineData("7.0.0 || 7.1.0-dev", true)]
    [InlineData(">=7.0.0 || 8.0.0", true)]
    [InlineData("7.0.0 || 8.0.0", false)]
    [InlineData("||", true)]
    [InlineData(">= 7.0.0", false)]
    [InlineData("-1", false)]
    [InlineData("-7.0.0", false)]
    [InlineData("7.-1", false)]
    [InlineData(">=not-a-version", false)]
    [InlineData(">=v7.0.0", false)]
    [InlineData(">=07.0.0", false)]
    [InlineData(">=7.0.0\0", false)]
    [InlineData(">=7.0.0\u0001", false)]
    [InlineData(">=7.0.0\t", true)]
    public void ModuleResolverSelectsTypesConditionBySemverRange(string range, bool selectsModern)
    {
        using var project = TemporaryProject.Create(
            ("src/index.ts", "export {};"),
            ("node_modules/pkg/package.json", PackageJsonWithVersionedTypes(range)),
            ("node_modules/pkg/modern.d.ts", "export declare const value: number;\n"),
            ("node_modules/pkg/legacy.d.ts", "export declare const value: string;\n"));

        var resolved = ModuleResolver.Default.Resolve(project.PathOf("src/index.ts"), "pkg");

        Assert.NotNull(resolved);
        Assert.Equal(
            project.PathOf(selectsModern ? "node_modules/pkg/modern.d.ts" : "node_modules/pkg/legacy.d.ts"),
            resolved.FilePath);
    }

    [Theory]
    [InlineData("^7.0.0", true)]
    [InlineData("7.x", true)]
    [InlineData("7.1.x", true)]
    [InlineData(">=7.0.0-0", true)]
    [InlineData("^7.1.0", false)]
    [InlineData("7.0.x", false)]
    [InlineData(">=7.1.0", false)]
    public void AutomaticTypesExportsSelectsTypesConditionBySemverRange(string range, bool selectsModern)
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", """
                {
                  "compilerOptions": {
                    "types": ["pkg"],
                    "module": "esnext",
                    "moduleResolution": "bundler",
                    "noEmit": true,
                    "strict": true
                  },
                  "files": ["main.ts"]
                }
                """),
            ("main.ts", "export const x: number = modern;\n"),
            ("node_modules/@types/pkg/package.json", PackageJsonWithVersionedTypes(range)),
            ("node_modules/@types/pkg/modern.d.ts", "declare const modern: number;\n"),
            ("node_modules/@types/pkg/legacy.d.ts", "declare const legacy: number;\n"));

        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded, emit: false);

        var expectedFile = project.PathOf(
            selectsModern
                ? "node_modules/@types/pkg/modern.d.ts"
                : "node_modules/@types/pkg/legacy.d.ts");
        Assert.Contains(expectedFile, loaded.TypeDirectiveFiles);
        Assert.Equal(selectsModern, !result.HasErrors);
        if (!selectsModern)
        {
            Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 2304);
        }
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"x\"")]
    [InlineData("null")]
    [InlineData("123")]
    [InlineData("{}")]
    public void ExtendsScalarPackageRootReportsOracleFileNotFound(string scalarPackageRoot)
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", "{\"extends\":\"badpkg\",\"files\":[\"main.ts\"]}"),
            ("main.ts", "export const x = 1;\n"),
            ("node_modules/badpkg/package.json", scalarPackageRoot));

        var loaded = ProjectLoader.Load(project.Directory);

        var diagnostic = Assert.Single(loaded.ConfigDiagnostics);
        Assert.Equal(6053, diagnostic.Code);
        Assert.Equal(project.PathOf("tsconfig.json"), diagnostic.FilePath);
        Assert.Equal(new TextSpan(11, 8), diagnostic.Span);
        Assert.Equal("File 'badpkg' not found.", diagnostic.Message);

        var result = Compiler.CompileProject(loaded, emit: false);
        var compiledDiagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(diagnostic, compiledDiagnostic);
    }

    [Fact]
    public void ExtendsMissingEntriesUseLiteralValueSpans()
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", "{\"extends\":[\"badpkg\",\"other-pkg\"],\"files\":[\"main.ts\"]}"),
            ("main.ts", "export const x = 1;\n"),
            ("node_modules/badpkg/package.json", "[]"));

        var loaded = ProjectLoader.Load(project.Directory);

        var diagnostics = loaded.ConfigDiagnostics.OrderBy(static diagnostic => diagnostic.Span.Start).ToArray();
        Assert.Equal(2, diagnostics.Length);
        Assert.Equal(6053, diagnostics[0].Code);
        Assert.Equal(project.PathOf("tsconfig.json"), diagnostics[0].FilePath);
        Assert.Equal(new TextSpan(12, 8), diagnostics[0].Span);
        Assert.Equal("File 'badpkg' not found.", diagnostics[0].Message);
        Assert.Equal(6053, diagnostics[1].Code);
        Assert.Equal(new TextSpan(21, 11), diagnostics[1].Span);
        Assert.Equal("File 'other-pkg' not found.", diagnostics[1].Message);
    }

    [Fact]
    public void ExtendsReaderAllowsDeepUnrelatedJson()
    {
        var deepValue = new string('[', 100) + "1" + new string(']', 100);
        var config = $"{{\"unrelated\":{deepValue},\"extends\":\"badpkg\",\"files\":[\"main.ts\"]}}";
        using var project = TemporaryProject.Create(
            ("tsconfig.json", config),
            ("main.ts", "export const x = 1;\n"),
            ("node_modules/badpkg/package.json", "[]"));

        var loaded = ProjectLoader.Load(project.Directory);

        var diagnostic = Assert.Single(loaded.ConfigDiagnostics);
        Assert.Equal(6053, diagnostic.Code);
        var literalStart = config.IndexOf("\"badpkg\"", StringComparison.Ordinal);
        Assert.Equal(new TextSpan(literalStart, 8), diagnostic.Span);
        Assert.Equal("File 'badpkg' not found.", diagnostic.Message);
    }

    [Fact]
    public void ExtendsMissingRelativeSpecUsesLiteralForNonJsonAndGlobalReadErrorForJson()
    {
        using var nonJsonProject = TemporaryProject.Create(
            ("tsconfig.json", "{\"extends\":\"./missing\",\"files\":[\"main.ts\"]}"),
            ("main.ts", "export const x = 1;\n"));

        var nonJsonLoaded = ProjectLoader.Load(nonJsonProject.Directory);
        var nonJsonDiagnostic = Assert.Single(nonJsonLoaded.ConfigDiagnostics);
        Assert.Equal(6053, nonJsonDiagnostic.Code);
        Assert.Equal(nonJsonProject.PathOf("tsconfig.json"), nonJsonDiagnostic.FilePath);
        Assert.Equal(new TextSpan(11, 11), nonJsonDiagnostic.Span);
        Assert.Equal("File './missing' not found.", nonJsonDiagnostic.Message);

        using var jsonProject = TemporaryProject.Create(
            ("tsconfig.json", "{\"extends\":\"./missing.json\",\"files\":[\"main.ts\"]}"),
            ("main.ts", "export const x = 1;\n"));

        var jsonLoaded = ProjectLoader.Load(jsonProject.Directory);
        var jsonDiagnostic = Assert.Single(jsonLoaded.ConfigDiagnostics);
        Assert.Equal(5083, jsonDiagnostic.Code);
        Assert.Equal(string.Empty, jsonDiagnostic.FilePath);
        Assert.Equal(default, jsonDiagnostic.Span);
        var expectedMissingPath = jsonProject.PathOf("missing.json").Replace('\\', '/');
        Assert.Equal(
            $"Cannot read file '{expectedMissingPath}'.",
            jsonDiagnostic.Message);
    }

    [Fact]
    public void ValidPackageExtendsStillAppliesCompilerOptions()
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", "{\"extends\":\"cfg\",\"files\":[\"main.ts\"]}"),
            ("main.ts", "let value: string = null;\n"),
            ("node_modules/cfg/package.json", "{\"name\":\"cfg\",\"tsconfig\":\"./base.json\"}"),
            ("node_modules/cfg/base.json", "{\"compilerOptions\":{\"strict\":true}}"));

        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded, emit: false);

        Assert.Empty(loaded.ConfigDiagnostics);
        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 2322);
    }

    [Fact]
    public void ScalarPackageWithDefaultTsconfigStillResolves()
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", "{\"extends\":\"cfg\",\"files\":[\"main.ts\"]}"),
            ("main.ts", "let value: string = null;\n"),
            ("node_modules/cfg/package.json", "[]"),
            ("node_modules/cfg/tsconfig.json", "{\"compilerOptions\":{\"strict\":true}}"));

        var loaded = ProjectLoader.Load(project.Directory);
        var result = Compiler.CompileProject(loaded, emit: false);

        Assert.Empty(loaded.ConfigDiagnostics);
        Assert.Contains(result.Diagnostics, static diagnostic => diagnostic.Code == 2322);
    }

    [Fact]
    public void MissingScalarPackageExtendsStillAllowsSemanticChecking()
    {
        using var project = TemporaryProject.Create(
            ("tsconfig.json", "{\"extends\":\"badpkg\",\"compilerOptions\":{\"noEmit\":true},\"files\":[\"main.ts\"]}"),
            ("main.ts", "const value: string = 1;\n"),
            ("node_modules/badpkg/package.json", "[]"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);

        Assert.Equal(
            [6053, 2322],
            result.Diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    private static string PackageJsonWithVersionedTypes(string range) =>
        $"{{\"name\":\"@types/pkg\",\"exports\":{{{JsonSerializer.Serialize("types@" + range)}:\"./modern.d.ts\",\"default\":\"./legacy.d.ts\"}}}}";

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public string PathOf(string relativePath) =>
            Path.GetFullPath(Path.Combine(Directory, relativePath.Replace('/', Path.DirectorySeparatorChar)));

        public static TemporaryProject Create(params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "typescriptcs-project-resolution",
                Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(directory);
            foreach (var (relativePath, content) in files)
            {
                var fullPath = Path.Combine(directory, relativePath.Replace('/', Path.DirectorySeparatorChar));
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, content);
            }

            return new TemporaryProject(directory);
        }

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
