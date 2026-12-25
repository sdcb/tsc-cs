using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ModuleNamespaceImplementsRegressionTests
{
    [Fact]
    public void ImportNamespaceCanBeUsedInImplementsClauseForInterfaces()
    {
        var diagnostics = CompileFiles(
            ("interfaces.ts", """
                export interface IFoo { x: number; }
                export interface Box<T> { value: T; }
                """),
            ("impl.ts", "export class Base { y = 1; }"),
            ("consumer.ts", """
                import * as interfaces from './interfaces';
                import * as impl from './impl';
                export class C implements interfaces.IFoo {
                  x = 1;
                }
                export class D extends impl.Base {}
                export class E implements interfaces.Box<string> {
                  value = "ok";
                }
                """));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void ImportNamespaceInterfaceMismatchStillReportsImplementationError()
    {
        var diagnostics = CompileFiles(
            ("interfaces.ts", "export interface IFoo { x: number; }"),
            ("consumer.ts", """
                import * as interfaces from './interfaces';
                export class C implements interfaces.IFoo {}
                """));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2420, diagnostic.Code);
        Assert.Contains("C", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("IFoo", diagnostic.Message, StringComparison.Ordinal);
    }

    private static Diagnostic[] CompileFiles(params (string Path, string Content)[] files)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-module-namespace-implements",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var config = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["compilerOptions"] = new Dictionary<string, object?>
                {
                    ["target"] = "es2020",
                    ["module"] = "esnext",
                    ["moduleResolution"] = "bundler",
                    ["strict"] = true,
                    ["noEmit"] = true,
                    ["skipLibCheck"] = true,
                },
                ["files"] = files.Select(static file => file.Path).ToArray(),
            });
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (path, content) in files)
            {
                File.WriteAllText(Path.Combine(directory, path), content);
            }

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

