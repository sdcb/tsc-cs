using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class StaticThisTypeWaveTests
{
    [Fact]
    public void StaticMethodsUseStaticSideWhileInstanceAndConstructorUseInstanceType()
    {
        const string source = """
            class Counter {
              static count: number = 0;
              instanceValue: number = 1;

              static bump(): number {
                return this.count + 1;
              }

              static current(): typeof Counter {
                const same: typeof Counter = this;
                this.bump();
                return same;
              }

              constructor() {
                this.count;
              }

              read(): number {
                this.count;
                return this.instanceValue;
              }

              static badInstance(): number {
                return this.instanceValue;
              }
            }
            """;

        var diagnostics = Compile(source);
        Assert.Equal([2339, 2339, 2339], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains(diagnostics, static diagnostic =>
            diagnostic.Message == "Property 'count' does not exist on type 'Counter'.");
        Assert.Contains(diagnostics, static diagnostic =>
            diagnostic.Message == "Property 'instanceValue' does not exist on type 'typeof Counter'.");
    }

    [Fact]
    public void StaticMethodsAndBlocksSeeOwnAndInheritedStaticMembers()
    {
        const string source = """
            class Base {
              static baseValue: number = 1;
              static baseMethod(): number { return 2; }
              static get baseLabel(): string { return "base"; }
            }

            class Middle extends Base {
              static middleMethod(): boolean { return true; }
            }

            class Derived extends Middle {
              static ownMethod(): string { return "derived"; }

              static combine(): string {
                const total: number = this.baseValue + this.baseMethod();
                const ok: boolean = this.middleMethod();
                return this.ownMethod() + this.baseLabel;
              }

              static {
                this.combine();
                this.baseMethod();
              }
            }

            namespace Models {
              export class RootBase {
                static rootBaseValue: string = "root-base";
              }

              export class Root extends RootBase {
                static rootValue: string = "root";
              }

              export class Child extends Root {
                static read(): string {
                  return this.rootValue + this.rootBaseValue;
                }
              }
            }
            """;

        Assert.Empty(Compile(source));
    }

    [Fact]
    public void GenericStaticMethodsAndInheritedStaticThisStayTyped()
    {
        const string source = """
            class Box<T> {
              static label: string = "box";

              static identity<U>(value: U): U {
                return value;
              }

              static inspect<U>(value: U): U {
                const label: string = this.label;
                return this.identity<U>(value);
              }
            }

            class GenericBase<T> {
              static shared: number = 1;
            }

            class GenericDerived<T> extends GenericBase<T> {
              static keep<U>(value: U): U {
                const shared: number = this.shared;
                return value;
              }
            }
            """;

        Assert.Empty(Compile(source));
    }

    [Fact]
    public void InstanceMethodStillRejectsStaticOnlyInheritedMember()
    {
        const string source = """
            class Base {
              static inheritedStatic: number = 1;
            }

            class Derived extends Base {
              static readStatic(): number {
                return this.inheritedStatic;
              }

              readInstance(): number {
                return this.inheritedStatic;
              }
            }
            """;

        var diagnostic = Assert.Single(Compile(source));
        Assert.Equal(2339, diagnostic.Code);
        Assert.Equal(11, diagnostic.Line);
        Assert.Equal("Property 'inheritedStatic' does not exist on type 'Derived'.", diagnostic.Message);
    }

    [Fact]
    public void StaticMethodsSeeImportedBaseStaticMembersViaThis()
    {
        Assert.Empty(Compile(
            """
            import { Base } from "./base";

            export class Derived extends Base {
              static read(): string {
                return this.fromBase();
              }
            }
            """,
            ("base.ts", """
                export class Base {
                  static fromBase(): string {
                    return "base";
                  }
                }
                """)));
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(
        string source,
        params (string Path, string Content)[] additionalFiles)
    {
        var files = new (string Path, string Content)[additionalFiles.Length + 1];
        files[0] = ("index.ts", source);
        additionalFiles.CopyTo(files, 1);
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["module"] = "esnext",
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
                ["strict"] = true,
                ["types"] = Array.Empty<string>(),
            },
            ["files"] = files.Select(static file => file.Path).ToArray(),
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-static-this-wave",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            foreach (var file in files)
            {
                var path = Path.Combine(directory, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, file.Content);
            }

            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
