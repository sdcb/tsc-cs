using TypeScriptCS.Compilation;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class TypeRelationsWaveTests
{
    [Fact]
    public void RelatesNonEmptyArrayLiteralsWithoutAcceptingPlainArrays()
    {
        const string source = """
            interface NonEmptyArray<A> extends Array<A> { 0: A }

            declare const plain: string[];
            declare const readonlyPlain: readonly string[];

            export const literal: NonEmptyArray<string> = ["x"];
            // @ts-expect-error a widened array may be empty
            export const fromPlain: NonEmptyArray<string> = plain;
            // @ts-expect-error a readonly plain array may be empty
            export const fromReadonly: NonEmptyArray<string> = readonlyPlain;
            """;

        var diagnostics = CompileCheck(source, strict: true);
        Assert.Equal([2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void RelatesNonEmptyLiteralAndTupleToReadonlyIntersectionAlias()
    {
        const string source = """
            type ReadonlyNonEmptyArray<A> = ReadonlyArray<A> & { readonly 0: A };

            declare const plain: readonly string[];
            declare const empty: readonly [];

            export const literal: ReadonlyNonEmptyArray<string> = ["x"];
            export const tuple: ReadonlyNonEmptyArray<string> = ["x"] as const;
            // @ts-expect-error plain arrays may be empty
            export const fromPlain: ReadonlyNonEmptyArray<string> = plain;
            // @ts-expect-error empty tuples do not have element 0
            export const fromEmpty: ReadonlyNonEmptyArray<string> = empty;
            """;

        var diagnostics = CompileCheck(source, strict: true);
        Assert.Equal([2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void RelatesIntersectionSourcesToTheirConstituentsAndMergedObjects()
    {
        const string source = """
            declare function takeLeft<R1, R2>(value: R1): R1;
            declare function takeRight<R1, R2>(value: R2): R2;
            declare const both: { left: string } & { right: number };

            export function run<R1, R2>(value: R1 & R2) {
              takeLeft<R1, R2>(value);
              takeRight<R1, R2>(value);
            }

            export const merged: { left: string; right: number } = both;
            // @ts-expect-error the merged object still requires both members
            export const wrong: { left: string; missing: boolean } = both;
            """;

        var diagnostics = CompileCheck(source, strict: true);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2741, diagnostic.Code);
    }

    [Fact]
    public void AppliesMethodBivarianceButKeepsFunctionPropertiesStrict()
    {
        var narrowCallback = new FunctionType(
            [new ParameterType("value", PrimitiveType.String, false, false)],
            PrimitiveType.Boolean);
        var wideCallback = new FunctionType(
            [new ParameterType("value", new UnionType([PrimitiveType.String, PrimitiveType.Number]), false, false)],
            PrimitiveType.Boolean);

        var sourceMethod = new ObjectType("MethodSource", () =>
            [new TsProperty("test", narrowCallback, false, false)]);
        var targetMethod = new ObjectType("MethodTarget", () =>
            [new TsProperty("test", wideCallback, false, false)]);
        Assert.True(TypeRelations.IsAssignableTo(sourceMethod, targetMethod));

        var sourceProperty = new ObjectType("PropertySource", () =>
            [new TsProperty("test", narrowCallback, false, false, "test")]);
        var targetProperty = new ObjectType("PropertyTarget", () =>
            [new TsProperty("test", wideCallback, false, false, "test")]);
        Assert.False(TypeRelations.IsAssignableTo(sourceProperty, targetProperty));
    }

    [Fact]
    public void SubstitutesContextualCallbackAgainstOuterGenericArrow()
    {
        const string source = """
            interface URItoKind2<E, A> {
              readonly Map: Map<E, A>;
            }
            type URIS2 = keyof URItoKind2<any, any>;
            type Kind2<F extends URIS2, E, A> = URItoKind2<E, A>[F];
            const URI = 'Map';
            type URI = typeof URI;
            interface Functor2<F extends URIS2> {
              readonly URI: F;
              readonly map: <E, A, B>(fa: Kind2<F, E, A>, f: (a: A) => B) => Kind2<F, E, B>;
            }
            const mapWithIndex = <K, A, B>(
              fa: Map<K, A>,
              f: (key: K, value: A) => B
            ): Map<K, B> => fa as any;

            export const implementation: Functor2<URI>['map'] =
              (fa, f) => mapWithIndex(fa, (_, value) => f(value));
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void InstantiatesReadonlyArrayDefaultsWithoutExplicitArguments()
    {
        const string source = """
            interface Item { readonly kind: string }
            interface Items<T extends readonly Item[] = readonly Item[]> { readonly values: T }
            interface Specific { readonly kind: 'specific' }
            declare const items: Items;
            const values: readonly Item[] = items.values;
            const specific: readonly Specific[] = [items.values[0] as Specific];
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void DistributesAwaitedOverUnionMembers()
    {
        const string source = """
            interface ParsePayload<T> {
              value: T;
              issues: string[];
            }

            declare const result: ParsePayload<unknown> | Promise<ParsePayload<unknown>>;
            type Resolved = Awaited<typeof result>;
            declare const resolved: Resolved;
            export const direct: ParsePayload<unknown> = resolved;
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void RelatesFreshLiteralArrayToTupleByElementPosition()
    {
        var fresh = new ArrayType(new UnionType(new[] { PrimitiveType.String, PrimitiveType.Number }));
        var widened = new ArrayType(new UnionType(new List<TsType> { PrimitiveType.String, PrimitiveType.Number }));
        var tuple = new TupleType([PrimitiveType.String, PrimitiveType.Number]);

        Assert.True(TypeRelations.IsAssignableTo(fresh, tuple));
        Assert.False(TypeRelations.IsAssignableTo(fresh, new TupleType([PrimitiveType.Number, PrimitiveType.String])));
        Assert.False(TypeRelations.IsAssignableTo(widened, tuple));
    }

    [Fact]
    public void PassesUndefinedToOptionalValueAndErrorUnionParameters()
    {
        const string source = """
            type Message = string | { message?: string };
            declare function consume(message?: Message): void;
            declare function pass(value?: string): void;
            function forward(value?: string, message?: Message) {
              pass(value);
              consume(value);
              consume(message);
            }
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void AwaitsTupleElementsInPromiseAllContextualCallback()
    {
        const string source = """
            interface ParsePayload<T> {
              value: T;
              issues: string[];
            }

            declare const left: ParsePayload<unknown> | Promise<ParsePayload<unknown>>;
            declare const right: ParsePayload<unknown> | Promise<ParsePayload<unknown>>;
            type Resolved = Awaited<typeof left>;
            declare const resolved: Resolved;
            const direct: ParsePayload<unknown> = resolved;
            type UnwrappedArray<T> = { -readonly [P in keyof T]: Awaited<T[P]> };
            declare const unwrapped: UnwrappedArray<Array<typeof left>>;
            const fromUnwrapped: ParsePayload<unknown> = unwrapped[0];
            declare const promise: Promise<ParsePayload<unknown>[]>;
            promise.then(([fromPromise]) => {
              const unwrappedValue: ParsePayload<unknown> = fromPromise;
              return unwrappedValue;
            });
            Promise.all([left, right]).then(([leftValue, rightValue]) => {
              const a: ParsePayload<unknown> = leftValue;
              const b: ParsePayload<unknown> = rightValue;
              return a.issues.length + b.issues.length;
            });
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(string source, bool strict)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = "es2022",
            ["noEmit"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        if (strict)
        {
            compilerOptions["strict"] = true;
        }

        var config = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-relations-wave", Guid.NewGuid().ToString("N"));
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
