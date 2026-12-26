namespace TypeScriptCS.Tests;

public sealed class ApparentTypeAugmentationRegressionTests
{
    [Fact]
    public void ExplicitModuleArrayInterfacesRemainDistinctFromBuiltinShorthand()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics("""
            export {};
            interface Array<T> { marker: T; }
            declare const value: Array<number>;
            const marker: number = value.marker;
            """));

        Assert.Empty(TestCompiler.CompileDiagnostics("""
            export {};
            interface ReadonlyArray<T> { marker: T; }
            declare const value: ReadonlyArray<number>;
            const marker: number = value.marker;
            """));
    }

    [Fact]
    public void GlobalScriptAugmentationsOverrideLibraryApparentMembers()
    {
        var objectDiagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            interface Object { toString(): number; }
            const value: string = ({}).toString();
            """));
        Assert.Equal(
            (2, 7, 2322, "Type 'number' is not assignable to type 'string'."),
            objectDiagnostic);

        var arrayDiagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            interface Array<T> { join(separator?: string): boolean; }
            const value: string = [1, 2].join(",");
            """));
        Assert.Equal(
            (2, 7, 2322, "Type 'boolean' is not assignable to type 'string'."),
            arrayDiagnostic);

        var stringDiagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions("""
            interface String { toUpperCase(): number; }
            const value: string = "a".toUpperCase();
            """));
        Assert.Equal(
            (2, 7, 2322, "Type 'number' is not assignable to type 'string'."),
            stringDiagnostic);
    }
}

