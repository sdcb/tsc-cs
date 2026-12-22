using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Compilation;

public sealed class FileCompilation
{
    public required SourceText Source { get; init; }
    public required SourceFileSyntax Syntax { get; init; }
    public required SemanticModel Semantics { get; init; }
    public required DiagnosticBag Diagnostics { get; init; }
    public bool IsDeclarationFile { get; init; }
}

public sealed class CompilationResult
{
    public required CompilerProject Project { get; init; }
    public required IReadOnlyList<FileCompilation> Files { get; init; }
    public required IReadOnlyList<string> EmittedFiles { get; init; }
    public IReadOnlyList<string> LoadedLibraryFiles { get; init; } = [];

    public IEnumerable<Diagnostic> Diagnostics => Files.SelectMany(static file => file.Diagnostics.Diagnostics);

    public bool HasErrors => Files.Any(static file => file.Diagnostics.HasErrors);
}

public sealed class Compiler
{
    public static FileCompilation CompileFile(string filePath)
    {
        var source = SourceText.FromFile(filePath);
        var diagnostics = new DiagnosticBag();
        var syntax = Parser.ParseSourceFile(source, diagnostics);
        var semantics = new Checker(syntax, diagnostics).Check();
        return new FileCompilation
        {
            Source = source,
            Syntax = syntax,
            Semantics = semantics,
            Diagnostics = diagnostics,
        };
    }

    public static CompilationResult CompileProject(CompilerProject project, bool emit = true)
    {
        var libraries = new BundledLibraryLoader(project.Options);
        var graph = ModuleGraph.Build(project, new ModuleResolver(project.Options));
        var parseDiagnosticCounts = graph.Modules.ToDictionary(static module => module, static module => module.Diagnostics.Count);
        var syntaxErrorModules = graph.Modules
            .Where(module => module.Diagnostics.Diagnostics.Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
            .ToHashSet();
        graph.Context.BindModules(libraries);

        var files = new List<FileCompilation>(graph.Modules.Count);
        foreach (var module in graph.Modules)
        {
            SemanticModel semantics;
            if (syntaxErrorModules.Contains(module))
            {
                // tsgo does not run semantic checking after syntax errors; discard diagnostics
                // that binding may have added and expose the partial symbol model without checking.
                module.Diagnostics.Truncate(parseDiagnosticCounts[module]);
                semantics = new SemanticModel(module.Syntax, module.Types, module.Values, module.Diagnostics, module.Imports);
            }
            else
            {
                semantics = module.Checker.Check();
            }
            module.Diagnostics.SortAndDeduplicate();
            files.Add(new FileCompilation
            {
                Source = module.Source,
                Syntax = module.Syntax,
                Semantics = semantics,
                Diagnostics = module.Diagnostics,
                IsDeclarationFile = module.IsDeclarationFile,
            });
        }

        var hasErrors = files.Any(static file => file.Diagnostics.HasErrors);
        var emitted = new List<string>();
        if (emit && !project.Options.NoEmit && !(hasErrors && project.Options.NoEmitOnError))
        {
            EmitFiles(project, files, emitted);
        }

        return new CompilationResult
        {
            Project = project,
            Files = files,
            EmittedFiles = emitted,
            LoadedLibraryFiles = libraries.LoadedFileNames.ToArray(),
        };
    }

    private static void EmitFiles(CompilerProject project, IReadOnlyList<FileCompilation> files, List<string> emitted)
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var javaScriptOptions = CreateJavaScriptEmitOptions(project.Options);
        foreach (var file in files)
        {
            if (file.IsDeclarationFile)
            {
                continue;
            }

            var relative = GetRelativeSourcePath(project, files, file.Source.FilePath);
            var relativeOutputDirectory = Path.GetDirectoryName(relative);
            var outputDirectory = project.Options.OutDir is null
                ? Path.GetDirectoryName(file.Source.FilePath)!
                : project.Options.OutDir;
            if (project.Options.OutDir is not null && !string.IsNullOrEmpty(relativeOutputDirectory))
            {
                outputDirectory = Path.Combine(outputDirectory, relativeOutputDirectory);
            }

            Directory.CreateDirectory(outputDirectory);
            var baseName = Path.GetFileNameWithoutExtension(relative);
            var sourcePathInMap = Path.GetRelativePath(outputDirectory, file.Source.FilePath).Replace('\\', '/');
            if (!project.Options.EmitDeclarationOnly)
            {
                var generatedFileName = baseName + GetJavaScriptOutputExtension(file.Source.FilePath, project.Options);
                var javaScriptPath = Path.Combine(outputDirectory, generatedFileName);
                if (project.Options.SourceMap)
                {
                    var sourceContent = project.Options.InlineSources ? file.Source.ToString(new TextSpan(0, file.Source.Length)) : null;
                    var emitResult = new JavaScriptEmitter(javaScriptOptions).EmitWithSourceMap(
                        file.Syntax,
                        generatedFileName,
                        sourcePathInMap,
                        sourceContent,
                        project.Options.InlineSources);
                    File.WriteAllText(javaScriptPath, emitResult.JavaScript, utf8);
                    var sourceMapPath = Path.Combine(outputDirectory, emitResult.SourceMapFileName);
                    File.WriteAllText(sourceMapPath, emitResult.SourceMap, utf8);
                    emitted.Add(javaScriptPath);
                    emitted.Add(sourceMapPath);
                }
                else
                {
                    File.WriteAllText(javaScriptPath, new JavaScriptEmitter(javaScriptOptions).Emit(file.Syntax), utf8);
                    emitted.Add(javaScriptPath);
                }
            }

            if (project.Options.Declaration || project.Options.EmitDeclarationOnly)
            {
                var declarationFileName = baseName + ".d.ts";
                var declarationPath = Path.Combine(outputDirectory, declarationFileName);
                if (project.Options.DeclarationMap)
                {
                    // The pinned oracle ignores inlineSources for declaration maps
                    // (internal/compiler/emitter.go emitDeclarationFile).
                    var emitResult = new DeclarationEmitter().EmitWithSourceMap(
                        file.Syntax,
                        declarationFileName,
                        sourcePathInMap);
                    File.WriteAllText(declarationPath, emitResult.Declaration, utf8);
                    var declarationMapPath = Path.Combine(outputDirectory, emitResult.SourceMapFileName);
                    File.WriteAllText(declarationMapPath, emitResult.SourceMap, utf8);
                    emitted.Add(declarationPath);
                    emitted.Add(declarationMapPath);
                }
                else
                {
                    File.WriteAllText(declarationPath, new DeclarationEmitter().Emit(file.Syntax), utf8);
                    emitted.Add(declarationPath);
                }
            }
        }
    }

