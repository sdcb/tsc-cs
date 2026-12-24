namespace TypeScriptCS.Tests;

public sealed class HeldoutV8MappedTypeRelationRegressionTests
{
    [Fact]
    public void RejectsAssignmentsToGenericMappedIntersectionIndexedAccess()
    {
        const string source = """
            type Errors<T> = { [P in keyof T]: string | undefined } & {all: string | undefined};
            function foo<T>() {
                let obj!: Errors<T>
                let x!: keyof T;
                obj[x] = undefined;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: true,
            noErrorTruncation: true,
            sortByFile: false);

        Assert.Equal(
            [(5, 5, 2322, "Type 'undefined' is not assignable to type 'Errors<T>[keyof T]'.")],
            diagnostics);
    }

    [Fact]
    public void ContextualizesNegatedMappedConstraintWithoutSpuriousImplicitAny()
    {
        const string source = """
            type Tags<D extends string, P> = P extends Record<D, infer X> ? X : never;

            declare const typeTags: <I>() => <
              P extends {
                readonly [Tag in Tags<"_tag", I> & string]: (
                  _: Extract<I, { readonly _tag: Tag }>,
                ) => any;
              } & { readonly [Tag in Exclude<keyof P, Tags<"_tag", I>>]: never },
            >(
              fields: P,
            ) => unknown;

            type Value = { _tag: "A"; a: number } | { _tag: "B"; b: number };
            const matcher = typeTags<Value>();

            matcher({
              A: (_) => _.a,
              B: (_) => "fail",
            });

            matcher({
              A: (_) => _.a,
              B: (_) => "fail",
              C: (_) => "fail",
            });
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: true,
            noErrorTruncation: true,
            sortByFile: false);

        Assert.Equal(
            [
                (24, 3, 2322, "Type '(_: any) => string' is not assignable to type 'never'."),
                (24, 7, 7006, "Parameter '_' implicitly has an 'any' type."),
            ],
            diagnostics);
    }
}
