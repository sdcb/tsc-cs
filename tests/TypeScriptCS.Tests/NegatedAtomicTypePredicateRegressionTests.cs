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

    [Fact]
    public void NegatedBooleanPredicateFiltersBooleanInsideUnions()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            declare function isTrue(x: unknown): x is true;
            declare let withUndefined: boolean | undefined;
            declare let withNull: boolean | null;
            declare let withString: string | boolean;
            if (!isTrue(withUndefined)) {
              const a: false | undefined = withUndefined;
            }
            if (!isTrue(withNull)) {
              const b: false | null = withNull;
            }
            if (!isTrue(withString)) {
              const c: string | false = withString;
            }
            """));
    }

    [Fact]
    public void NegatedEnumPredicatePreservesRemainingMembersInMultiAndNegativeEnums()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            enum E { A, B, C }
            declare function isA(x: unknown): x is E.A;
            declare let value: E;
            declare let maybeValue: E | undefined;
            if (!isA(value)) {
              const remaining: E.B | E.C = value;
            }
            if (!isA(maybeValue)) {
              const remainingMaybe: E.B | E.C | undefined = maybeValue;
            }
            """));

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            enum E { A = -1, B = 0, C = 1 }
            declare function isB(x: unknown): x is E.B;
            declare let value: E;
            if (!isB(value)) {
              const remaining: E.A | E.C = value;
            }
            """));
    }

    [Fact]
    public void NegatedEnumPredicateDiagnosticPreservesMemberAndEnumDisplay()
    {
        var memberTarget = Assert.Single(TestCompiler.CompileDiagnostics("""
            enum E { A, B, C }
            declare function isA(x: unknown): x is E.A;
            declare let value: E;
            if (!isA(value)) {
              const bad: E.A = value;
            }
            """));
        Assert.Equal(2322, memberTarget.Code);
        Assert.Equal(
            "Type 'E.B | E.C' is not assignable to type 'E.A'.\n  Type 'E.B' is not assignable to type 'E.A'.",
            memberTarget.Message.Replace("\r\n", "\n", StringComparison.Ordinal));

        var primitiveTarget = Assert.Single(TestCompiler.CompileDiagnostics("""
            enum E { A, B, C }
            declare function isA(x: unknown): x is E.A;
            declare let value: E;
            if (!isA(value)) {
              const bad: string = value;
            }
            """));
        Assert.Equal(2322, primitiveTarget.Code);
        Assert.Equal(
            "Type 'E' is not assignable to type 'string'.\n  Type 'E' is not assignable to type 'string'.",
            primitiveTarget.Message.Replace("\r\n", "\n", StringComparison.Ordinal));
    }
}

