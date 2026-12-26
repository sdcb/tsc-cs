namespace TypeScriptCS.Tests;

public sealed class NegatedAtomicTypePredicateRegressionTests
{
    [Fact]
    public void NegatedBooleanTypePredicateNarrowsFalseBranchToOppositeLiteral()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare function isTrue(x: unknown): x is true;
            declare let value: boolean;
            if (!isTrue(value)) {
              const narrowed: false = value;
            }
            """));

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare function isFalse(x: unknown): x is false;
            declare let value: boolean;
            if (!isFalse(value)) {
              const narrowed: true = value;
            }
            """));

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare function isTrue(x: unknown): x is true;
            declare let value: boolean;
            if (isTrue(value)) {
              const narrowed: true = value;
            }
            """));
    }

    [Fact]
    public void NegatedEnumTypePredicateRemovesAssertedMember()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            enum E { A, B }
            declare function isA(x: unknown): x is E.A;
            declare let value: E;
            if (!isA(value)) {
              const narrowed: E.B = value;
            }
            """));

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            enum E { A, B }
            declare function isB(x: unknown): x is E.B;
            declare let value: E;
            if (!isB(value)) {
              const narrowed: E.A = value;
            }
            """));
    }

    [Fact]
    public void NegatedPredicateUnionControlStillFiltersBooleanMember()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare function isBoolean(x: unknown): x is boolean;
            declare let value: string | boolean;
            if (!isBoolean(value)) {
              const narrowed: string = value;
            }
            """));
    }
}

