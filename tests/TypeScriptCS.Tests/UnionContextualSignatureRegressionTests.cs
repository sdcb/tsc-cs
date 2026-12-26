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
