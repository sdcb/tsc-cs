namespace TypeScriptCS.Tests;

public sealed class ExploratoryV9TypeDiagnosticsRegressionTests
{
    [Fact]
    public void ReportsNegativeFixedTupleIndexedAccessTypesWithOracleSpans()
    {
        var diagnostics = CompileCheck("""
            type Numeric = [string, number][-1];
            type Fractional = [string, number][-1.5];
            type StringKey = [string, number]["-1"];
            type Rest = [string, ...number[]][-1];
            type NonCanonical = [string, number]["-01"];
            type Union = ([string, number] | [boolean, string])[-1];
            """);

        var negative = diagnostics.Where(static diagnostic => diagnostic.Code == 2514).ToArray();
        Assert.Equal(
            [(1, 33, 2514), (2, 36, 2514), (3, 35, 2514)],
            negative.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.All(
            negative,
            static diagnostic => Assert.Equal(
                "A tuple type cannot be indexed with a negative value.",
                diagnostic.Message));
    }

    [Fact]
    public void ReportsNegativeFixedTupleElementAccessExpression()
    {
        var diagnostics = CompileCheck("""
            declare const strNumTuple: [string, number];
            var ele19 = strNumTuple[-1]
            """);

        var diagnostic = Assert.Single(diagnostics, static item => item.Code == 2514);
        Assert.Equal((2, 25, 2514), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("A tuple type cannot be indexed with a negative value.", diagnostic.Message);
    }

    [Fact]
    public void ContextuallyTypesIifeRestParametersFromSpreadTuple()
    {
        var diagnostics = CompileCheck("""
            declare const tuple: [number, name: string, boolean, value: number, string];
            const arrow = ((...args) => args)(...tuple);
            const functionExpression = (function (...args) { return args; })(...tuple);
            void [arrow, functionExpression];
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void LocalTypeAliasCapturesEnclosingFunctionTypeParameter()
    {
        var diagnostics = CompileCheck("""
            type MyExtract<T, U> = T extends U ? T : never;

            function foo<T>(a: T) {
              const b: Extract<any[], T> = 0 as any;
              a = b;

              const c: (any[] extends T ? any[] : never) = 0 as any;
              a = c;

              const d: MyExtract<any[], T> = 0 as any;
              a = d;

              type CustomType = any[] extends T ? any[] : never;
              const e: CustomType = 0 as any;
              a = e;
            }
            """);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void PreservesIndexSignatureParameterNamesAndReportsMissingIndexChains()
    {
        var diagnostics = CompileCheck("""
            interface Bar { b: string; }
            declare const fn: () => void;
            let numberMap: { [targetN: number]: Bar } = fn;
            let stringMap: { [keyName: string]: Bar } = fn;
            let both: { [first: number]: Bar; [second: string]: Bar } = fn;
            """);

        Assert.Equal(
            [
                (3, 5, 2322, "Type '() => void' is not assignable to type '{ [targetN: number]: Bar; }'.\n  Index signature for type 'number' is missing in type '() => void'."),
                (4, 5, 2322, "Type '() => void' is not assignable to type '{ [keyName: string]: Bar; }'.\n  Index signature for type 'string' is missing in type '() => void'."),
                (5, 5, 2322, "Type '() => void' is not assignable to type '{ [first: number]: Bar; [second: string]: Bar; }'.\n  Index signature for type 'number' is missing in type '() => void'."),
            ],
            diagnostics);
    }

    [Fact]
    public void AllowsAnyIndexValuesOnlyWhenTargetAlsoHasStringIndexSignature()
    {
        var diagnostics = CompileCheck("""
            declare const fn: () => void;
            declare const ctor: new () => { b: string };
            let stringAny: { [key: string]: any } = fn;
            let stringAnyCtor: { [key: string]: any } = ctor;
            let numberAny: { [index: number]: any } = fn;
            let both: { [s: string]: any; [n: number]: string } = fn;
            """);

        Assert.Equal(
            [
                (5, 5, 2322, "Type '() => void' is not assignable to type '{ [index: number]: any; }'.\n  Index signature for type 'number' is missing in type '() => void'."),
                (6, 5, 2322, "Type '() => void' is not assignable to type '{ [s: string]: any; [n: number]: string; }'.\n  Index signature for type 'number' is missing in type '() => void'."),
            ],
            diagnostics);
    }

    [Fact]
    public void ReportsCallSignatureFailureBeforeMissingIndexSignature()
    {
        var diagnostics = CompileCheck("""
            interface Bar { b: string; }
            declare const fn: () => void;
            let compatibleCall: { (): void; [n: number]: Bar } = fn;
            let incompatibleCall: { (): string; [n: number]: Bar } = fn;
            """);

        Assert.Equal(2, diagnostics.Length);
        Assert.Equal((3, 5, 2322), (diagnostics[0].Line, diagnostics[0].Column, diagnostics[0].Code));
        Assert.Contains("Index signature for type 'number' is missing in type '() => void'.", diagnostics[0].Message);
        Assert.Equal((4, 5, 2322), (diagnostics[1].Line, diagnostics[1].Column, diagnostics[1].Code));
        Assert.Contains("Type 'void' is not assignable to type 'string'.", diagnostics[1].Message);
        Assert.DoesNotContain("Index signature for type", diagnostics[1].Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: true,
            noErrorTruncation: true,
            sortByFile: false);
}

