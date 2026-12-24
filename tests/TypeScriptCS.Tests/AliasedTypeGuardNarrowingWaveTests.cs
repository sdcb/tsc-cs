using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class AliasedTypeGuardNarrowingWaveTests
{
    [Fact]
    public void NarrowsThroughAliasedTypeGuardCalls()
    {
        var diagnostics = CompileCheck("""
            declare function isString(value: unknown): value is string;
            declare function isNumber(value: unknown): value is number;

            export function inspect(value: string | number, enabled: boolean) {
                const stringAlias = isString(value);
                if (stringAlias) {
                    value.toUpperCase();
                } else {
                    value.toFixed();
                }

                const combined = enabled && isNumber(value);
                if (combined) {
                    return value.toFixed();
                }

                const notString = !isString(value);
                if (notString) {
                    return value.toFixed();
                }

                return value.toUpperCase();
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void DoesNotTreatOrdinaryBooleanAliasAsTypeGuard()
    {
        var diagnostics = CompileCheck("""
            declare function check(value: unknown): boolean;
            export function inspect(value: string | number, enabled: boolean) {
                const alias = enabled && check(value);
                if (alias) {
                    value.toUpperCase();
                }
            }
            """);

        Assert.Contains(diagnostics, static diagnostic => diagnostic.Code == 2339);
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2020",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-aliased-type-guard", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
