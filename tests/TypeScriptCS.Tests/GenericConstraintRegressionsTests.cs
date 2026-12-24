namespace TypeScriptCS.Tests;

public sealed class GenericConstraintRegressionsTests
{
    [Fact]
    public void NarrowsInferPlaceholderInsideConditionalTrueBranch()
    {
        const string source = """
            type Index<T extends number> = T;
            type ElementAt<path> = path extends readonly [infer head, ...infer tail]
              ? head extends number ? Index<head> : never
              : never;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }

    [Fact]
    public void IntersectionPreservesAssignableConstituentForConstraint()
    {
        const string source = """
            interface Base { readonly value: string; }
            type Brand = { readonly tag: true };
            type TakesBase<T extends Base> = T;
            type Branded = Base & Brand;
            type Result = TakesBase<Branded>;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void PolymorphicThisInsideTupleSatisfiesConstraint()
    {
        const string source = """
            interface Item { readonly value: string; }
            interface Pair<T extends readonly Item[]> { readonly items: T; }
            class Box implements Item {
              readonly value = "x";
              pair!: Pair<[this]>;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }
}
