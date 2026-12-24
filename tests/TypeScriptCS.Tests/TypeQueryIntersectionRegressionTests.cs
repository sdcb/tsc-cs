namespace TypeScriptCS.Tests;

public sealed class TypeQueryIntersectionRegressionTests
{
    [Fact]
    public void QualifiedTypeQueryResolvesPropertyFromIntersectionMember()
    {
        const string source = """
            interface FormState<T> {
                dirtyFields: Partial<Record<keyof T, boolean>>;
            }
            declare let formState: FormState<{ a: number }> & { values?: { a: number }; name?: string };
            type TopLevel = typeof formState.dirtyFields;
            const topLevelValue: TopLevel = { a: true };
            function inspect(formState: FormState<{ a: number }> & { values?: { a: number }; name?: string }) {
                type Local = typeof formState.dirtyFields;
                const localValue: Local = { a: true };
                return [topLevelValue, localValue];
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void QualifiedTypeQueryIntersectsRepeatedIntersectionProperties()
    {
        const string source = """
            declare let sample: { value: string | number; flag?: string } & { value: string; flag: string };
            type Value = typeof sample.value;
            type Flag = typeof sample.flag;
            const value: Value = "ok";
            const flag: Flag = "ok";
            const badValue: Value = 1;
            const badFlag: Flag = undefined;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);
        Assert.Equal(
            [
                (6, 7, 2322),
                (7, 7, 2322),
            ],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)));
    }

    [Fact]
    public void QualifiedTypeQueryPreservesOptionalityOnlyWhenAllIntersectionPropertiesAreOptional()
    {
        const string source = """
            declare let optional: { value?: string } & { other: number };
            declare let bothOptional: { value?: string } & { value?: string };
            type OptionalValue = typeof optional.value;
            type BothOptionalValue = typeof bothOptional.value;
            const optionalUndefined: OptionalValue = undefined;
            const optionalString: OptionalValue = "ok";
            const bothOptionalUndefined: BothOptionalValue = undefined;
            const badOptional: OptionalValue = 1;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);
        Assert.Equal(
            [(8, 7, 2322)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)));
    }

    [Fact]
    public void QualifiedTypeQueryStillReportsMissingIntersectionProperty()
    {
        const string source = """
            declare let sample: { value: string } & { other: number };
            type Missing = typeof sample.missing;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((2, 2339), (diagnostic.Line, diagnostic.Code));
        Assert.Equal(
            "Property 'missing' does not exist on type '{ value: string; } & { other: number; }'.",
            diagnostic.Message);
    }
}

