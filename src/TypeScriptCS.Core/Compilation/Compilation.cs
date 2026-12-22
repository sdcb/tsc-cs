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
}

public sealed class CompilationResult
{
    public required CompilerProject Project { get; init; }
    public required IReadOnlyList<FileCompilation> Files { get; init; }
    public required IReadOnlyList<string> EmittedFiles { get; init; }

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
        var files = project.SourceFiles.Select(CompileFile).ToArray();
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
        };
    }

    private static void EmitFiles(CompilerProject project, IReadOnlyList<FileCompilation> files, List<string> emitted)
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        foreach (var file in files)
        {
            var relative = GetRelativeSourcePath(project, file.Source.FilePath);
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
            if (!project.Options.EmitDeclarationOnly)
            {
                var javaScriptPath = Path.Combine(outputDirectory, baseName + ".js");
                File.WriteAllText(javaScriptPath, new JavaScriptEmitter().Emit(file.Syntax), utf8);
                emitted.Add(javaScriptPath);
            }

            if (project.Options.Declaration || project.Options.EmitDeclarationOnly)
            {
                var declarationPath = Path.Combine(outputDirectory, baseName + ".d.ts");
                File.WriteAllText(declarationPath, new DeclarationEmitter().Emit(file.Syntax), utf8);
                emitted.Add(declarationPath);
            }
        }
    }

    private static string GetRelativeSourcePath(CompilerProject project, string sourcePath)
    {
        var root = project.Options.RootDir;
        if (root is null)
        {
            root = project.SourceFiles.Count == 0 ? project.Directory : GetCommonDirectory(project.SourceFiles.Select(Path.GetDirectoryName)!);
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
