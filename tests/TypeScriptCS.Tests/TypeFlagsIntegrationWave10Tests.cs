using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;

namespace TypeScriptCS.Tests;

public sealed class TypeFlagsIntegrationWave10Tests
{
    [Fact]
    public void FlaggedIntersectionSourceRelatesToItsPrimitiveConstituent()
    {
        var brand = new ObjectType("Brand", () =>
        [
            new TsProperty(
                "__brand",
                new LiteralType(new ExpressionSyntaxValue("\"id\""), PrimitiveType.String),
                IsOptional: false,
                IsReadonly: true),
        ]);
        var branded = new IntersectionType([brand, PrimitiveType.String]);

        var flags = TypeFlagsClassifier.GetFlags(branded);

        Assert.Equal(TypeFlags.Intersection, flags);
        Assert.True(TypeFlagsClassifier.IsIntersection(flags));
        Assert.False(TypeFlagsClassifier.IsUnion(flags));
        Assert.True(TypeRelations.IsAssignableTo(branded, PrimitiveType.String));
        Assert.True(TypeRelations.IsAssignableTo(branded, brand));
        Assert.False(TypeRelations.IsAssignableTo(PrimitiveType.String, branded));
    }

    [Fact]
    public void CompilesBrandedPrimitiveIntersectionAsString()
    {
        const string source = """
            type Branded = string & { readonly __brand: 'id' };
            declare const branded: Branded;
            export const asString: string = branded;
            export const asObject: object = branded;
            export const bad: number = branded;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'Branded' is not assignable to type 'number'.", diagnostic.Message);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source)
    {
        const string config = """
            {
              "compilerOptions": {
                "target": "es2020",
                "strict": true,
                "noEmit": true,
                "skipDefaultLibCheck": true,
                "types": []
              },
              "files": ["index.ts"]
            }
            """;
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-typeflags-wave10", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory));
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.FilePath, StringComparer.Ordinal)
                .ThenBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

