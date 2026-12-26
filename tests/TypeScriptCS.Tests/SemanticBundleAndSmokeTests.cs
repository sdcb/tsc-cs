using System.Security.Cryptography;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class SemanticBundleAndSmokeTests
{
    [Fact]
    public void LoadsBundledFunctionLibraryOnlyWhenGlobalValueIsReferenced()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "lib": ["webworker.importscripts"],
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/index.ts", "importScripts('https://example.test/a.js', 'b.js');\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(["lib.webworker.importscripts.d.ts"], result.LoadedLibraryFiles);
    }

    [Fact]
    public void LoadsBundledInterfaceLibraryOnlyWhenGlobalTypeIsReferenced()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "lib": ["es2023.collection"],
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/index.ts", "declare let key: WeakKeyTypes;\nkey.symbol;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(["lib.es2023.collection.d.ts"], result.LoadedLibraryFiles);
    }

    [Fact]
    public void UnknownGlobalReports2304WithoutParsingBundledLibraries()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "lib": ["webworker.importscripts"],
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/index.ts", "const value = definitelyNotDefined;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2304, diagnostic.Code);
        Assert.Contains("definitelyNotDefined", diagnostic.Message);
        Assert.Empty(result.LoadedLibraryFiles);
    }

    [Fact]
    public void LoadsBundledEs5DeclarationsForFunctionsMethodsAndUtilityTypes()
    {
        using var project = TemporaryProject.Create(
            """
            {
              "compilerOptions": {
                "target": "es2022",
                "lib": ["es5"],
                "strict": true,
                "noEmit": true,
                "skipLibCheck": true
              },
              "files": ["src/index.ts"]
            }
            """,
            ("src/index.ts",
                "const parsed: number = parseInt('12');\n" +
                "const scores: Record<string, number> = { math: 1 };\n" +
                "const maximum: number = Math.max(1, 2);\n" +
                "const score: number = scores.math;\n"));

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Equal(["lib.es5.d.ts"], result.LoadedLibraryFiles);
    }

    [Fact]
    public void SmokeBenchmarkOutputsRemainByteIdenticalAndDoNotLoadLibraries()
    {
        var repoRoot = FindRepoRoot();
        var fixtureDirectory = Path.Combine(repoRoot, "benchmarks", "fixtures", "smoke");
        var config = File.ReadAllText(Path.Combine(fixtureDirectory, "tsconfig.json"));
        var files = Directory.EnumerateFiles(Path.Combine(fixtureDirectory, "src"), "*.ts", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(path => (Path.GetRelativePath(fixtureDirectory, path), File.ReadAllText(path)))
            .ToArray();

        using var project = TemporaryProject.Create(config, files);
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.False(result.HasErrors, FormatDiagnostics(result));
        Assert.Empty(result.LoadedLibraryFiles);

        var emittedDirectory = Path.Combine(project.Directory, "out");
        var expectedHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["generic.d.ts"] = "0AEFFDC99F137947266BFB3FE7C8223E541C956A24CC0638A1CB5096EF65D5B5",
            ["generic.js"] = "8E609BB71C20B858C77F0E9F90BB1319DB8477B13F9F965F1A1E18524BF50881",
            ["huge.d.ts"] = "A706C42A2E1B73EE6D091168EA334B4B5092865829D3EBD18A0832F2F1EE0D09",
            ["huge.js"] = "940B712BF2D622EC4704E0CD33DA6DB8308CAC64BE72458EAE168363BE0A1656",
            ["index.d.ts"] = "CF7C2177DDA25EA8B0AA9232135C574B5F2DA20ECB0326C2F9391FE38BCC9132",
            ["index.js"] = "CB3DD0B4B2AEE1AAACC673FFB0476C48FF6FD89F95CB9A7966A2E586C6BA7D6C",
        };
        var emittedFiles = Directory.EnumerateFiles(emittedDirectory, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(emittedDirectory, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            expectedHashes.Keys.Order(StringComparer.Ordinal).ToArray(),
            emittedFiles);

        foreach (var (relativePath, expectedHash) in expectedHashes)
        {
            var actualHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(emittedDirectory, relativePath))));
            Assert.Equal(expectedHash, actualHash);
        }
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "benchmarks", "fixtures", "smoke", "tsconfig.json")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate the repository root from the test output directory.");
    }

    private static string FormatDiagnostics(CompilationResult result) =>
        string.Join("\n", result.Diagnostics.Select(diagnostic => $"TS{diagnostic.Code}: {diagnostic.Message} ({diagnostic.FilePath}:{diagnostic.Span.Start})"));

    private sealed class TemporaryProject : IDisposable
    {
        private TemporaryProject(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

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
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}