    private static JavaScriptEmitOptions CreateJavaScriptEmitOptions(CompilerOptions options) =>
        new(options.Module, options.Target)
        {
            Jsx = options.Jsx,
            JsxFactory = options.JsxFactory,
            JsxFragmentFactory = options.JsxFragmentFactory,
            JsxImportSource = options.JsxImportSource,
        };

    private static string GetJavaScriptOutputExtension(string sourceFilePath, CompilerOptions options)
    {
        if (options.HasExplicitJsx &&
            string.Equals(options.Jsx, "preserve", StringComparison.OrdinalIgnoreCase) &&
            (sourceFilePath.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase) ||
             sourceFilePath.EndsWith(".jsx", StringComparison.OrdinalIgnoreCase)))
        {
            return ".jsx";
        }

        return ".js";
    }

    private static string GetRelativeSourcePath(CompilerProject project, IReadOnlyList<FileCompilation> files, string sourcePath)
    {
        var root = project.Options.RootDir;
        if (root is null)
        {
            var sourceFiles = files.Where(static file => !file.IsDeclarationFile).Select(static file => file.Source.FilePath).ToArray();
            root = sourceFiles.Length > 0
                ? GetCommonDirectory(sourceFiles.Select(Path.GetDirectoryName)!)
                : files.Count > 0
                    ? GetCommonDirectory(files.Select(static file => Path.GetDirectoryName(file.Source.FilePath)!))
                    : project.Directory;
        }

        return Path.GetRelativePath(root, sourcePath);
    }

    private static string GetCommonDirectory(IEnumerable<string> directories)
    {
        var parts = directories.Select(static directory => directory.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)).ToArray();
        if (parts.Length == 0)
        {
            return ".";
        }

        var common = new List<string>();
        var minimumLength = parts.Min(static part => part.Length);
        for (var i = 0; i < minimumLength; i++)
        {
            var candidate = parts[0][i];
            if (parts.All(part => string.Equals(part[i], candidate, StringComparison.OrdinalIgnoreCase)))
            {
                common.Add(candidate);
            }
            else
            {
                break;
            }
        }

        var result = string.Join(Path.DirectorySeparatorChar, common);
        return result.Length == 0 ? Path.DirectorySeparatorChar.ToString() : result;
    }
}
