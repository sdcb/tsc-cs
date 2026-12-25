using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class VscodeInstantiationCycleRegressionTests
{
    [Fact]
    public void StaticInitializerCallingEarlierStaticMethodDoesNotReenterMemberResolution()
    {
        const string source = """
            class AsyncIterableObject<T> {
              static fromArray<T>(items: T[]): AsyncIterableObject<T> {
                return new AsyncIterableObject<T>();
              }

              static EMPTY = AsyncIterableObject.fromArray<any>([]);
            }

            const empty: AsyncIterableObject<any> = AsyncIterableObject.EMPTY;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2024"));
    }

    [Fact]
    public void StaticInitializerCanResolveForwardMemberThroughDeferredLookup()
    {
        const string source = """
            class Lazy<T> {
              constructor(readonly executor: () => T) {}
              get value(): T { return this.executor(); }
            }

            class Forward {
              static first = new Lazy<number>(() => Forward.second.value);
              static second = new Lazy<number>(() => 1);
            }

            const first: number = Forward.first.value;
            const second: number = Forward.second.value;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2024"));
    }

    [Fact]
    public void CrossModuleStaticInitializerResolvesMembersWhileOwnerModuleIsUnchecked()
    {
        var diagnostics = CompileProject(
            ("dep.ts", """
                class Lazy<T> {
                  constructor(readonly executor: () => T) {}
                  get value(): T { return this.executor(); }
                }

                export class Imported {
                  static make<T>(value: T): Imported { return new Imported(); }
                  static first = new Lazy<Imported>(() => Imported.second);
                  static second = Imported.make(1);
                }
                """),
            ("index.ts", """
                import { Imported } from './dep';

                const value: Imported = Imported.first.value;
                void value;
                """));

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void DirectSelfReferenceTerminatesAndKeepsUseBeforeInitializationDiagnostic()
    {
        const string source = """
            class Recursive {
              static self = Recursive.self;
            }

            const value = Recursive.self;
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source, target: "es2024");
        Assert.Equal([7022, 2729], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void RecursiveAliasedIntersectionRelationTerminatesCoinductively()
    {
        const string source = """
            type First = A & B;
            type Second = A & B;

            interface A {
              next: First;
            }

            interface B {
              next: Second;
            }

            interface Target {
              next: Target;
            }

            declare const source: First;
            const target: Target = source;
            void target;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2024"));
    }

    private static TypeScriptCS.Diagnostics.Diagnostic[] CompileProject(params (string Path, string Content)[] files)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2024",
            ["module"] = "esnext",
            ["moduleResolution"] = "bundler",
            ["strict"] = true,
            ["noEmit"] = true,
            ["skipLibCheck"] = true,
        };
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = files.Select(static file => file.Path).ToArray(),
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-vscode-static-cycle",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var (relativePath, content) in files)
            {
                File.WriteAllText(Path.Combine(directory, relativePath), content);
            }

            return Compiler.CompileProject(ProjectLoader.Load(directory), emit: false)
                .Diagnostics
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

