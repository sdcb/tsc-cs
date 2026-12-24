namespace TypeScriptCS.Tests;

public sealed class RecursiveConditionalInstantiationRegressionTests
{
    [Fact]
    public void ReportsExcessiveDepthForRecursiveConditionalBranchReferences()
    {
        // Reduced from recursiveConditionalCrash4.ts. Both recursive branches are reached while
        // checking the alias declarations even though the aliases are never explicitly used.
        const string source = """
            type LengthDown<
              Str extends string,
              Length extends number | bigint,
              It
            > = It extends StrIter.Iterator
              ? StrIter.CutAt<Str, It> extends `${infer $Rest}`
                ? LengthDown<$Rest, Add<Length, StrIter.Value<It>>, It>
                : LengthDown<Str, Length, StrIter.Prev<It>>
              : Length;

            type Foo<T> = T extends unknown
              ? unknown extends `${infer $Rest}`
                ? Foo<T>
                : Foo<unknown>
              : unknown;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
                source,
                target: "es2015",
                sortByFile: false)
            .Where(static diagnostic => diagnostic.Code == 2589)
            .ToArray();

        Assert.Equal(
            [
                (8, 7, 2589, "Type instantiation is excessively deep and possibly infinite."),
                (14, 7, 2589, "Type instantiation is excessively deep and possibly infinite."),
            ],
            diagnostics);
    }

    [Fact]
    public void DoesNotReportExcessiveDepthForFiniteConditionalAliases()
    {
        const string source = """
            type Unwrap<T> = T extends Promise<infer U> ? U : T;
            type ElementOf<T> = T extends readonly (infer U)[] ? U : T;
            type Flatten<T> = T extends readonly (infer U)[] ? Flatten<U> : T;

            type AwaitedValue = Unwrap<Promise<'ok'>>;
            type Element = ElementOf<readonly number[]>;
            type Flat = Flatten<number[][][]>;

            declare const awaited: AwaitedValue;
            declare const element: Element;
            declare const flat: Flat;

            const awaitedOk: 'ok' = awaited;
            const elementOk: number = element;
            const flatOk: number = flat;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }
}
