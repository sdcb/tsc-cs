using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class HeldoutExportEqualsMappedPropertyTests
{
    [Fact]
    public void ExposesMappedPropertiesFromExportEqualsValue()
    {
        var diagnostics = Compile("""
            import { NotFound } from './errors';
            """, """
            export = createHttpError;
            declare const createHttpError: createHttpError.NamedConstructors;
            declare namespace createHttpError {
                type NamedConstructors = { [P in 'NotFound']: unknown };
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void StillRejectsMissingMemberOnExportEqualsModule()
    {
        var diagnostics = Compile("""
            import { Missing } from './errors';
            """, """
            export = createHttpError;
            declare const createHttpError: createHttpError.NamedConstructors;
            declare namespace createHttpError {
                type NamedConstructors = { [P in 'NotFound']: unknown };
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2305, diagnostic.Code);
        Assert.Contains("has no exported member 'Missing'", diagnostic.Message);
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> Compile(
        string mainSource,
        string errorsSource)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-heldout-export-equals-mapped", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), """
                {"compilerOptions":{"target":"es2015","module":"commonjs","noEmit":true,"skipDefaultLibCheck":true},"files":["main.ts","errors.d.ts"]}
                """);
            File.WriteAllText(Path.Combine(directory, "main.ts"), mainSource);
            File.WriteAllText(Path.Combine(directory, "errors.d.ts"), errorsSource);
            var diagnostics = Compiler.CompileProject(ProjectLoader.Load(directory)).Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
            return diagnostics;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
