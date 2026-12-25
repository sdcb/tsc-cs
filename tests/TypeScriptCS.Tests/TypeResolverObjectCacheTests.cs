using TypeScriptCS.Diagnostics;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class TypeResolverObjectCacheTests
{
    [Fact]
    public void RepeatedSimpleObjectShapesReturnFreshTypesWithOwnSyntaxSpans()
    {
        const string source =
            "type First = { count: number; text: string };\n" +
            "type Second = { count: number; text: string };\n";
        var file = Parse(source, "shapes.ts");
        var first = (TypeAliasDeclarationSyntax)file.Statements[0];
        var second = (TypeAliasDeclarationSyntax)file.Statements[1];
        var firstSyntax = Assert.IsType<ObjectTypeSyntax>(first.Type);
        var secondSyntax = Assert.IsType<ObjectTypeSyntax>(second.Type);
        var resolver = new TypeResolver(
            file.Source,
            new DiagnosticBag(),
            new Dictionary<string, TypeSymbol>(),
            new Dictionary<string, ValueSymbol>());

        var firstType = Assert.IsType<ObjectType>(resolver.ResolveType(firstSyntax));
        var secondType = Assert.IsType<ObjectType>(resolver.ResolveType(secondSyntax));


        Assert.NotSame(firstType, secondType);
        Assert.Equal(2, firstType.Properties.Count);
        Assert.Equal(2, secondType.Properties.Count);
        Assert.Same(firstSyntax.Members[0], firstType.Properties[0].Declaration);
        Assert.Same(secondSyntax.Members[0], secondType.Properties[0].Declaration);
        Assert.NotEqual(firstType.Properties[0].NameSpan, secondType.Properties[0].NameSpan);
        Assert.Equal(firstType.Properties.Select(static item => item.Name), secondType.Properties.Select(static item => item.Name));
        Assert.All(firstType.Properties, static item => Assert.IsType<PrimitiveType>(item.Type));
    }

    [Fact]
    public void DuplicateSimplePropertiesStillReportDuplicateMemberDiagnostics()
    {
        const string source = "type Bad = { value: number; value: string };";

        var diagnostics = TestCompiler.CompileDiagnostics(source);

        Assert.Equal(2, diagnostics.Count(static item => item.Code == 2300));
    }

    [Fact]
    public void RepeatedDuplicateSimplePropertiesStillReportForEveryOccurrence()
    {
        const string source =
            "type FirstBad = { a: number; a: string };\n" +
            "type SecondBad = { a: number; a: string };\n";

        var diagnostics = TestCompiler.CompileDiagnostics(source);

        Assert.Equal(4, diagnostics.Count(static item => item.Code == 2300));
    }

    [Fact]
    public void CachedShapeDoesNotLeakAnotherAliasDisplayName()
    {
        const string source =
            "type Alias = { value: number };\n" +
            "const bad: { value: number } = { value: 'wrong' };\n";

        var diagnostics = TestCompiler.CompileDiagnostics(source);

        var diagnostic = Assert.Single(diagnostics, static item => item.Code == 2322);
        Assert.Contains("number", diagnostic.Message);
        Assert.DoesNotContain("Alias", diagnostic.Message);
    }

    private static SourceFileSyntax Parse(string source, string fileName)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, fileName), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return file;
    }
}
