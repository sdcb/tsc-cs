using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class AssertThisNarrowingRegressionTests
{
    [Fact]
    public void AssertsThisNarrowsOptionalPropertyAfterCall()
    {
        Assert.Empty(CompileCheck("""
            interface ActiveDelegate { provider: Promise<number>; }
            class Delegate {
              provider?: Promise<number>;

              private assertProvider(): asserts this is ActiveDelegate {
                if (!this.provider) {
                  throw new Error('missing');
                }
              }

              async get(): Promise<number> {
                this.assertProvider();
                const provider = await this.provider;
                return provider.valueOf();
              }
            }
            """));
    }

    [Fact]
    public void AssertsThisNarrowsWiderDerivedThisAndPreservesBranchSemantics()
    {
        var diagnostics = CompileCheck("""
            interface ActiveDelegate { provider: Promise<number>; }
            class BaseDelegate {
              provider?: Promise<number>;

              protected assertProvider(): asserts this is ActiveDelegate {
                if (!this.provider) {
                  throw new Error('missing');
                }
              }
            }

            class DerivedDelegate extends BaseDelegate {
              readonly label = 'derived';

              async narrowed(): Promise<number> {
                this.assertProvider();
                const provider = await this.provider;
                return provider.valueOf();
              }

              async onlyThenBranch(flag: boolean): Promise<number> {
                if (flag) {
                  this.assertProvider();
                  const provider = this.provider;
                  return provider.then(Math.abs);
                }
                return this.provider.then(Math.abs);
              }

              async throwOtherBranch(flag: boolean): Promise<number> {
                if (flag) {
                  this.assertProvider();
                } else {
                  throw new Error('not ready');
                }
                return (await this.provider).valueOf();
              }
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((27, 18048, "'provider' is possibly 'undefined'."),
            (diagnostic.Line, diagnostic.Code, diagnostic.Message));
    }

    [Fact]
    public void AssertsThisWithoutAssertedTypeOnlyNarrowsTruthiness()
    {
        var diagnostics = CompileCheck("""
            class Delegate {
              provider?: Promise<number>;

              private assertSelf(): asserts this {
                if (!this) {
                  throw new Error('missing self');
                }
              }

              readReady(): Promise<number> {
                this.assertSelf();
                return this.provider!.then(Math.abs);
              }

              readOptional(): Promise<number> {
                this.assertSelf();
                return this.provider.then(Math.abs);
              }
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((17, 18048), (diagnostic.Line, diagnostic.Code));
    }

    [Fact]
    public void ThisTypePredicateInConditionNarrowsReceiver()
    {
        var diagnostics = CompileCheck("""
            interface ActiveDelegate { provider: Promise<number>; }
            class Delegate {
              provider?: Promise<number>;

              private isActive(): this is ActiveDelegate {
                return !!this.provider;
              }

              async get(): Promise<number> {
                if (this.isActive()) {
                  const provider = await this.provider;
                  return provider.valueOf();
                } else {
                  return this.provider.then(Math.abs);
                }
              }
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((14, 18048), (diagnostic.Line, diagnostic.Code));
    }

    [Fact]
    public void AssertsThisPropertyNarrowingIsInvalidatedByAssignment()
    {
        var diagnostics = CompileCheck("""
            interface ActiveDelegate { provider: Promise<number>; }
            class Delegate {
              provider?: Promise<number>;

              private assertProvider(): asserts this is ActiveDelegate {
                if (!this.provider) {
                  throw new Error('missing');
                }
              }

              reset(): Promise<number> {
                this.assertProvider();
                this.provider = undefined;
                return this.provider.then(Math.abs);
              }
            }
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(18048, diagnostic.Code);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "esnext",
                ["module"] = "esnext",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        using var project = TemporaryProject.Create(config, ("index.ts", source));
        var result = Compiler.CompileProject(ProjectLoader.Load(project.Directory), emit: false);
        return result.Diagnostics
            .OrderBy(static diagnostic => diagnostic.Span.Start)
            .ThenBy(static diagnostic => diagnostic.Code)
            .Select(diagnostic =>
            {
                var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
            })
            .ToArray();
    }

    private sealed class TemporaryProject(string directory) : IDisposable
    {
        public string Directory { get; } = directory;

        public static TemporaryProject Create(string config, params (string Path, string Content)[] files)
        {
            var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-assert-this", Guid.NewGuid().ToString("N"));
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

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
