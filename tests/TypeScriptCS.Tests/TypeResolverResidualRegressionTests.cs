using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class TypeResolverResidualRegressionTests
{
    [Fact]
    public void TypeQueryInferBindsWhenOuterTypeParameterHasSameName()
    {
        const string source = """
            declare function pack<T>(x: T): { value: T };
            type Unwrap<U> = typeof pack<number> extends typeof pack<infer U> ? U : false;
            type Result = Unwrap<string>;
            const wrong: boolean = null as any as Result;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((4, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Type 'number' is not assignable to type 'boolean'.", diagnostic.Message);
    }

    [Fact]
    public void TypeQueryInferWithoutOuterTypeParameterDoesNotReportMissingName()
    {
        const string source = """
            declare function pack<T>(x: T): { value: T };
            type Unwrap<T> = typeof pack<T> extends typeof pack<infer U> ? U : false;
            type Result = Unwrap<number>;
            const ok: number = null as any as Result;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void NestedTypeQueryInferInsideArrayIsCollected()
    {
        const string source = """
            declare function pack<T>(x: T): { value: T };
            type Unwrap<T> = (typeof pack<T>)[] extends (typeof pack<infer V>)[] ? V : false;
            type Result = Unwrap<number>;
            const ok: number = null as any as Result;
            const wrong: boolean = null as any as Result;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((5, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Type 'number' is not assignable to type 'boolean'.", diagnostic.Message);
    }

    [Fact]
    public void ImportTypeInferBindsWhenOuterTypeParameterHasSameName()
    {
        const string indexSource = """
            type Unwrap<U> = import("./box").Box<number> extends import("./box").Box<infer U> ? U : false;
            type Result = Unwrap<string>;
            const wrong: boolean = null as any as Result;
            """;

        var result = CompileProject(indexSource);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.EndsWith("index.ts", diagnostic.FilePath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("Type 'number' is not assignable to type 'boolean'.", diagnostic.Message);
    }

    [Fact]
    public void ImportTypeInferWithoutOuterTypeParameterDoesNotReportMissingName()
    {
        const string indexSource = """
            type Unwrap<T> = import("./box").Box<T> extends import("./box").Box<infer U> ? U : false;
            type Result = Unwrap<number>;
            const ok: number = null as any as Result;
            """;

        Assert.Empty(CompileProject(indexSource).Diagnostics);
    }

    [Fact]
    public void NonGenericRestOverloadPreservesFirstReturnType()
    {
        const string source = """
            type RestApi = {
              call(...args: [string]): number;
              call(...args: [string | number]): string;
            };
            declare const api: RestApi;
            const wrong: string = api.call("x");
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((6, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Type 'number' is not assignable to type 'string'.", diagnostic.Message);
    }

    [Fact]
    public void NonGenericRestOverloadsAllRemainCallable()
    {
        const string source = """
            type RestApi = {
              call(...args: [string]): string;
              call(...args: [number]): number;
            };
            declare const api: RestApi;
            const asString: string = api.call("x");
            const asNumber: number = api.call(1);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void MixedGenericVoidOverloadsRemainCallableInBothOrders()
    {
        const string source = """
            type Forward = {
              emit(value: string): void;
              emit<T>(values: T[]): void;
            };
            type Reverse = {
              emit<T>(values: T[]): void;
              emit(value: string): void;
            };
            declare const forward: Forward;
            declare const reverse: Reverse;
            forward.emit("ok");
            forward.emit([1, 2]);
            reverse.emit("ok");
            reverse.emit([1, 2]);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void MergedInterfaceRestAndMixedVoidOverloadsStillWork()
    {
        const string source = """
            interface RestApi {
              call(...args: [string]): string;
            }
            interface RestApi {
              call(...args: [number]): number;
            }
            interface VoidApi {
              emit(value: string): void;
            }
            interface VoidApi {
              emit<T>(values: T[]): void;
            }
            declare const rest: RestApi;
            declare const mixed: VoidApi;
            const asString: string = rest.call("x");
            const asNumber: number = rest.call(1);
            mixed.emit("ok");
            mixed.emit([1, 2]);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void RestOverloadsWithTemplateLiteralArgumentsRemainCallable()
    {
        const string source = """
            type Side = 'top' | 'right' | 'bottom' | 'left';
            type Alignment = 'start' | 'end';
            type AlignedPlacement = `${Side}-${Alignment}`;
            type Placement = Side | AlignedPlacement;
            type RestConcat<T> = {
              concat(...items: ConcatArray<T>[]): T[];
              concat(...items: (T | ConcatArray<T>)[]): T[];
            };
            declare const existing: RestConcat<Placement>;
            declare const side: Side;
            const out: Placement[] = existing.concat(side, `${side}-start`, `${side}-end`);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void TemplateLiteralContextSelectsMatchingOverloadWhenEarlierCandidateFails()
    {
        const string source = """
            type S = 'a' | 'b';
            type ReversedOverload = {
              f(x: boolean): 'bad';
              f(x: `${S}`): 'good';
            };
            declare const value: ReversedOverload;
            declare const s: S;
            const good: 'good' = value.f(`${s}`);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void TemplateLiteralContextStillRejectsNonMatchingOverload()
    {
        const string source = """
            type S = 'a' | 'b';
            type ReversedOverload = {
              f(x: boolean): 'bad';
              f(x: `${S}`): 'good';
            };
            declare const value: ReversedOverload;
            declare const wide: string;
            const bad: 'good' = value.f(`${wide}`);
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((8, 29, 2769), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("No overload matches this call.", diagnostic.Message);
    }

    private static CompilationResult CompileProject(string indexSource)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-type-resolver-residual-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tsconfig.json"),
                """
                {
                  "compilerOptions": {
                    "target": "es2022",
                    "module": "esnext",
                    "moduleResolution": "bundler",
                    "strict": true,
                    "noEmit": true,
                    "skipLibCheck": true
                  },
                  "files": ["index.ts", "box.ts"]
                }
                """);
            File.WriteAllText(Path.Combine(directory, "index.ts"), indexSource);
            File.WriteAllText(Path.Combine(directory, "box.ts"), "export interface Box<T> { value: T; }\n");
            return Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

