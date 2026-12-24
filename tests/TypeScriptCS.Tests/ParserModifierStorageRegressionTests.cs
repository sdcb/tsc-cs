using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ParserModifierStorageRegressionTests
{
    [Fact]
    public void PreservesModifierGrammarAndSyntaxAcrossInlineAndOverflowStorage()
    {
        const string source = """
            export default public abstract class C {
                public static readonly value = 1;
                public static readonly public duplicate = 2;
            }
            """;

        var (file, diagnostics) = Parse(source);

        Assert.Equal([(3, 28, 1028), (1, 16, 1044)], diagnostics);
        var declaration = Assert.IsType<ClassDeclarationSyntax>(Assert.Single(file.Statements));
        Assert.Equal(
            SyntaxModifiers.Export | SyntaxModifiers.Default | SyntaxModifiers.Public | SyntaxModifiers.Abstract,
            declaration.Modifiers);
        Assert.Equal(2, declaration.Members.Count);

        var first = Assert.IsType<PropertyDeclarationSyntax>(declaration.Members[0]);
        Assert.Equal(SyntaxModifiers.Public | SyntaxModifiers.Static | SyntaxModifiers.Readonly, first.Modifiers);
        Assert.Equal("value", first.Name.Value);

        var second = Assert.IsType<PropertyDeclarationSyntax>(declaration.Members[1]);
        Assert.Equal(SyntaxModifiers.Public | SyntaxModifiers.Static | SyntaxModifiers.Readonly, second.Modifiers);
        Assert.Equal("duplicate", second.Name.Value);
    }

    [Fact]
    public void KeepsKeywordNamedObjectLiteralMembersDistinctFromModifiers()
    {
        const string source = """
            const value = {
              public: 1,
              static: 2,
              async: 3,
              readonly() { return 4; },
              get item() { return 5; }
            };
            """;

        var (file, diagnostics) = Parse(source);

        Assert.Empty(diagnostics);
        var objectLiteral = Assert.IsType<ObjectLiteralExpressionSyntax>(
            Assert.IsType<VariableStatementSyntax>(Assert.Single(file.Statements))
                .DeclarationList.Declarations[0].Initializer);
        Assert.Equal(5, objectLiteral.Properties.Count);

        Assert.Equal("public", Assert.IsType<PropertyAssignmentSyntax>(objectLiteral.Properties[0]).Name.Value);
        Assert.Equal("static", Assert.IsType<PropertyAssignmentSyntax>(objectLiteral.Properties[1]).Name.Value);
        Assert.Equal("async", Assert.IsType<PropertyAssignmentSyntax>(objectLiteral.Properties[2]).Name.Value);
        var method = Assert.IsType<MethodDeclarationSyntax>(objectLiteral.Properties[3]);
        Assert.Equal(SyntaxModifiers.None, method.Modifiers);
        Assert.Equal("readonly", method.Name.Value);
        Assert.Equal("item", Assert.IsType<GetAccessorDeclarationSyntax>(objectLiteral.Properties[4]).Name.Value);
    }

    [Fact]
    public void PreservesExportAssignmentModifierFiltering()
    {
        Assert.Empty(ParseDiagnostics("export export default foo;"));
        Assert.Equal([(1, 24, 1030)], ParseDiagnostics("export default declare declare foo;"));
    }

    private static (SourceFileSyntax File, IReadOnlyList<(int Line, int Column, int Code)> Diagnostics) Parse(string source)
    {
        var sourceText = SourceText.FromString(source, "modifiers.ts");
        var bag = new DiagnosticBag();
        var file = Parser.ParseSourceFile(sourceText, bag);
        var diagnostics = bag.Diagnostics
            .Select(diagnostic =>
            {
                var position = sourceText.GetLinePosition(diagnostic.Span.Start);
                return (position.Line + 1, position.Character + 1, diagnostic.Code);
            })
            .ToArray();
        return (file, diagnostics);
    }

    private static IReadOnlyList<(int Line, int Column, int Code)> ParseDiagnostics(string source) =>
        Parse(source).Diagnostics;
}
