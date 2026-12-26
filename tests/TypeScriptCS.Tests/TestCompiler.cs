using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

/// <summary>
/// Shared single-file compilation helper for semantic regression tests.
/// Tests that need emit, multiple files, or custom configuration keep their own project fixture;
/// this helper centralizes the common check-only convention and exact diagnostic ordering.
/// </summary>
internal static class TestCompiler
{
    internal static IReadOnlyList<Diagnostic> CompileDiagnostics(
        string source,
        string target = "es2022",
        bool? strict = true,
        bool noErrorTruncation = false,
        bool sortByFile = true,
        string? module = null,
        bool experimentalDecorators = false,
        bool exactOptionalPropertyTypes = false,
        bool? allowUnusedLabels = null,
        bool? allowUnreachableCode = null,
        bool? noImplicitReturns = null,
        bool? noImplicitAny = null,
        bool? noUncheckedIndexedAccess = null)
    {
        var result = CompileSingleFile(
            source,
            target,
            strict,
            noErrorTruncation,
            module,
            experimentalDecorators,
            exactOptionalPropertyTypes,
            allowUnusedLabels,
            allowUnreachableCode,
            noImplicitReturns,
            noImplicitAny,
            noUncheckedIndexedAccess);
        var diagnostics = sortByFile
            ? result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
            : result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code);
        return diagnostics.ToArray();
    }

    internal static (int Line, int Column, int Code, string Message)[] CompileDiagnosticsWithPositions(
        string source,
        string target = "es2022",
        bool? strict = true,
        bool noErrorTruncation = false,
        bool sortByFile = true,
        string? module = null,
        bool experimentalDecorators = false,
        bool exactOptionalPropertyTypes = false,
        bool? allowUnusedLabels = null,
        bool? allowUnreachableCode = null,
        bool? noImplicitReturns = null,
        bool? noImplicitAny = null,
        bool? noUncheckedIndexedAccess = null)
    {
        var result = CompileSingleFile(
            source,
            target,
            strict,
            noErrorTruncation,
            module,
            experimentalDecorators,
            exactOptionalPropertyTypes,
            allowUnusedLabels,
            allowUnreachableCode,
            noImplicitReturns,
            noImplicitAny,
            noUncheckedIndexedAccess);
        var diagnostics = sortByFile
            ? result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
            : result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code);
        return diagnostics
            .Select(diagnostic =>
            {
                var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
            })
            .ToArray();
    }

    internal static (int Line, int Code, string Message)[] CompileDiagnosticsWithLineCode(
        string source,
        string target = "es2022",
        bool? strict = true,
        bool noErrorTruncation = false,
        string? module = null)
    {
        var result = CompileSingleFile(source, target, strict, noErrorTruncation, module);
        return result.Diagnostics
            .OrderBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .Select(diagnostic =>
            {
                var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                return (file.Source.GetLinePosition(diagnostic.Span.Start).Line + 1, diagnostic.Code, diagnostic.Message);
            })
            .ToArray();
    }

    private static CompilationResult CompileSingleFile(
        string source,
        string target,
        bool? strict,
        bool noErrorTruncation,
        string? module,
        bool experimentalDecorators = false,
        bool exactOptionalPropertyTypes = false,
        bool? allowUnusedLabels = null,
        bool? allowUnreachableCode = null,
        bool? noImplicitReturns = null,
        bool? noImplicitAny = null,
        bool? noUncheckedIndexedAccess = null)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = target,
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (strict.HasValue)
        {
            compilerOptions["strict"] = strict.Value;
        }

        if (noErrorTruncation)
        {
            compilerOptions["noErrorTruncation"] = true;
        }

        if (module is not null)
        {
            compilerOptions["module"] = module;
        }

        if (experimentalDecorators)
        {
            compilerOptions["experimentalDecorators"] = true;
        }

        if (exactOptionalPropertyTypes)
        {
            compilerOptions["exactOptionalPropertyTypes"] = true;
        }

        if (allowUnusedLabels.HasValue)
        {
            compilerOptions["allowUnusedLabels"] = allowUnusedLabels.Value;
        }

        if (allowUnreachableCode.HasValue)
        {
            compilerOptions["allowUnreachableCode"] = allowUnreachableCode.Value;
        }

        if (noImplicitReturns.HasValue)
        {
            compilerOptions["noImplicitReturns"] = noImplicitReturns.Value;
        }

        if (noImplicitAny.HasValue)
        {
            compilerOptions["noImplicitAny"] = noImplicitAny.Value;
        }

        if (noUncheckedIndexedAccess.HasValue)
        {
            compilerOptions["noUncheckedIndexedAccess"] = noUncheckedIndexedAccess.Value;
        }

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            return Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
