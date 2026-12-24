namespace TypeScriptCS.Tests;

public sealed class HeldoutV7MappedTupleRelationTests
{
    [Fact]
    public void AcceptsHomomorphicMappedTupleRestAndGenericRestArguments()
    {
        const string source = """
            type Box<T> = { value: T };
            type Boxified<T> = { [P in keyof T]: Box<T[P]> };

            declare function unboxify<T>(x: Boxified<T>): T;
            declare let x10: [Box<number>, Box<string>, ...Box<boolean>[]];
            let y10 = unboxify(x10);

            declare function nonpartial<T>(x: Partial<T>): T;
            declare let x20: [number | undefined, string?, ...boolean[]];
            let y20 = nonpartial(x20);

            type __Awaited<T> = T extends PromiseLike<infer U> ? U : T;
            type Awaitified<T> = { [P in keyof T]: __Awaited<T[P]> };
            declare function all<T extends any[]>(...values: T): Promise<Awaitified<T>>;

            function f1(a: number, b: Promise<number>, c: string[], d: Promise<string[]>) {
                let x1 = all(a);
                let x2 = all(a, b);
                let x3 = all(a, b, c);
                let x4 = all(a, b, c, d);
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: true,
            sortByFile: false);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void PreservesOptionalAndRestPositionsAcrossMappedTupleRelations()
    {
        const string source = """
            type Box<T> = { value: T };
            type Boxified<T> = { [P in keyof T]: Box<T[P]> };
            type P0 = Partial<[number | undefined, string?, ...boolean[]]>;
            type R0 = Required<[number | undefined, string?, ...boolean[]]>;
            type B0 = Boxified<[number, string?, ...boolean[]]>;
            type RA = Required<(string | undefined)[]>;
            type PA = Partial<string[]>;

            declare let empty: [];
            declare let one: [undefined];
            declare let partialRest: [undefined, "x", true];
            let pEmpty: P0 = empty;
            let pOne: P0 = one;
            let pRest: P0 = partialRest;

            declare let requiredRest: [undefined, "x", true, false];
            let rRest: R0 = requiredRest;

            declare let optionalBoxed: [Box<number>, Box<string>?, ...Box<boolean>[]];
            let bRest: B0 = optionalBoxed;

            declare let requiredArray: RA;
            declare let partialArray: PA;
            let strings: string[] = requiredArray;
            let maybeStrings: (string | undefined)[] = partialArray;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: true,
            sortByFile: false);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void RejectsIncompatibleMappedTupleRestPayloads()
    {
        const string source = """
            type Box<T> = { value: T };
            type Boxified<T> = { [P in keyof T]: Box<T[P]> };
            type P0 = Partial<[number | undefined, string?, ...boolean[]]>;
            type R0 = Required<[number | undefined, string?, ...boolean[]]>;
            type B0 = Boxified<[number, string?, ...boolean[]]>;

            declare let badPartial: [undefined, "x", 3];
            let pBad: P0 = badPartial;

            declare let badRequiredSecond: [undefined, undefined];
            let rBadSecond: R0 = badRequiredSecond;

            declare let badRequiredRest: [undefined, "x", 3];
            let rBadRest: R0 = badRequiredRest;

            declare let badBoxed: [Box<number>, string, ...Box<boolean>[]];
            let bBad: B0 = badBoxed;

            declare let partialArray: Partial<string[]>;
            let badArray: string[] = partialArray;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: true,
            sortByFile: false);

        Assert.Equal([2322, 2322, 2322, 2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }

    [Fact]
    public void RejectsWrongPositionalArgumentInArrayConstrainedGenericRest()
    {
        const string source = """
            declare function take<T extends any[]>(...values: T): T;

            let good: [number, string] = take(1, "x");
            let returned = take(1, 2);
            let bad: [number, string] = returned;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: true,
            sortByFile: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((5, 5, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
    }
}
