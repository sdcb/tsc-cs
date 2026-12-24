using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ContextualMembersWave4Tests
{
    private static readonly IReadOnlyDictionary<string, string> NoDiagnosticCases = new Dictionary<string, string>
    {
        ["ContextualizesArrayCallbackFromOverloadAlias"] = """
            export namespace util {
              export const values = objectKeys({ a: 1 }).map(function (key) {
                return key.toUpperCase();
              });
              export const objectKeys: ObjectConstructor["keys"] = Object.keys;
            }
            """,
        ["UsesExplicitThisParameterTypeInFunctionBody"] = """
            function init(this: any, useDefault: boolean) {
              const inst = useDefault ? new (class Definition {})() : this;
              inst._zod.deferred ??= [];
              for (const fn of inst._zod.deferred) {
                fn();
              }
            }
            """,
        ["PreservesOuterGenericThroughCurriedFilterCall"] = """
            interface Predicate<A> { (a: A): boolean }
            interface Refinement<A, B extends A> { (a: A): a is B }
            interface Eq<A> { equals(x: A, y: A): boolean }
            declare function filter<A, B extends A>(refinement: Refinement<A, B>): (set: ReadonlySet<A>) => ReadonlySet<B>;
            declare function filter<A>(predicate: Predicate<A>): <B extends A>(set: ReadonlySet<B>) => ReadonlySet<B>;
            export function remove<A>(E: Eq<A>): (a: A) => (set: ReadonlySet<A>) => ReadonlySet<A> {
              return (a) => (set) => filter((ax: A) => !E.equals(a, ax))(set);
            }
            """,
        ["InfersPredicateAliasForSingleGenericCall"] = """
            interface Predicate<A> { (a: A): boolean }
            declare function filter<A>(predicate: Predicate<A>): <B extends A>(set: ReadonlySet<B>) => ReadonlySet<B>;
            export function remove<A>(predicate: (a: A) => boolean): (set: ReadonlySet<A>) => ReadonlySet<A> {
              return (set) => filter((ax: A) => predicate(ax))(set);
            }
            """,
        ["InfersGetterTypeBeforeContextualizingArrayCallback"] = """
            export class EnumBox<T extends [string, ...string[]]> {
              protected _def: { values: T } = null as any;
              get options() {
                return this._def.values;
              }
              exclude(values: readonly string[]) {
                return this.options.filter((option) => !values.includes(option));
              }
            }
            """,
        ["ContextualizesCallbackThroughStaticClassFactory"] = """
            interface RefinementCtx { addIssue(issue: unknown): void }
            declare class Base<T> {
              superRefine(refinement: (arg: T, ctx: RefinementCtx) => void): void;
            }
            declare class AnySchema extends Base<any> {
              static create: (params?: string) => AnySchema;
            }
            AnySchema.create().superRefine((data, ctx) => {
              ctx.addIssue(data.value);
            });
            """,
        ["ContextualizesStringArrayAfterNullishCoalesce"] = """
            export interface StringBoolParams { truthy?: string[] }
            export function parse(params: StringBoolParams) {
              let truthyArray = params.truthy ?? ["true"];
              truthyArray = truthyArray.map((value) => value.toLowerCase());
            }
            """,
        ["ContextualizesDiscriminatedObjectLiteralAgainstUnion"] = """
            interface Valid { status: "valid"; value: string }
            interface Aborted { status: "aborted" }
            type Result = Valid | Aborted;
            const result: Result = { status: "valid", value: "ok" };
            """,
        ["NarrowsInOperatorForUnionDiscriminant"] = """
            interface Ord<A> { compare(first: A, second: A): number }
            interface Show<A> { show(a: A): string }
            export function compare<A>(value: Ord<string> | Show<A>) {
              if ("compare" in value) {
                return () => () => value.compare("a", "b");
              }
              return () => () => 0;
            }
            """,
        ["ContextualizesUnionPromiseThenCallback"] = """
            declare const output: Promise<any> | Promise<unknown>;
            export function use() {
              return output.then((value) => ({ value }));
            }
            """,
    };

    private static readonly IReadOnlyDictionary<string, (string Source, int Code, string MessageFragment)> SingleDiagnosticCases =
        new Dictionary<string, (string Source, int Code, string MessageFragment)>
        {
            ["ReportsMissingPropertyOnNonAnyThisParameter"] = ("""
                function init(this: { known: number }) {
                  this.missing;
                }
                """, 2339, "Property 'missing' does not exist"),
            ["RejectsMemberAccessOnIncorrectGetterCallbackElement"] = ("""
                export class EnumBox<T extends [string, ...string[]]> {
                  protected _def: { values: T } = null as any;
                  get options() {
                    return this._def.values;
                  }
                  invalid() {
                    return this.options.filter((option) => option.toFixed());
                  }
                }
                """, 2339, "Property 'toFixed' does not exist on type 'string'."),
            ["RejectsUnknownMemberOnStaticFactoryCallbackContext"] = ("""
                interface RefinementCtx { addIssue(issue: unknown): void }
                declare class Base<T> {
                  superRefine(refinement: (arg: T, ctx: RefinementCtx) => void): void;
                }
                declare class AnySchema extends Base<any> {
                  static create: (params?: string) => AnySchema;
                }
                AnySchema.create().superRefine((data, ctx) => {
                  ctx.missing(data);
                });
                """, 2339, "Property 'missing' does not exist"),
            ["RejectsMemberAbsentFromCapturedInNarrowedBranch"] = ("""
                interface Ord<A> { compare(first: A, second: A): number }
                interface Show<A> { show(a: A): string }
                export function invalid<A>(value: Ord<string> | Show<A>) {
                  if ("compare" in value) {
                    return () => value.show("x");
                  }
                  return () => "";
                }
                """, 2339, "Property 'show' does not exist"),
            ["KeepsUnknownTypeInsideUnionPromiseThenCallback"] = ("""
                declare const output: Promise<any> | Promise<unknown>;
                export function use() {
                  return output.then((value) => {
                    const text: string = value;
                    return text;
                  });
                }
                """, 2322, "Type 'unknown' is not assignable to type 'string'."),
        };

    public static TheoryData<string> NoDiagnosticCaseNames => new(NoDiagnosticCases.Keys);

    public static TheoryData<string> SingleDiagnosticCaseNames => new(SingleDiagnosticCases.Keys);

    [Theory]
    [MemberData(nameof(NoDiagnosticCaseNames))]
    public void CompilesWithoutDiagnostics(string caseName)
    {
        Assert.Empty(CompileCheck(NoDiagnosticCases[caseName]));
    }

    [Theory]
    [MemberData(nameof(SingleDiagnosticCaseNames))]
    public void ReportsExpectedDiagnostic(string caseName)
    {
        var testCase = SingleDiagnosticCases[caseName];
        var diagnostic = Assert.Single(CompileCheck(testCase.Source));
        Assert.Equal(testCase.Code, diagnostic.Code);
        Assert.Contains(testCase.MessageFragment, diagnostic.Message);
    }

    [Fact]
    public void RejectsInvalidCallbackBodyAfterNamespaceForwardReference()
    {
        const string source = """
            export namespace util {
              export const values = objectKeys({ a: 1 }).map(function (key) {
                return key.toFixed();
              });
              export const objectKeys: ObjectConstructor["keys"] = Object.keys;
            }
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2339, diagnostic.Code);
        Assert.Equal("Property 'toFixed' does not exist on type 'string'.", diagnostic.Message);
    }

    [Fact]
    public void RejectsWrongPredicateParameterAfterGenericInference()
    {
        const string source = """
            interface Predicate<A> { (a: A): boolean }
            declare function filter<A>(predicate: Predicate<A>): <B extends A>(set: ReadonlySet<B>) => ReadonlySet<B>;
            export function remove<A>(predicate: (a: A) => boolean): (set: ReadonlySet<A>) => ReadonlySet<A> {
              return (set) => filter((ax: number) => predicate(ax))(set);
            }
            """;

        var diagnostics = CompileCheck(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("Argument of type 'number' is not assignable to parameter of type 'A'.", diagnostic.Message);
    }

    [Fact]
    public void RejectsInvalidMemberOnNormalizedArrayElement()
    {
        const string source = """
            export interface StringBoolParams { truthy?: string[] }
            export function parse(normalized: StringBoolParams) {
              let truthyArray = normalized.truthy ?? ["true"];
              truthyArray = truthyArray.map((value) => value.toFixed());
            }
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2339, diagnostic.Code);
        Assert.Equal("Property 'toFixed' does not exist on type 'string'.", diagnostic.Message);
    }

    [Fact]
    public void RejectsUnknownDiscriminantInUnionObjectLiteral()
    {
        const string source = """
            interface Valid { status: "valid"; value: string }
            interface Aborted { status: "aborted" }
            type Result = Valid | Aborted;
            const result: Result = { status: "unknown", value: "bad" };
            """;

        var diagnostics = CompileCheck(source);
        Assert.Contains(diagnostics, static diagnostic => diagnostic.Code == 2322);
    }

    [Fact]
    public void ResolvesInheritedDefaultGenericMappedMembers()
    {
        Assert.Empty(CompileCheck(InheritedDefaultParamsSource("""
            const error: string | undefined = params.error;
            const truthy: string[] | undefined = params.truthy;
            """)));
    }

    [Fact]
    public void RejectsWrongTypeForInheritedDefaultGenericMember()
    {
        var diagnostics = CompileCheck(InheritedDefaultParamsSource("const invalid: number = params.error;"));
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'string | undefined' is not assignable to type 'number'.", diagnostic.Message);
    }

    private static string InheritedDefaultParamsSource(string usage) => $$"""
            type Flatten<T> = { [K in keyof T]: T[K] };
            type EmptyToNever<T> = keyof T extends never ? never : T;
            interface Internal {
              _zod: {
                def: { type?: string; checks?: unknown; error?: unknown; placeholder?: string };
                isst: { code: string };
              };
            }
            type ErrorPart<IssueTypes> = [IssueTypes] extends [never]
              ? {}
              : { error?: string; message?: string };
            type ParamCore<
              T extends Internal,
              IssueTypes,
              OmitKeys extends keyof T["_zod"]["def"] = never,
            > = Omit<T["_zod"]["def"], OmitKeys> & ErrorPart<IssueTypes>;
            type ParamNormalized<
              T extends Internal,
              IssueTypes,
              OmitKeys extends keyof T["_zod"]["def"] = never,
            > = EmptyToNever<ParamCore<T, IssueTypes, OmitKeys>>;
            type Params<
              T extends Internal,
              IssueTypes,
              OmitKeys extends keyof T["_zod"]["def"] = never,
            > = Flatten<Partial<ParamNormalized<T, IssueTypes, OmitKeys>>>;
            type TypeParams<T extends Internal = Internal> = Params<T, NonNullable<T["_zod"]["isst"]>, "type" | "checks" | "error">;
            interface StringBoolParams extends TypeParams {
              truthy?: string[];
            }
            declare const params: StringBoolParams;
            {{usage}}
            """;

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source);
}

