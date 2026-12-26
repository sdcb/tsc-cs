namespace TypeScriptCS.Tests;

public sealed class TaggedTemplateObjectCandidatePrototypeTests
{
    [Fact]
    public void InlineObjectSubstitutionsAreCombinedBeforeCommonSupertypeSelection()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(s: TemplateStringsArray, x: T, y: T): T;
            const v = tag`${{ v: 1 }}${{ v: 2 }}`;
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(s: TemplateStringsArray, x: T, y: T): T;
            const v = tag`${{ a: { v: 1 } }}${{ a: { v: 2 } }}`;
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(s: TemplateStringsArray, x: T, y: T): T;
            const v = tag`${({ v: 1 } as const)}${({ v: 2 } as const)}`;
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(s: TemplateStringsArray, x: T, y: T): T;
            const v = tag`${{ a: 1 }}${{ b: 2 }}`;
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(s: TemplateStringsArray, x: T, y: T): T;
            const a = { v: 1 } as const;
            const v = tag`${{ v: 2 }}${a}`;
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(s: TemplateStringsArray, x: T, y: T): T;
            const a = { v: 1 } as const;
            const v = tag`${a}${{ v: 2 }}`;
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T extends { v: 1 }>(s: TemplateStringsArray, x: T, y: T): T;
            tag`${{ v: 1 }}${{ v: 1 }}`;
            """));
    }

    [Fact]
    public void ObjectAndLiteralControlsKeepExistingInferenceBehavior()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(s: TemplateStringsArray, x: T, y: T): T;
            const v = tag`${{ v: 1 }}${{ v: 1 }}`;
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(s: TemplateStringsArray, x: T, y: T): T;
            const v = tag`${[1]}${[2]}`;
            """));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(s: TemplateStringsArray, x: T, y: T): T;
            const v: 1 | 2 = tag`${1}${2}`;
            """));

        var narrow = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(s: TemplateStringsArray, x: T, y: T): T;
            const v: 1 = tag`${1}${2}`;
            """));
        Assert.Equal((2, 7, 2322), (narrow.Line, narrow.Column, narrow.Code));
        Assert.Contains("1 | 2", narrow.Message);

        var variables = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(s: TemplateStringsArray, x: T, y: T): T;
            const a = { v: 1 } as const;
            const b = { v: 2 } as const;
            const v = tag`${a}${b}`;
            """));
        Assert.Equal((4, 21, 2345), (variables.Line, variables.Column, variables.Code));
        Assert.Contains("not assignable", variables.Message);

        var widenedReturn = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(s: TemplateStringsArray, x: T, y: T): T;
            const r = tag`${{ v: 1 }}${{ v: 2 }}`;
            const check: string = r;
            """));
        Assert.Equal((3, 7, 2322), (widenedReturn.Line, widenedReturn.Column, widenedReturn.Code));
        Assert.Contains("{ v: number; }", widenedReturn.Message);
        Assert.DoesNotContain("1 | 2", widenedReturn.Message);

        var constReturn = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            declare function tag<T>(s: TemplateStringsArray, x: T, y: T): T;
            const r = tag`${({ v: 1 } as const)}${({ v: 2 } as const)}`;
            const check: string = r;
            """));
        Assert.Equal((3, 7, 2322), (constReturn.Line, constReturn.Column, constReturn.Code));
        Assert.Contains("{ readonly v: 1; } | { readonly v: 2; }", constReturn.Message);
    }

    [Fact]
    public void ConstAssertedObjectVariablesKeepReadonlyLiteralPropertyTypes()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            const direct = { v: 1 } as const;
            const nested = { inner: { v: 2 } } as const;
            const tuple = [{ v: 3 } as const] as const;
            const one: 1 = direct.v;
            const two: 2 = nested.inner.v;
            const three: 3 = tuple[0].v;
            """));

        var readonlyAssignment = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            const direct = { v: 1 } as const;
            direct.v = 2;
            """));
        Assert.Equal(2540, readonlyAssignment.Code);
    }
}

