using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class RealProjectSemanticWave2Tests
{
    [Fact]
    public void ResolvesEntityNameImportEqualsForTypesAndValues()
    {
        const string source = """
            namespace M {
              export interface Magma<A> { concat(x: A, y: A): A }
              export const label = 'm';
            }
            import Magma = M.Magma
            import label = M.label
            declare const s: Magma<string>
            const result: string = s.concat('a', 'b')
            const tag: 'm' = label
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void ContextuallyTypesNestedArrowsAndIndexedFunctionProperties()
    {
        const string source = """
            interface Fun<F> {
              map: <A, B>(fa: F, f: (a: A) => B) => F;
            }
            const mapped: Fun<string>['map'] = (fa, f) => fa;

            interface Eq<A> { readonly equals: (x: A, y: A) => boolean }
            const fromEquals = <A>(equals: Eq<A>['equals']) => equals;
            const eq = fromEquals((left, right) => left === right);

            interface HKT<F, A> { readonly _F: F; readonly _A: A }
            interface Functor<F> {
              map: <A, B>(fa: HKT<F, A>, f: (a: A) => B) => HKT<F, B>;
            }
            function makeMap<F>(F: Functor<F>): <A, B>(f: (a: A) => B) => (fa: HKT<F, A>) => HKT<F, B> {
              return (f) => (fa) => F.map(fa, f);
            }

            interface Join<A> { join: (x: A, y: A) => A }
            interface Meet<A> { meet: (x: A, y: A) => A }
            interface Both<A> extends Join<A>, Meet<A> {}
            const both: Both<boolean> = { join: (x, y) => x || y, meet: (x, y) => x && y };
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void NarrowsTypePredicatesAndSwitchDiscriminants()
    {
        const string source = """
            interface Left<E> { readonly _tag: 'Left'; readonly left: E }
            interface Right<A> { readonly _tag: 'Right'; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>
            declare const isLeftAnnotated: <E>(ma: Either<E, unknown>) => ma is Left<E>
            const isNone = (ma: Either<unknown, unknown>): ma is Left<unknown> => ma._tag === 'Left'

            function match<E, A>(ma: Either<E, A>): E | A {
              if (isLeftAnnotated(ma)) return ma.left
              return ma.right
            }
            function ternary<E, A>(ma: Either<E, A>): E | A {
              return isNone(ma) ? ma.left : ma.right
            }
            function byTag<E, A>(ma: Either<E, A>): E | A {
              switch (ma._tag) {
                case 'Left': return ma.left
                case 'Right': return ma.right
              }
            }

            type Validation = 'email' | { includes: string; position?: number } | { startsWith: string }
            interface Issue { validation: Validation }
            function describe(issue: Issue): string {
              if (typeof issue.validation === 'object') {
                if ('includes' in issue.validation) {
                  return issue.validation.includes + (issue.validation.position ?? 0)
                }
                if ('startsWith' in issue.validation) return issue.validation.startsWith
                return 'other'
              }
              return 'simple'
            }
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void ResolvesTypeQueryMembersAndTupleConstrainedInference()
    {
        const string source = """
            const arrayToEnum = <T extends string, U extends [T, ...T[]]>(items: U): { [K in U[number]]: K } => {
              const obj: any = {};
              for (const item of items) obj[item] = item;
              return obj;
            };
            export const Codes = arrayToEnum(['invalid_type', 'invalid_string']);
            export type Codes = keyof typeof Codes;
            type U =
              | { code: typeof Codes.invalid_type; received: string }
              | { code: typeof Codes.invalid_string; validation: string };
            export function describe(issue: U): string {
              switch (issue.code) {
                case Codes.invalid_type: return issue.received;
                case Codes.invalid_string: return issue.validation;
              }
              return '';
            }
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void MapsGenericSignatureParametersByName()
    {
        const string source = """
            interface Left<E> { readonly _tag: 'Left'; readonly left: E }
            interface Right<A> { readonly _tag: 'Right'; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>
            declare const source: <A, E = never>(a: A) => Either<E, A>
            export const target: <E = never, A = never>(a: A) => Either<E, A> = source
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void NarrowsPropertyAccessTypePredicates()
    {
        const string source = """
            const isObject = (value: unknown): value is Object => typeof value === 'object' && value !== null
            export function sizeOf(pattern: any): number {
              if (isObject(pattern) && Array.isArray(pattern)) {
                const tail = pattern.slice(1).length
                return pattern.length + tail
              }
              return 0
            }
            export function hasConstructor(value: any): boolean {
              if (Array.isArray(value)) return true
              return value.constructor !== undefined
            }
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void ContextualizesGenericReturnsAndOverloadedArrayMethods()
    {
        const string source = """
            interface HKT<F, A> { readonly _F: F; readonly _A: A }
            interface Applicative<F> {
              of: <A>(a: A) => HKT<F, A>
              ap: <A, B>(fab: HKT<F, (a: A) => B>, fa: HKT<F, A>) => HKT<F, B>
              map: <A, B>(fa: HKT<F, A>, f: (a: A) => B) => HKT<F, B>
            }
            interface Monoid<A> { concat: (x: A, y: A) => A; empty: A }
            function getMonoid<F>(F: Applicative<F>): <A>(M: Monoid<A>) => Monoid<HKT<F, A>> {
              return <A>(M: Monoid<A>) => ({
                concat: (first: HKT<F, A>, second: HKT<F, A>) => F.ap(F.map(first, (x: A) => (y: A) => M.concat(x, y)), second),
                empty: F.of(M.empty),
              })
            }

            interface NonEmptyArray<A> extends Array<A> { 0: A }
            declare const values: NonEmptyArray<string>
            const array: string[] = values

            declare const items: string[]
            declare const isX: (value: string) => value is 'x'
            const refined: 'x'[] = items.filter(isX)
            const inline: 'x'[] = items.filter((value): value is 'x' => value === 'x')

            interface Flt {
              filter<A, B extends A>(fa: A[], p: (a: A) => a is B): B[]
              filter<A>(fa: A[], p: (a: A) => boolean): A[]
            }
            const impl: Flt['filter'] = <A>(fa: A[], p: (a: A) => boolean) => fa
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void BindsNamespaceLocalsSelfReferencesAndDestructuring()
    {
        const string source = """
            export namespace N {
              export type T = string
              export const f = (x?: T): string | undefined => x
              export const objectKeys = (obj: any): string[] => Object.keys(obj)
              export const get = (obj: any): string[] => objectKeys(obj).filter((key) => key.length > 0)
            }

            export function outer<T, D>() {
              function init(inst: T, def: D): void {}
              const impl = ((...args: any[]) => impl) as any
              class Definition extends Object {}
              return { init, impl, instance: new Definition() }
            }

            export function entries(values: Record<string, number[]>): number {
              let total = 0
              for (const [key, items] of Object.entries(values)) {
                for (const value of items) total += value + key.length
              }
              return total
            }

            export function recurse(): number {
              const process = (n: number): number => n <= 0 ? 0 : process(n - 1)
              return process(3)
            }
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void ContextualizesAssignmentCallbacksAndSimpleGenericDefaults()
    {
        const string source = """
            interface Box<T = string> { value: T }
            declare const box: Box
            const text: string = box.value

            interface Api {
              run: <T>(value: T) => T
              map: (value: string, index: number) => string
            }
            const api = {} as Api
            api.run = (value) => value
            api.map = (value, index) => value + index
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void InstantiatesNestedGenericDefaultsAndSubstitutesFunctionConstraints()
    {
        const string source = """
            interface Wrapper<T> { value: T }
            interface Box<T = [string, Wrapper<number>]> { item: T }
            declare const box: Box
            const text: string = box.item[0]
            const number: number = box.item[1].value

            interface Holder<T> {
              call: <U extends T>(value: U) => U
            }
            declare const holder: Holder<number>
            const call: <U extends number>(value: U) => U = holder.call
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void ResolvesPolymorphicThisAndConstructSignatureInference()
    {
        const string source = """
            type Out<T> = T extends { _zod: { output: any } } ? Required<T['_zod']>['output'] : unknown
            interface Base {
              readonly _zod: { output: string }
              clone(): this
              check(value: Out<this>): this
            }
            interface Derived extends Base { extra: number }
            declare const derived: Derived
            const clone: Derived = derived.clone()
            clone.extra
            derived.check('ok')

            interface SchemaClass<T> { new(): T }
            interface Ctor<T> { new(): T }
            declare function make<T extends { x: number }>(schema: SchemaClass<T>): T
            declare const derivedCtor: Ctor<{ x: number; y: string }>
            const made: { x: number; y: string } = make(derivedCtor)
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    [Fact]
    public void ResolvesGenericHeritageAndInferPatternsWithoutUnboundedExpansion()
    {
        const string source = """
            type MakeReadonly<T> = T extends Map<infer K, infer V> ? ReadonlyMap<K, V> : T;
            interface Base<O, D, I> {
              readonly _output: O
              readonly _input: I
              readonly _def: D
            }
            class Wrapper<T> extends Base<MakeReadonly<Map<T, T>>, { value: T }, T> {}
            declare const wrapped: Wrapper<number>
            const map: ReadonlyMap<number, number> = wrapped._output
            const value: number = wrapped._def.value

            class MyArray<T> extends Array<T> {}
            class StringArray extends MyArray<string> {}
            declare const strings: StringArray
            const array: string[] = strings
            """;

        Assert.Empty(CompileCheck(source, strict: true));
    }

    private static IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> CompileCheck(string source, bool strict = false)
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
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-real-wave2", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            return result.Diagnostics.OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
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
