using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class TypeRelationsWave4Tests
{
    [Fact]
    public void RejectsShadowedUnrelatedTypeParametersWithTheSameName()
    {
        const string source = """
            export function outer<T>(x: T) {
                function inner<T>(y: T) {
                    const z: T = x;
                    return z;
                }
                return inner;
            }
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2719, diagnostic.Code);
        Assert.Equal(
            "Type 'T' is not assignable to type 'T'. Two different types with this name exist, but they are unrelated.",
            diagnostic.Message);
    }

    [Fact]
    public void RelatesDirectConstructorSignaturesAndRejectsMissingRequiredArguments()
    {
        const string source = """
            class Value { constructor(public value: number) {} }
            declare const requiresArg: new (value: number) => Value;
            const acceptsArbitraryArgs: new (...args: any[]) => Value = requiresArg;
            const rejectsMissingArg: new () => Value = requiresArg;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Target signature provides too few arguments.", diagnostic.Message);
    }

    [Fact]
    public void UsesTypeScriptComparabilityForTypeAssertions()
    {
        const string source = """
            function allowsUnconstrainedTarget<T>(value: number) {
                return value as T;
            }
            function rejectsPrimitiveAssertion() {
                return (1 as number) as string;
            }
            function rejectsUnrelatedTypeParameters<T, U>(value: T) {
                return value as U;
            }
            declare const value: { a: number };
            const rejectsIncompatibleProperty = value as { a: string };
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2352, 2352, 2352], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void PreservesBroadMappedProxyForOpenObjectButRejectsClosedTargets()
    {
        const string source = """
            type OpenMapped<K extends PropertyKey, T> = { [P in K]: T };
            declare const objectValue: object;
            declare function takeOpen<K extends PropertyKey, T>(value: OpenMapped<K, T>): void;
            takeOpen(objectValue);
            takeOpen<PropertyKey, number>(objectValue);
            const concrete: { [P in "a"]: number } = objectValue;
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([2345, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void ResolvesConstrainedGenericOverloadsWithoutTreatingKindAndHktAsIdentical()
    {
        const string source = """
            interface URItoKind<A> { Array: Array<A> }
            type URIS = keyof URItoKind<any>;
            type Kind<F extends URIS, A> = F extends keyof URItoKind<any> ? URItoKind<A>[F] : any;
            interface HKT<URI, A> { readonly _URI: URI; readonly _A: A }
            interface Functor<F> {
                readonly URI: F;
                readonly map: <A, B>(fa: HKT<F, A>, f: (a: A) => B) => HKT<F, B>;
            }
            interface Functor1<F extends URIS> {
                readonly URI: F;
                readonly map: <A, B>(fa: Kind<F, A>, f: (a: A) => B) => Kind<F, B>;
            }
            declare function pick<F extends URIS, G extends URIS>(
                F: Functor1<F>,
                G: Functor1<G>
            ): <A, B>(fa: HKT<F, A>, fb: HKT<G, B>) => HKT<F, A>;
            declare function pick<F, G>(
                F: Functor<F>,
                G: Functor<G>
            ): <A, B>(fa: HKT<F, A>, fb: HKT<G, B>) => HKT<F, A>;
            export function use<F, G>(F: Functor<F>, G: Functor<G>) {
                const run = pick(F, G);
                return (fa: HKT<F, number>, fb: HKT<G, string>) => run(fa, fb);
            }
            declare function requireURIS<F extends URIS>(F: Functor1<F>): void;
            declare const plain: <F>(F: Functor<F>) => void;
            const bad: typeof requireURIS = plain;
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
    }

    [Fact]
    public void EvaluatesConditionalContainingSelfReferentialInterfaceAndRejectsWrongResult()
    {
        const string source = """
            type Out<T> = T extends { _zod: { output: any } }
                ? Required<T["_zod"]>["output"]
                : unknown;
            interface Base {
                readonly _zod: { output: string };
                clone(): this;
                check(value: Out<this>): this;
            }
            interface Derived extends Base { extra: number }
            declare const derived: Derived;
            derived.check("ok");
            const bad: number = derived.check("ok");
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.StartsWith("Type 'Derived' is not assignable to type 'number'.", diagnostic.Message);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["noEmit"] = true,
                ["strict"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-relations-wave4", Guid.NewGuid().ToString("N"));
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


