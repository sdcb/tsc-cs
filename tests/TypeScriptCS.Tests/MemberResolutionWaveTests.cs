using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class MemberResolutionWaveTests
{
    private static readonly IReadOnlyDictionary<string, string> PositiveCases = new Dictionary<string, string>
    {
        ["MergesArrayMembersIntoGenericArrayInterfacesAndClasses"] = """
            interface NonEmptyArray<A> extends Array<A> {
                0: A;
            }

            class StringArray<T> extends Array<T> {}

            declare const nums: NonEmptyArray<number>;
            const first: number = nums[0];
            const sliced: number[] = nums.slice(0);
            nums.push(2);
            const sum: number = nums.reduce((a, b) => a + b, 0);

            declare const texts: StringArray<string>;
            texts.push("x");
            const joined: string = texts.join(",");
            """,
        ["FlattensNestedUnionAliasesForDiscriminantsAndGenericPredicates"] = """
            interface Left<E> { readonly _tag: "Left"; readonly left: E }
            interface Right<A> { readonly _tag: "Right"; readonly right: A }
            interface Both<E, A> { readonly _tag: "Both"; readonly left: E; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>
            type These<E, A> = Either<E, A> | Both<E, A>

            declare const isLeft: <E>(fa: These<E, unknown>) => fa is Left<E>

            export function byTag<E, A>(fa: These<E, A>): E | A {
              switch (fa._tag) {
                case "Left": return fa.left
                case "Right": return fa.right
                case "Both": return fa.left
              }
            }

            export function byPredicate<E, A>(fa: These<E, A>): E | A {
              return isLeft(fa) ? fa.left : fa.right
            }
            """,
        ["IntersectionDistributesOverUnionForDiscriminantNarrowing"] = """
            interface InvalidUnion { code: "invalid_union"; unionErrors: string[] }
            interface InvalidArguments { code: "invalid_arguments"; argumentsError: string }
            type IssuePayload = InvalidUnion | InvalidArguments;
            type Issue = IssuePayload & { message: string };

            export function describe(issue: Issue): string | string[] | undefined {
              const message: string = issue.message;
              if (issue.code === "invalid_union") return issue.unionErrors;
              if (issue.code === "invalid_arguments") return issue.argumentsError;
              return message;
            }
            """,
        ["ClassMethodTypeGuardNarrowsUnionContainingClassTypeParameter"] = """
            class TestClass<T> {
              typeguard(val: unknown): val is T { return true; }
              f(v: number): void {}
              h(v: T): void {}
              func(val: T | number): void {
                if (this.typeguard(val)) {
                  this.h(val);
                  return;
                }
                this.f(val);
              }
            }

            class TestClass2<T extends Date> {
              typeguard(val: unknown): val is T { return true; }
              f(v: number): void {}
              h(v: T): void {}
              func(val: T | number): void {
                if (this.typeguard(val)) {
                  this.h(val);
                  return;
                }
                this.f(val);
              }
            }
            """,
        ["GenericTypePredicateNarrowsIntersectionContainingTypeParameter"] = """
            interface HKT<F, A> { readonly value: A }
            interface Functor<F> {
              readonly map: <A, B>(fa: HKT<F, A>, f: (a: A) => B) => HKT<F, B>;
            }
            interface Chain<F> extends Functor<F> {
              readonly chain: <A, B>(fa: HKT<F, A>, f: (a: A) => HKT<F, B>) => HKT<F, B>;
            }
            interface Monad<F> extends Chain<F> {
              readonly of: <A>(a: A) => HKT<F, A>;
            }
            interface MonadThrow<F> extends Monad<F> {
              readonly throwError: <E, A>(e: E) => HKT<F, A>;
            }

            const isMonadThrow = <F>(I: any): I is MonadThrow<F> => typeof I.throwError === "function";

            export function pipeable<F, I>(I: { readonly URI: F } & I): void {
              if (isMonadThrow<F>(I)) {
                I.throwError;
                I.of;
                I.chain;
              }
            }
            """,
        ["ContextualizesGenericArrowsAndConditionalReturnBranches"] = """
            interface Left<E> { readonly _tag: "Left"; readonly left: E }
            interface Right<A> { readonly _tag: "Right"; readonly right: A }
            type Either<E, A> = Left<E> | Right<A>

            declare function right<E = never, A = never>(value: A): Either<E, A>;
            declare const isLeft: <E, A>(fa: Either<E, A>) => fa is Left<E>;

            export const map: <A, B>(f: (a: A) => B) => <E>(fa: Either<E, A>) => Either<E, B> =
              (f) => (fa) => isLeft(fa) ? fa : right(f(fa.right));

            declare function make<A>(): Either<string, A>;
            declare const chooseFirst: boolean;
            export const chosen: Either<string, number> = chooseFirst ? make() : make();
            """,
        ["CompletesUnionAndReadonlyDefaultInterfaceTypeArguments"] = """
            type Choice = "a" | "b";
            interface Box<T extends readonly string[] = readonly Choice[]> {
              values: T;
            }

            declare const box: Box;
            const values: readonly Choice[] = box.values;
            """,
    };

    public static TheoryData<string> PositiveCaseNames => new(PositiveCases.Keys);

    [Theory]
    [MemberData(nameof(PositiveCaseNames))]
    public void CompilesWithoutDiagnostics(string caseName)
    {
        Assert.Empty(CompileCheck(PositiveCases[caseName], strict: true));
    }

    [Fact]
    public void ReportsTypeParameterMemberTypeUseLikeOracle()
    {
        const string source = """
            namespace Test1 {
                function foo<T extends { abc: number }>(x: T) {
                    let a: T.abc = x.abc;
                }
            }
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal((3, 16, 2713), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Cannot access 'T.abc' because 'T' is a type, but not a namespace. Did you mean to retrieve the type of the property 'abc' in 'T' with 'T[\"abc\"]'?",
            diagnostic.Message);
    }

    [Fact]
    public void UsesIndexedAccessForConstraintMembersAndRejectsMissingNamespaceMembers()
    {
        const string source = """
            namespace Test1 {
                function foo<T extends { abc: number }>(x: T) {
                    type Ok = T["abc"];
                    let missing: T.nope;
                }
            }
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal((4, 22, 2702), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("'T' only refers to a type, but is being used as a namespace here.", diagnostic.Message);
    }

    [Fact]
    public void ReportsNamespaceQualifiedTypeMemberAtThePropertyName()
    {
        const string source = """
            namespace Test1 {
                export interface Foo { bar: string; }
                var y: Test1.Foo.bar = "";
            }
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal((3, 22, 2713), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Cannot access 'Foo.bar' because 'Foo' is a type, but not a namespace. Did you mean to retrieve the type of the property 'bar' in 'Foo' with 'Foo[\"bar\"]'?",
            diagnostic.Message);
    }

    [Fact]
    public void DoesNotFlattenEmptyArrayLiteralIntoNonEmptyArrayContext()
    {
        const string source = """
            interface NonEmptyArray<A> extends Array<A> {
              0: A;
            }

            export function empty(): NonEmptyArray<number> {
              return [];
            }
            """;

        var diagnostics = CompileCheck(source, strict: true);
        Assert.Contains(diagnostics, static diagnostic => diagnostic.Code == 2322);
    }

    [Fact]
    public void PreservesNestedUnionAliasDisplayNamesInDiagnostics()
    {
        const string source = """
            type Inner = string | number | null;
            const bad: Inner | undefined = true;
            """;

        var diagnostic = Assert.Single(CompileCheck(source, strict: true));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal("Type 'true' is not assignable to type 'Inner | undefined'.", diagnostic.Message);
    }

    [Fact]
    public void DestructuresExplicitPropertyFromMappedIntersectionBeforeIndexSignature()
    {
        const string source = """
            type InexactPartial<T> = { [P in keyof T]?: T[P] | undefined };
            type LoosePartial<T extends object> = InexactPartial<T> & { [k: string]: unknown };
            type Bag = LoosePartial<{ minimum: number; maximum: number; mime: string[] }>;
            declare const bag: Bag;
            const { mime } = bag;
            const mapped = mime?.map((value) => value.toUpperCase());
            const accepted: string[] | undefined = mime;
            const wrong: number = mime;
            """;

        var diagnostic = Assert.Single(CompileCheck(source, strict: true));
        Assert.Equal((8, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
    }

    [Fact]
    public void ResolvesMappedPropertyWithoutMaterializingLibraryGenericMembers()
    {
        const string source = """
            type InexactPartial<T> = { [P in keyof T]?: T[P] | undefined };
            type LoosePartial<T extends object> = InexactPartial<T> & { [k: string]: unknown };
            declare const value: LoosePartial<{ patterns: Set<RegExp>; contentEncoding: string }>;
            const { patterns, contentEncoding } = value;
            const regexes: Set<RegExp> | undefined = patterns;
            const encoding: string | undefined = contentEncoding;
            const wrong: number = patterns;
            """;

        var diagnostic = Assert.Single(CompileCheck(source, strict: true));
        Assert.Equal((7, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        bool strict = false)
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

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-member-wave", Guid.NewGuid().ToString("N"));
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
