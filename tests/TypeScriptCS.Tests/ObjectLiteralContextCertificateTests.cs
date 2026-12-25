namespace TypeScriptCS.Tests;

public sealed class ObjectLiteralContextCertificateTests
{
    [Fact]
    public void ExactPlainLiteralShapesProduceNoDiagnostics()
    {
        const string source = """
            interface Item {
              readonly name: string;
              count: number;
              values: readonly number[];
              note?: string;
            }
            const name = 'hello';
            export const item: Item = {
              name,
              count: 1,
              values: [1, 2, 3],
              note: 'ready',
            };
            export const inline: { count: number; text: string } = { count: 2, text: 'ok' };
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void SuppressedPropertyMismatchRetainsWholeObjectDiagnosticAtVariable()
    {
        const string source = """
            const bad: { count: number; text: string } = { count: 'wrong', text: 'ok' };
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((1, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("not assignable to type '{ count: number; text: string; }'", diagnostic.Message);
        Assert.Contains("Types of property 'count' are incompatible.", diagnostic.Message);
        Assert.Contains("Type 'string' is not assignable to type 'number'.", diagnostic.Message);
    }

    [Fact]
    public void ExactOptionalPropertyTypesStillRejectExplicitUndefined()
    {
        const string source = """
            interface Target { count: number; text?: string }
            const text: string | undefined = undefined;
            const ok: Target = { count: 1 };
            const bad: Target = { count: 1, text };
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(
            source,
            strict: true,
            exactOptionalPropertyTypes: true));
        Assert.Equal((4, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("not assignable to type 'Target'", diagnostic.Message);
        Assert.Contains("Types of property 'text' are incompatible.", diagnostic.Message);
        Assert.Contains("Type 'undefined' is not assignable to type 'string'.", diagnostic.Message);
    }

    [Fact]
    public void MissingRequiredPropertyFallsBackToWholeObjectRelation()
    {
        const string source = """
            interface Target { count: number; text: string }
            const bad: Target = { count: 1 };
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((2, 7, 2741), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Property 'text' is missing in type '{ count: number; }' but required in type 'Target'.",
            diagnostic.Message);
    }

    [Fact]
    public void GenericAndIndexedTargetsKeepRelationPath()
    {
        const string source = """
            interface Box<T> { value: T; label: string }
            interface DictionaryLike { count: number; [key: string]: number }
            const box: Box<number> = { value: 1, label: 'ok' };
            const dictionary: DictionaryLike = { count: 1, text: 2 };
            const badBox: Box<number> = { value: 'bad', label: 'ok' };
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((5, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("not assignable to type 'Box<number>'", diagnostic.Message);
        Assert.Contains("Types of property 'value' are incompatible.", diagnostic.Message);
    }

    [Fact]
    public void ArrayLiteralMismatchFallsBackToWholeObjectRelation()
    {
        const string source = """
            interface Target { label: string; values: readonly number[] }
            const bad: Target = { label: 'ok', values: [1, 'wrong'] };
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((2, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Contains("not assignable to type 'Target'", diagnostic.Message);
        Assert.Contains("Types of property 'values' are incompatible.", diagnostic.Message);
    }
}
