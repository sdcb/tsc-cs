namespace TypeScriptCS.Tests;

public sealed class HeldoutV7OperatorAndTypeQueryTests
{
    [Fact]
    public void UnconstrainedTypeParameterRelationalComparisonsReportTs2365()
    {
        const string source = """
            function compare<T, U>(t: T, u: U) {
                let lt = t < u;
                let gt = t > u;
                let le = t <= u;
                let ge = t >= u;
                let eq = t == u;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            sortByFile: false);

        Assert.Equal(
            [
                (2, 14, 2365, "Operator '<' cannot be applied to types 'T' and 'U'."),
                (3, 14, 2365, "Operator '>' cannot be applied to types 'T' and 'U'."),
                (4, 14, 2365, "Operator '<=' cannot be applied to types 'T' and 'U'."),
                (5, 14, 2365, "Operator '>=' cannot be applied to types 'T' and 'U'."),
                (6, 14, 2367, "This comparison appears to be unintentional because the types 'T' and 'U' have no overlap."),
            ],
            diagnostics);
    }

    [Fact]
    public void TypeParameterComparableToPrimitiveConstraintStillChecksTypeParameterCarveOut()
    {
        const string source = """
            function constrained<T extends string, U extends string>(t: T, u: U) {
                let relation = t < u;
                let equality = t == u;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            sortByFile: false);

        Assert.Equal(
            [
                (2, 20, 2365, "Operator '<' cannot be applied to types 'T' and 'U'."),
                (3, 20, 2367, "This comparison appears to be unintentional because the types 'T' and 'U' have no overlap."),
            ],
            diagnostics);
    }

    [Fact]
    public void ValidRelationalComparisonsRemainAllowed()
    {
        const string source = """
            declare let a: {};
            declare let b: Object;
            function compareObjects<T, V extends T>(t: T, v: V) {
                let r1 = t < a;
                let r2 = a > t;
                let r3 = t <= b;
                let r4 = b >= t;
                let r5 = v < t;
                let r6 = t > v;
                let r7 = "x" < "y";
            }
            function compareNumbers<T extends number, U extends bigint>(t: T, u: U) {
                let r1 = t < u;
                let r2 = u >= t;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }

    [Fact]
    public void TypeQueryChecksTypeArgumentNamesAfterParsing()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            "var v: typeof A<B>",
            target: "es2015",
            sortByFile: false);

        Assert.Equal(
            [
                (1, 15, 2304, "Cannot find name 'A'."),
                (1, 17, 2304, "Cannot find name 'B'."),
            ],
            diagnostics);
    }

    [Fact]
    public void TypeQueryKeepsExistingMissingBaseNameBehaviorWhenTypeArgumentResolves()
    {
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            "type B = number;\nvar v: typeof A<B>",
            target: "es2015",
            sortByFile: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((2, 15, 2304, "Cannot find name 'A'."), diagnostic);
    }

    [Fact]
    public void TypeQueryAllowsResolvedGenericTypeArguments()
    {
        const string source = """
            declare function A<T>(x: T): T;
            interface B { x: string }
            var v: typeof A<B>;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }

    [Fact]
    public void QualifiedTypeQueryAlsoChecksTypeArgumentNames()
    {
        const string source = """
            declare namespace N { function A<T>(x: T): T; }
            var v: typeof N.A<B>
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            sortByFile: false);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((2, 19, 2304, "Cannot find name 'B'."), diagnostic);
    }
}

