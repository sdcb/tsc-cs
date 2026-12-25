using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ParallelModuleCheckingTests
{
    [Fact]
    public void IsolatedModulesPreserveSequentialDiagnosticsSemanticsOrderAndOutput()
    {
        const int moduleCount = 12;
        var relativeFiles = Enumerable.Range(0, moduleCount)
            .Select(static index => $"src/f{index}.ts")
            .ToArray();
        var files = new List<(string Path, string Content)>();
        for (var index = 0; index < moduleCount; index++)
        {
            var countInitializer = index is 3 or 9 ? "'wrong'" : index.ToString();
            files.Add((relativeFiles[index],
                $"export interface Item{index} {{ name: string; count: number; values: readonly number[] }}\n" +
                $"export const value{index}: Item{index} = {{ name: 'item-{index}', count: {countInitializer}, values: [1, 2, 3] }};\n" +
                (index == 5
                    ? $"export const badObject{index}: Item{index} = 5;\n"
                    : string.Empty)));
        }

        var config = CreateConfig(relativeFiles);
        using var parallelProject = TemporaryProject.Create(config, [.. files]);
        using var sequentialProject = TemporaryProject.Create(
            CreateConfig([.. relativeFiles, "src/blocker.ts"]),
            [
                .. files,
                ("src/blocker.ts", "export {};\ndeclare global { interface ParallelBlocker {} }\n"),
            ]);

        var expectedNames = relativeFiles
            .Select(static path => Path.GetFileName(path))
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();
        string? expectedSnapshot = null;
        for (var run = 0; run < 3; run++)
        {
            var parallel = Compiler.CompileProject(ProjectLoader.Load(parallelProject.Directory));
            var sequential = Compiler.CompileProject(ProjectLoader.Load(sequentialProject.Directory));

            Assert.Equal(expectedNames, parallel.Files.Select(static file => Path.GetFileName(file.Source.FilePath)));
            Assert.Equal(
                expectedNames.Append("blocker.ts").OrderBy(static name => name, StringComparer.Ordinal),
                sequential.Files.Select(static file => Path.GetFileName(file.Source.FilePath)));

            var parallelSnapshot = Snapshot(parallel);
            expectedSnapshot ??= parallelSnapshot;
            Assert.Equal(expectedSnapshot, parallelSnapshot);
            Assert.Equal(ProjectSnapshot(sequential, "blocker.ts"), parallelSnapshot);

            Assert.Empty(parallel.LoadedLibraryFiles);
            Assert.Equal(moduleCount, CompilationWorkMetrics.FromResult(parallel).Modules);
            Assert.Equal(
                CompilationWorkMetrics.FromResult(parallel).Diagnostics,
                parallel.Diagnostics.Count());
        }
    }

    [Fact]
    public void ImportedModulesStaySequentialAlongsideIsolatedParallelModules()
    {
        var files = new List<(string Path, string Content)>
        {
            ("src/f0.ts", "export interface Item0 { name: string; count: number }\nexport const value0: Item0 = { name: 'a', count: 0 };\n"),
            ("src/provider.ts", "export function make() { return 41; }\n"),
            ("src/f1.ts", "export interface Item1 { name: string; count: number }\nexport const value1: Item1 = { name: 'b', count: 1 };\n"),
            ("src/consumer.ts", "import { make } from './provider';\nexport const answer: string = make();\n"),
            ("src/f2.ts", "export interface Item2 { name: string; count: number }\nexport const value2: Item2 = { name: 'c', count: 2 };\n"),
            ("src/f3.ts", "export interface Item3 { name: string; count: number }\nexport const value3: Item3 = { name: 'd', count: 3 };\n"),
        };
        var relativeFiles = files.Select(static file => file.Path).ToArray();
        using var project = TemporaryProject.Create(CreateConfig(relativeFiles), [.. files]);

        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory));

        Assert.Equal(
            relativeFiles
                .Select(static path => Path.GetFileName(path))
                .OrderBy(static name => name, StringComparer.Ordinal),
            result.Files.Select(static file => Path.GetFileName(file.Source.FilePath)));
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("consumer.ts", Path.GetFileName(diagnostic.FilePath));
        Assert.Contains("number", diagnostic.Message);
        var expectedEmitNames = relativeFiles
            .Select(static path => Path.GetFileNameWithoutExtension(path))
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expectedEmitNames.Length * 2, result.EmittedFiles.Count);
        for (var index = 0; index < expectedEmitNames.Length; index++)
        {
            Assert.Equal($"{expectedEmitNames[index]}.js", Path.GetFileName(result.EmittedFiles[index * 2]));
            Assert.Equal($"{expectedEmitNames[index]}.d.ts", Path.GetFileName(result.EmittedFiles[index * 2 + 1]));
        }
    }

    private static string CreateConfig(IReadOnlyList<string> files) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            compilerOptions = new
            {
                target = "es2022",
                module = "esnext",
                moduleResolution = "bundler",
                lib = new[] { "es5" },
                strict = true,
                skipLibCheck = true,
                declaration = true,
                rootDir = "src",
                outDir = "out",
            },
            files,
        });

    private static string Snapshot(CompilationResult result) =>
        ProjectSnapshot(result, excludedFile: null);

    private static string ProjectSnapshot(CompilationResult result, string? excludedFile)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var file in result.Files)
        {
            var fileName = Path.GetFileName(file.Source.FilePath);
            if (fileName == excludedFile)
            {
                continue;
            }

            builder.Append("file:").Append(fileName).Append('\n');
            builder.Append("types:").AppendJoin(',', file.Semantics.Types.Keys).Append('\n');
            builder.Append("values:").AppendJoin(',', file.Semantics.Values.Keys).Append('\n');
            foreach (var diagnostic in file.Diagnostics.Diagnostics)
            {
                builder.Append(FormatDiagnostic(diagnostic)).Append('\n');
            }
        }

        foreach (var emitted in result.EmittedFiles)
        {
            var fileName = Path.GetFileName(emitted);
            if (fileName.StartsWith("blocker.", StringComparison.Ordinal))
            {
                continue;
            }

            builder.Append("emit:").Append(fileName).Append('\n')
                .Append(File.ReadAllText(emitted)).Append('\n');
        }

        return builder.ToString();
    }

    private static string FormatDiagnostic(Diagnostic diagnostic) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{Path.GetFileName(diagnostic.FilePath)}:{diagnostic.Span.Start}:{diagnostic.Span.Length}:{diagnostic.Code}:{diagnostic.Severity}:{diagnostic.Message}");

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
