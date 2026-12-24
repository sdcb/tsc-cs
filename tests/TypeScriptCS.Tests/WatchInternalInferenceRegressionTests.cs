namespace TypeScriptCS.Tests;

public sealed class WatchInternalInferenceRegressionTests
{
    [Fact]
    public void FieldValuesWatchReturnResolvesTemplateConditionalsThroughStandardLibraryObjects()
    {
        var source = PathTypes + """

            type WatchInternal<TFieldValues> = (
              fieldNames?: InternalFieldName | InternalFieldName[],
              defaultValue?: Partial<TFieldValues>,
              isGlobal?: boolean,
            ) =>
              | FieldPathValue<FieldValues, InternalFieldName>
              | FieldPathValues<FieldValues, InternalFieldName[]>;

            type IsAny<T> = 0 extends 1 & T ? true : false;
            type AssertTrue<T extends true> = T;
            type SingleIsAny = AssertTrue<IsAny<FieldPathValue<FieldValues, InternalFieldName>>>;
            type WatchReturnIsAny = AssertTrue<IsAny<ReturnType<WatchInternal<{ a: string }>>>>;

            declare const watch: WatchInternal<{ a: string }>;
            const values: { a: string } = watch();
            const concrete: FieldPathValue<{ user: { name: string } }, "user.name"> = "name";
            const concreteText: string = concrete;
            void values;
            void concreteText;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2018"));
    }

    [Fact]
    public void ContextuallyTypedWatchInternalAcceptsInferredUnknownGenericCall()
    {
        var source = PathTypes + """

            type DeepPartial<T> = { [K in keyof T]?: DeepPartial<T[K]> };
            type WatchInternal<TFieldValues> = (
              fieldNames?: InternalFieldName | InternalFieldName[],
              defaultValue?: DeepPartial<TFieldValues>,
              isGlobal?: boolean,
            ) =>
              | FieldPathValue<FieldValues, InternalFieldName>
              | FieldPathValues<FieldValues, InternalFieldName[]>;

            declare function read(value: FieldValues | undefined): unknown;
            const generateWatchOutput = <T>(
              names: string | string[] | undefined,
              formValues?: FieldValues,
              isGlobal?: boolean,
              defaultValue?: DeepPartial<T> | unknown,
            ) => {
              if (typeof names === "string") {
                return read(formValues);
              }
              if (Array.isArray(names)) {
                return names.map((name) => read(formValues));
              }
              return formValues;
            };

            function setup<TFieldValues extends FieldValues>() {
              const getWatch: WatchInternal<TFieldValues> = (
                names,
                defaultValue,
                isGlobal,
              ) => {
                const formValues: TFieldValues | undefined = undefined;
                return generateWatchOutput(names, formValues, isGlobal, defaultValue);
              };
              return getWatch;
            }

            declare const watch: ReturnType<typeof setup<{ a: string }>>;
            const values: { a: string } = watch();
            void values;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2018"));
    }

    [Fact]
    public void TemplateLiteralInferenceRejectsNonMatchesAndPreservesConcretePaths()
    {
        const string source = """
            type Split<P extends string> =
              P extends `${infer K}.${infer R}` ? [K, R] : "no";
            type NumberPart<P extends string> =
              P extends `${infer N extends number}` ? N : "no";
            type PathValueImpl<T, P extends string> = T extends unknown
              ? P extends `${infer K}.${infer R}`
                ? K extends keyof T
                  ? PathValueImpl<T[K], R>
                  : never
                : P extends keyof T
                  ? T[P]
                  : never
              : never;

            declare const nested: Split<"a.b.c">;
            const nestedOk: ["a", "b.c"] = nested;
            declare const plain: Split<"abc">;
            const plainOk: "no" = plain;
            declare const broad: Split<string>;
            const broadOk: "no" = broad;
            declare const constrained: NumberPart<"123">;
            const constrainedOk: 123 = constrained;
            declare const rejected: NumberPart<"abc">;
            const rejectedOk: "no" = rejected;
            declare const concrete: PathValueImpl<{ user: { name: string } }, "user.name">;
            const concreteOk: string = concrete;

            const wrongSplit: [string, string] = plain;
            const wrongValue: number = concrete;
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source, target: "es2018");
        Assert.Equal([2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    private const string PathTypes = """
        type FieldValues = Record<string, any>;
        type InternalFieldName = string;
        type BrowserNativeObject = Date | RegExp | { [Symbol.toPrimitive]: unknown };
        type OpaqueType = { __opaque?: never };
        type Primitive = string | number | boolean | null | undefined | symbol | bigint;
        type ArrayKey = number;
        type Prev = [never, 0, 1, 2, 3, 4, 5, 6, 7, 8, ...0[]];
        type IsTuple<T extends ReadonlyArray<unknown>> =
          number extends T["length"] ? false : true;
        type TupleKeys<T extends ReadonlyArray<unknown>> = Exclude<keyof T, keyof unknown[]>;
        type IsEqual<T1, T2> = [T1] extends [T2]
          ? ([T2] extends [T1] ? true : false)
          : false;
        type AnyIsEqual<T1, T2> = T1 extends T2
          ? IsEqual<T1, T2> extends true
            ? true
            : never
          : never;

        type PathImpl<
          K extends string | number,
          V,
          TraversedTypes,
          D extends number = 9,
        > = V extends Primitive | BrowserNativeObject | OpaqueType
          ? `${K}`
          : true extends AnyIsEqual<TraversedTypes, V>
            ? `${K}`
            : `${K}` | `${K}.${PathInternal<V, TraversedTypes | V, Prev[D]>}`;

        type PathInternal<T, TraversedTypes = T, D extends number = 9> = [D] extends [never]
          ? never
          : T extends ReadonlyArray<infer V>
            ? IsTuple<T> extends true
              ? {
                  [K in TupleKeys<T>]-?: PathImpl<K & string, T[K], TraversedTypes, D>;
                }[TupleKeys<T>]
              : PathImpl<ArrayKey, V, TraversedTypes, D>
            : {
                [K in keyof T]-?: PathImpl<K & string, T[K], TraversedTypes, D>;
              }[keyof T];

        type Path<T> = T extends unknown ? PathInternal<T> : never;
        type PathValue<T, P extends Path<T>> = PathValueImpl<T, P>;
        type PathValueImpl<T, P extends string> = T extends unknown
          ? P extends `${infer K}.${infer R}`
            ? K extends keyof T
              ? undefined extends T[K]
                ? PathValueImpl<T[K], R> | undefined
                : PathValueImpl<T[K], R>
              : K extends `${ArrayKey}`
                ? T extends ReadonlyArray<infer V>
                  ?
                      | PathValueImpl<V, R>
                      | (TupleKeys<T> extends never ? Extract<V, undefined> : never)
                  : never
                : never
            : P extends keyof T
              ? T[P]
              : P extends `${ArrayKey}`
                ? T extends ReadonlyArray<infer V>
                  ? V
                  : T extends undefined
                    ? undefined
                    : never
                : never
          : never;

        type FieldPath<T extends FieldValues> = Path<T>;
        type FieldPathValue<
          TFieldValues extends FieldValues,
          TFieldPath extends FieldPath<TFieldValues>,
        > = PathValue<TFieldValues, TFieldPath>;
        type FieldPathValues<
          TFieldValues extends FieldValues,
          TPath extends FieldPath<TFieldValues>[] | readonly FieldPath<TFieldValues>[],
        > = {} & {
          [K in keyof TPath]: FieldPathValue<
            TFieldValues,
            TPath[K] & FieldPath<TFieldValues>
          >;
        };
        """;
}

