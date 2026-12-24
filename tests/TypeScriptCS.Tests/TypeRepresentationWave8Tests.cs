using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class TypeRepresentationWave8Tests
{
    [Fact]
    public void RelatesRestArrayParametersByElementType()
    {
        const string source = """
            type GenericFunction = <M>(mask: M) => number;
            const anyRest = (...args: any[]) => 1;
            const assigned: GenericFunction = anyRest;
            const narrowRest: GenericFunction = (...args: number[]) => 1;
            type RestTarget = (...args: any[]) => number;
            const concreteSource: RestTarget = (mask: { value: number }) => mask.value;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'M' is not assignable to type 'number'.", diagnostic.Message);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source);
}
