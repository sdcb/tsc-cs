using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ContextFlowWave2Tests
{
    [Fact]
    public void PropagatesTargetContextIntoNullishLogicalConditionalAndAssignmentRightSides()
    {
        const string source = """
            interface Item { id: string }
            interface Seen { seen: Set<Item> }
            function consume(value: Seen) {}
            declare let maybe: Seen | undefined;
            function check(flag: boolean, candidate: Seen | undefined) {
              const resolved = candidate ?? { seen: new Set() };
              consume(resolved);
              const direct: Set<Item> = new Set();
              let assigned: Set<Item>;
              assigned = new Set();
              const conditional: Set<Item> = flag ? new Set() : new Set();
              const logical: Set<Item> = candidate?.seen || new Set();
              consume(flag ? { seen: new Set() } : { seen: new Set() });
              consume(maybe ?? { seen: new Set() });
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void KeepsIncompatibleNullishRightSideRejected()
    {
        const string source = """
            interface Item { id: string }
            interface Other { count: number }
            interface Seen { seen: Set<Item> }
            function consume(value: Seen) {}
            declare let maybe: Seen | undefined;
            consume(maybe ?? { seen: new Set<Other>() });
            """;

        var diagnostics = CompileCheck(source);
        Assert.Contains(diagnostics, static diagnostic => diagnostic.Code is 2322 or 2345);
    }

    [Fact]
    public void PropagatesConstAliasedDiscriminantsWithoutNarrowingMutableOrNestedBindings()
    {
        const string source = """
            type Result<T> = { ok: false; value: undefined } | { ok: true; value: T };
            declare function getResult(): Result<number>;
            const { value: value1, ok: ok1 } = getResult();
            const okAll = ok1;
            if (okAll) value1.toFixed();
            {
              let { value: value2, ok: ok2 } = getResult();
              if (ok2) value2.toFixed();
            }
            type Nested = { kind: "s"; child: { value: string } } | { kind: "n"; child: { value: number } };
            declare let nested: Nested;
            const { child: { value }, kind } = nested;
            if (kind === "s") value satisfies string;
            """;

        var diagnostics = CompileCheck(source);
        Assert.Equal([18048, 1360], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void ContextualizesGeneratorYieldAndReportsImplicitAnyUse()
    {
        const string source = """
            function* contextual() {
              let value: string = yield 1;
            }
            declare function identity<T>(value: T): T;
            function* implicitAny() {
              const value = identity(yield 1);
            }
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(7057, diagnostic.Code);
    }

    [Fact]
    public void RecoversBuiltinOverloadsAndInfersSetConstructionArguments()
    {
        const string source = """
            const empty: Promise<void> = Promise.resolve();
            const keys = new Set(["a", "b"]);
            const values: string[] = Array.from(keys);
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void PreservesKeyOfTypeAliasesAcrossContextualObjectSpreads()
    {
        const string source = """
            declare const Parsed: { string: "string"; number: "number" };
            type Parsed = keyof typeof Parsed;
            interface Context {
              readonly parsedType: Parsed;
              readonly parent: Context | null;
            }
            declare const context: Context;
            const next: Context = { ...context };
            const nested = { parent: { ...next } };
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void NarrowsTupleRestLengthAndExpandsTupleSpreadArguments()
    {
        const string source = """
            declare function combine(value: string, index: number): void;
            function forward(...args: [boolean] | [string, number]) {
              if (args.length === 2) {
                const value: string = args[0];
                const index: number = args[1];
                combine(...args);
              }
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void InfersOverloadedFlatMapFromGenericIdentityArgumentAndReturnContext()
    {
        const string source = """
            interface Left<E> { readonly _tag: "Left"; readonly left: E }
            interface Right<A> { readonly _tag: "Right"; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>;
            declare const identity: <A>(a: A) => A;
            declare const flatMap: {
              <A, E2, B>(f: (a: A) => Either<E2, B>): <E1>(ma: Either<E1, A>) => Either<E1 | E2, B>;
              <E1, A, E2, B>(ma: Either<E1, A>, f: (a: A) => Either<E2, B>): Either<E1 | E2, B>;
            };
            const flattenW: <E1, E2, A>(mma: Either<E1, Either<E2, A>>) => Either<E1 | E2, A> = flatMap(identity);
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void RecoversInheritedArrayReduceOverloadsForInterfaceAndIntersectionAliases()
    {
        const string source = """
            interface NonEmptyArray<A> extends Array<A> { 0: A }
            type ReadonlyNonEmptyArray<A> = ReadonlyArray<A> & { readonly 0: A };
            declare const values: NonEmptyArray<string>;
            declare const readonlyValues: ReadonlyNonEmptyArray<string>;
            const first = values.reduce((acc, value) => acc + value);
            const readonlyFirst = readonlyValues.reduce((acc, value) => acc + value);
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = new Dictionary<string, object?>
            {
                ["target"] = "es2022",
                ["strict"] = true,
                ["noEmit"] = true,
                ["skipDefaultLibCheck"] = true,
            },
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-context-flow-wave2", Guid.NewGuid().ToString("N"));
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
