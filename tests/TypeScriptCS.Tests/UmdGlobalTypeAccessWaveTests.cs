using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class UmdGlobalTypeAccessWaveTests
{
    [Fact]
    public void AllowsQualifiedUmdNamespaceTypesInExternalModules()
    {
        var diagnostics = CompileCheck(new Dictionary<string, string>
        {
            ["react.d.ts"] = """
                export = React;
                export as namespace React;
                declare namespace React {
                    interface MutableRefObject<T> { current: T; }
                    interface SyntheticEvent { nativeEvent: unknown; }
                    function createElement(): void;
                }
                """,
            ["other.ts"] = "export const value = 1;",
            ["index.ts"] = """
                import { value } from './other';
                export function use(ref: React.MutableRefObject<number>, event: React.SyntheticEvent) {
                    void ref.current;
                    return event.nativeEvent;
                }
                void value;
                """,
        });

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void KeepsUmdValueAccessErrorInExternalModules()
    {
        var diagnostics = CompileCheck(new Dictionary<string, string>
        {
            ["react.d.ts"] = """
                export = React;
                export as namespace React;
                declare namespace React {
                    interface Event { type: string; }
                    function createElement(): void;
                }
                """,
            ["index.ts"] = """
                export function read(event: React.Event) { return event.type; }
                React.createElement();
                """,
        });

        var diagnostic = Assert.Single(diagnostics, diagnostic => diagnostic.Code == 2686);
        Assert.Contains("React", diagnostic.Message, StringComparison.Ordinal);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(IReadOnlyDictionary<string, string> files)
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-umd-global-type", Guid.NewGuid().ToString("N"));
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
                    ["skipDefaultLibCheck"] = true,
                },
                ["files"] = files.Keys.OrderBy(static name => name, StringComparer.Ordinal).ToArray(),
            });
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                File.WriteAllText(Path.Combine(directory, relativePath), content);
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
