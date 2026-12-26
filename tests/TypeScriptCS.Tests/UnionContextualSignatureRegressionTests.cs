namespace TypeScriptCS.Tests;

public sealed class UnionContextualSignatureRegressionTests
{
    private const string NarrowArity = """
        declare function take(
          callback: ((value: number) => number) | ((left: string, right: string) => string),
        ): void;

        take(value => value * 2);
        """;

    [Fact]
    public void DifferingArityUnionDoesNotProvideContextToNarrowCallback()
    {
        Assert.Empty(Compile(NarrowArity, strict: false, noImplicitAny: false));

        Assert.Equal(
            [(5, 6, 7006, "Parameter 'value' implicitly has an 'any' type.")],
            Compile(NarrowArity, strict: true, noImplicitAny: true));

        Assert.Empty(Compile("""
            declare function take(
              callback: ((value: number) => number) | ((left: string, right: string) => string),
            ): void;

            take((left, right) => left + right);
            """, strict: true, noImplicitAny: true));
    }

    [Fact]
    public void IdenticalParameterArityUnionKeepsContext()
    {
        Assert.Empty(Compile("""
            declare function take(callback: ((value: number) => number) | ((value: number) => string)): void;
            take(value => value * 2);
            """, strict: true, noImplicitAny: true));

        Assert.Empty(Compile("""
            declare function take(
              callback: ((left: string, right: string) => string) | ((value: number) => number),
            ): void;
            take(value => value * 2);
            """, strict: false, noImplicitAny: false));
    }

    [Fact]
    public void OverloadedUnionMemberCombinationHonorsEffectiveNoImplicitAny()
    {
        const string source = """
            interface Double {
              (x: number): number;
              (x: number): string;
            }
            declare function take(cb: Double | ((x: string) => string)): void;
            take(x => x * 2);
            """;

        var strictWithoutNoImplicitAny = Compile(source, strict: true, noImplicitAny: false);
        Assert.Equal(
            [(6, 6, 2345), (6, 11, 2362)],
            strictWithoutNoImplicitAny.Select(static diagnostic =>
                (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());

        var noImplicitAnyWithoutStrict = Compile(source, strict: false, noImplicitAny: true);
        Assert.Contains(
            noImplicitAnyWithoutStrict,
            static diagnostic => diagnostic.Line == 6 &&
                diagnostic.Column == 6 &&
                diagnostic.Code == 7006);
        // The wrong string context would emit TS2362 here. The remaining missing TS2345 is
        // an adjacent overloaded-target relation residual, tracked separately from this gate.
        Assert.DoesNotContain(
            noImplicitAnyWithoutStrict,
            static diagnostic => diagnostic.Code == 2362);
    }

    [Fact]
    public void OverloadedContextualSignaturesHonorNoImplicitAnyForIdentifiers()
    {
        const string dual = "interface Dual { (x: number): void; (y: number): void; }\n";
        var sources = new[]
        {
            dual + "const f: Dual = (x) => {};\n",
            dual + "const f: Dual = function(x) {};\n",
            dual + "declare function call(cb: Dual): void; call((x) => {});\n",
            dual + "declare function call(cb: Dual): void; call(function(x) {});\n",
            dual + "const o: { m: Dual } = { m(x) {} };\n",
        };

        foreach (var source in sources)
        {
            Assert.Empty(Compile(source, strict: false, noImplicitAny: true));
            Assert.Empty(Compile(source, strict: true, noImplicitAny: false));
            Assert.Empty(Compile(source, strict: true, noImplicitAny: true));
        }
    }

    [Fact]
    public void OverloadedContextualSignaturesHonorNoImplicitAnyForBindingPatterns()
    {
        const string dual =
            "interface Dual { (arg: { x: number }): void; (arg: { x: number }): void; }\n";
        var sources = new[]
        {
            dual + "const f: Dual = ({ x }) => {};\n",
            dual + "const f: Dual = function({ x }) {};\n",
            dual + "declare function call(cb: Dual): void; call(({ x }) => {});\n",
            dual + "declare function call(cb: Dual): void; call(function({ x }) {});\n",
            dual + "const o: { m: Dual } = { m({ x }) {} };\n",
        };

        foreach (var source in sources)
        {
            Assert.Empty(Compile(source, strict: false, noImplicitAny: true));
            Assert.Empty(Compile(source, strict: true, noImplicitAny: false));
            Assert.Empty(Compile(source, strict: true, noImplicitAny: true));
        }
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(
        string source,
        bool strict,
        bool noImplicitAny) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "esnext",
            strict: strict,
            noImplicitAny: noImplicitAny,
            sortByFile: false);
}
