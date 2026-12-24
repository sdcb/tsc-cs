using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class DefiniteAssignmentAndNarrowingWaveTests
{
    [Fact]
    public void KeepsConditionalAssignmentsDefiniteInReturnedClosures()
    {
        const string source = """
            function createCachingFactory<T>(factory: () => T): () => T {
              let instance: T;
              return () => {
                if (instance == undefined) {
                  instance = factory();
                }
                return instance;
              };
            }

            function createLazy<T>(make: () => T): () => T {
              let initialized = false;
              let value: T;
              return () => {
                if (!initialized) {
                  value = make();
                  initialized = true;
                }
                return value;
              };
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void StillReportsVariablesThatMayRemainUnassigned()
    {
        const string source = """
            function conditionalAssignment(flag: boolean): number {
              let value: number;
              if (flag) {
                value = 1;
              }
              return value;
            }

            function closureDoesNotAssignOuter(flag: boolean): number {
              let value: number;
              const assign = () => {
                if (flag) value = 1;
              };
              assign();
              return value;
            }

            function hoistedVarAssignment(flag: boolean): number {
              if (flag) {
                var value: number = 1;
              }
              return value;
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2454, 2454, 2454], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.All(
            diagnostics,
            static diagnostic => Assert.Equal("Variable 'value' is used before being assigned.", diagnostic.Message));
    }

    [Fact]
    public void NarrowsTruthyPropertyPathThroughOrFalseChain()
    {
        const string source = """
            class Container {
              parent?: Container;

              hasRegistration(token: string): boolean {
                return token.length > 0;
              }

              isRegistered(token: string, recursive = false): boolean {
                return (
                  this.hasRegistration(token) ||
                  (recursive &&
                    (this.parent || false) &&
                    this.parent.isRegistered(token, true))
                );
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void StillReportsPropertyAccessWhenTruthinessIsNotProven()
    {
        const string source = """
            class UnsafeContainer {
              parent?: UnsafeContainer;

              withoutGuard(token: string, recursive: boolean): boolean {
                return recursive && this.parent.isRegistered(token, true);
              }

              withTruthyFallback(token: string, recursive: boolean): boolean {
                return (
                  recursive &&
                  (this.parent || true) &&
                  this.parent.isRegistered(token, true)
                );
              }

              isRegistered(token: string, recursive: boolean): boolean {
                return token.length > 0 && recursive;
              }
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([18048, 18048], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.All(
            diagnostics,
            static diagnostic => Assert.Equal("'parent' is possibly 'undefined'.", diagnostic.Message));
    }

    [Fact]
    public void NarrowsUnionByTypeofDisjunction()
    {
        const string source = """
            type Offset = { top?: string | number; left?: string | number } | string | number;

            function assignAll(offset: string | number): void {}

            function applyOffset(offset: Offset | undefined): void {
              if (typeof offset === "number" || typeof offset === "string") {
                assignAll(offset);
              } else if (typeof offset === "object") {
                offset.top;
              }
            }

            function applyUnknown(value: unknown): void {
              if (typeof value === "number" || typeof value === "string") {
                assignAll(value);
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void StillRejectsUnionMembersNotCoveredByTypeofDisjunction()
    {
        const string source = """
            type Offset = { top?: string | number } | string | number;

            function assignAll(offset: string | number): void {}

            function rejectBoolean(offset: Offset | boolean): void {
              if (typeof offset === "number" || typeof offset === "string" || typeof offset === "boolean") {
                assignAll(offset);
              }
            }
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("boolean", diagnostic.Message);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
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
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-definite-assignment-narrowing-wave", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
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
