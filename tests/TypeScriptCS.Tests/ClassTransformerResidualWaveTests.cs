using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ClassTransformerResidualWaveTests
{
    [Fact]
    public void ClassMethodOverloadsExcludeImplementationAndRespectArrayConstraint()
    {
        const string source = """
            type Ctor<T> = { new (...args: any[]): T };
            class C {
              m<T extends Record<string, any>, V extends Array<any>>(cls: Ctor<T>, plain: V): T[];
              m<T extends Record<string, any>, V>(cls: Ctor<T>, plain: V): T;
              m<T extends Record<string, any>, V>(cls: Ctor<T>, plain: V | V[]): T | T[] { return null as any; }
            }
            declare const c: C;
            function scalar<T>(cls: Ctor<T>, x: T): T { return c.m(cls, x); }
            function array<T>(cls: Ctor<T>, x: any[]): T[] { return c.m(cls, x); }
            function wrongScalar<T>(cls: Ctor<T>, x: T): number { return c.m(cls, x); }
            function wrongArray<T>(cls: Ctor<T>, x: any[]): number { return c.m(cls, x); }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal("Type 'T' is not assignable to type 'number'.", diagnostics[0].Message);
        Assert.Equal("Type 'T[]' is not assignable to type 'number'.", diagnostics[1].Message);
    }

    [Fact]
    public void ClassMethodOverloadsPreserveOuterTypeParameterUnion()
    {
        const string source = """
            class C {
              m<T>(object: T, fromObject: T): T;
              m<T>(object: T, fromObjects: T[]): T[];
              m<T>(object: T, fromObject: T | T[]): T | T[] { return null as any; }
            }
            declare const c: C;
            function f<T>(object: T, fromObject: T | T[]): T | T[] {
              return c.m(object, fromObject);
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ClassMethodOverloadsScoreObjectLiteralProviderShapes()
    {
        const string source = """
            interface ValueProvider<T> { useValue: T }
            interface TokenProvider<T> { useToken: any }
            interface ClassProvider<T> { useClass: new (...args: any[]) => T }
            class C {
              register<T>(token: any, provider: ValueProvider<T>): void;
              register<T>(token: any, provider: TokenProvider<T>): void;
              register<T>(token: any, provider: ClassProvider<T>): void;
              register<T>(token: any, provider: any, options?: any): void {}
            }
            declare const c: C;
            function f<T>(token: any, to: any, ctor: new () => T) {
              c.register(token, { useToken: to });
              c.register(token, { useClass: ctor });
              c.register(token, { useValue: to });
            }
            function bad<T>(token: any, to: any) {
              c.register(token, { useUnknown: to });
            }
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2769, diagnostic.Code);
    }

    [Fact]
    public void ContextualReturnUsesForwardedTypeParameterForOverloadedClassMethod()
    {
        const string source = """
            type Ctor<T> = { new (...args: any[]): T };
            interface Opt { x: number }
            class C {
              m<T extends Record<string, any>, P>(object: T, plainObject: P, options?: Opt): T;
              m<T extends Record<string, any>, P>(object: T, plainObjects: P[], options?: Opt): T[];
              m<T extends Record<string, any>, P>(object: T, plainObject: P | P[], options?: Opt): T | T[] { return null as any; }
            }
            declare const c: C;
            function ok<T extends Record<string, any>>(object: T, plainObject: Record<string, any>): T {
              return c.m(object, plainObject);
            }
            function bad<T extends Record<string, any>>(object: T, plainObject: Record<string, any>): number {
              return c.m(object, plainObject);
            }
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("not assignable to type 'number'.", diagnostic.Message);
    }

    [Fact]
    public void ExplicitlyTypedVariableKeepsDeclaredTypeAfterAnyInitializer()
    {
        const string source = """
            function generic<T>(json: string): void {
              const value: T = JSON.parse(json);
              const bad: number = value;
            }
            function concrete(): void {
              const value: string = JSON.parse("x");
              const bad: number = value;
            }
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal("Type 'T' is not assignable to type 'number'.", diagnostics[0].Message);
        Assert.Equal("Type 'string' is not assignable to type 'number'.", diagnostics[1].Message);
    }

    [Fact]
    public void TypeofIntrinsicFunctionNarrowsUnionBranches()
    {
        const string source = """
            interface Metadata {
              options?: {
                discriminator?: { property?: string; subTypes?: unknown[] };
              };
            }
            function inspect(targetType: Function | Metadata) {
              if (
                typeof targetType !== "function" &&
                targetType &&
                targetType.options &&
                targetType.options.discriminator &&
                targetType.options.discriminator.property &&
                targetType.options.discriminator.subTypes
              ) {
                return targetType.options;
              }
              if (typeof targetType === "function") {
                targetType.apply(null, []);
              }
              return targetType;
            }
            function byObject(value: Function | { a: number }) {
              if (typeof value === "object") return value.a;
              return (value as Function).length;
            }
            function byNotObject(value: Function | { a: number }) {
              if (typeof value !== "object") return (value as Function).length;
              return value.a;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void TypeofIntrinsicFunctionStillRejectsNonFunctionProperties()
    {
        const string source = """
            interface Metadata { options: { x: number } }
            function f(targetType: Function | Metadata) {
              if (typeof targetType === "function") {
                return targetType.options;
              }
              return targetType.options;
            }
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2339, diagnostic.Code);
        Assert.Equal("Property 'options' does not exist on type 'Function'.", diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2018",
                ["strict"] = false,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });

        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-class-transformer-residual-wave",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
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
