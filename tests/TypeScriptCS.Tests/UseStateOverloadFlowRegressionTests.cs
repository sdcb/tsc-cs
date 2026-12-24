namespace TypeScriptCS.Tests;

public sealed class UseStateOverloadFlowRegressionTests
{
    [Fact]
    public void TypedUseStateInitializerWithOwnSpreadShapeSelectsOneArgumentOverload()
    {
        const string source = """
            type FieldValues = Record<string, any>;
            type DeepRequired<T> = T extends Date
              ? T
              : { [K in keyof T]-?: NonNullable<DeepRequired<T[K]>> };
            type Merge<M, N> = Omit<M, keyof N> & N;
            type FieldError = { message?: string };
            type GlobalError = { message?: string };
            type FieldErrorsImpl<T extends FieldValues> = {
              [K in keyof T]?: T[K] extends Date
                ? FieldError
                : K extends 'root' | `root.${string}`
                  ? GlobalError
                  : T[K] extends object
                    ? Merge<FieldError, FieldErrorsImpl<T[K]>>
                    : FieldError;
            };
            type FieldErrors<T extends FieldValues> =
              Partial<FieldErrorsImpl<DeepRequired<T>>> & {
                root?: GlobalError;
                form?: GlobalError;
              };
            type FormState<T extends FieldValues> = {
              isLoading: boolean;
              errors: FieldErrors<T>;
              isReady: boolean;
              defaultValues?: Readonly<T>;
            };
            type UseFormProps<T extends FieldValues> = Partial<{
              errors: FieldErrors<T>;
              defaultValues: T | (() => T);
            }>;
            const DEFAULT_FORM_STATE = { isLoading: false, isReady: false };
            declare function cloneObject<T>(data: T): T;
            declare function isFunction(value: unknown): value is Function;
            declare function useState<S>(
              initialState: S | (() => S),
            ): [S, (action: S | ((prev: S) => S)) => void];
            declare function useState<S = undefined>(): [
              S | undefined,
              (action: S | undefined | ((prev: S | undefined) => S | undefined)) => void,
            ];
            export function useTest<T extends FieldValues>(
              props: UseFormProps<T>,
            ): FormState<T> {
              const [formState, updateFormState] = useState<FormState<T>>(() => {
                return {
                  ...cloneObject(DEFAULT_FORM_STATE),
                  isLoading: isFunction(props.defaultValues),
                  errors: props.errors || {},
                  isReady: false,
                  defaultValues: isFunction(props.defaultValues)
                    ? undefined
                    : (props.defaultValues as FormState<T>['defaultValues']),
                };
              });
              updateFormState((prev) => ({ ...prev, isReady: true }));
              const ready: boolean = formState.isReady;
              void ready;
              return formState;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void InvalidTypedUseStateInitializerReportsOneArgumentOverloadMismatch()
    {
        const string source = """
            type FormState = { count: number; label: string };
            declare function useState<S>(
              initialState: S | (() => S),
            ): [S, (action: S | ((prev: S) => S)) => void];
            declare function useState<S = undefined>(): [
              S | undefined,
              (action: S | undefined | ((prev: S | undefined) => S | undefined)) => void,
            ];
            const [state, setState] = useState<FormState>(() => ({
              count: "wrong",
              label: "ok",
            }));
            const definite: FormState = state;
            setState((prev) => ({ ...prev, count: prev.count + 1 }));
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("FormState", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("not assignable", diagnostic.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Expected 0 arguments", diagnostic.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("possibly 'undefined'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ObjectSpreadPreservesCallbackContextAcrossNestedAndGenericIdentitySources()
    {
        const string source = """
            type Target = {
              f: (x: number) => void;
              nested: { g: (y: string) => void };
            };
            const nested: Target = {
              ...{
                f: (x) => {
                  const n: number = x;
                  void n;
                },
                nested: {
                  ...{
                    g: (y) => {
                      const s: string = y;
                      void s;
                    },
                  },
                },
              },
            };
            declare function id<T>(x: T): T;
            const viaId: { f: (x: number) => void } = {
              ...id({
                f: (x) => {
                  const n: number = x;
                  void n;
                },
              }),
            };
            void [nested, viaId];
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void ObjectSpreadGenericIdentityCallRetainsArgumentType()
    {
        const string source = """
            declare function id<T>(x: T): T;
            const missing: { f: (x: number) => void; b: string } = {
              ...id({
                f: (x) => {
                  const n: number = x;
                  void n;
                },
              }),
            };
            void missing;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2741, diagnostic.Code);
        Assert.Contains("Property 'b' is missing", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("f: (x: number) => void", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GenericWrapperPreservesNestedGuardCallResultFromContextualReturn()
    {
        const string source = """
            declare const matcher: unique symbol;
            type MatcherType = 'default';
            type None = { readonly _tag: 'none' };
            type MatcherProtocol<input, narrowed, matcherType extends MatcherType, selections, excluded> = {
              match: <I>(value: I | input) => { matched: boolean };
            };
            interface Matcher<
              input,
              narrowed,
              matcherType extends MatcherType = 'default',
              selections = None,
              excluded = narrowed
            > {
              [matcher](): MatcherProtocol<input, narrowed, matcherType, selections, excluded>;
            }
            type GuardP<input, narrowed> = Matcher<input, narrowed>;
            type GuardExcludeP<input, narrowed, excluded> = Matcher<input, narrowed, 'default', None, excluded>;
            type MergeGuards<input, guard1, guard2> = [guard1, guard2] extends [
              GuardExcludeP<any, infer narrowed1, infer excluded1>,
              GuardExcludeP<any, infer narrowed2, infer excluded2>,
            ]
              ? GuardExcludeP<input, narrowed1 & narrowed2, excluded1 & excluded2>
              : never;
            type Chainable<p, omitted extends string = never> = p &
              Omit<
                {
                  optional<input>(): Chainable<p, omitted>;
                  and<input>(p2: any): Chainable<p, omitted>;
                  or<input>(p2: any): Chainable<p, omitted>;
                  select<input, k extends string>(key: k): Chainable<p, omitted>;
                },
                omitted
              >;
            type Wrapper<p, omitted extends string = never> = Chainable<p, omitted> &
              Omit<
                {
                  minLength<input, const min extends number>(
                    min: min,
                  ): Wrapper<
                    MergeGuards<input, p, GuardExcludeP<unknown, string, never>>,
                    omitted | 'minLength'
                  >;
                },
                omitted
              >;
            declare function when<input, predicate extends (value: input) => unknown>(
              predicate: predicate,
            ): GuardP<
              input,
              predicate extends (value: any) => value is infer narrowed ? narrowed : never
            >;
            declare function when<input, narrowed extends input, excluded>(
              predicate: (input: input) => input is narrowed,
            ): GuardExcludeP<input, narrowed, excluded>;
            declare function isString<T>(x: T | string): x is string;
            declare function wrap<pattern extends Matcher<any, any, any, any, any>>(
              pattern: pattern,
            ): Wrapper<pattern>;
            const wrapped: Wrapper<GuardP<unknown, string>, never> = wrap(when(isString));
            void wrapped;
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2020", strict: true, sortByFile: false);
}

