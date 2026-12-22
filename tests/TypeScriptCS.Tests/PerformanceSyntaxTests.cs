using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class PerformanceSyntaxTests
{
    [Fact]
    public void ScannerRejectsNearMissKeywordPrefixesAndSuffixes()
    {
        foreach (var kind in Enum.GetValues<SyntaxKind>().Where(static kind => kind.IsKeyword()))
        {
            var keyword = kind.GetText();
            var changedLast = keyword[..^1] + (keyword[^1] == 'x' ? 'z' : 'x');
            Assert.Equal(SyntaxKind.Identifier, ScanSingleIdentifier(changedLast));
            Assert.Equal(SyntaxKind.Identifier, ScanSingleIdentifier(keyword + "x"));
        }
    }

    [Fact]
    public void ParserDoesNotLoseScannerDiagnosticsForBufferedLookahead()
    {
        var source = SourceText.FromString("const \"unterminated", "test.ts");
        var diagnostics = new DiagnosticBag();

        Parser.ParseSourceFile(source, diagnostics, isJsx: false);

        Assert.Contains(diagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1002);
    }

    [Fact]
    public void ParserPreservesOrderAcrossSmallAndOverflowingSyntaxLists()
    {
        var source = SourceText.FromString(
            "const a = 1, b = 2, c = 3, d = 4, e = 5;\n" +
            "const object = { a: 1, b: 2, c: 3, d: 4, e: 5 };\n" +
            "type Shape = { a: number; b: string; c: boolean; d: number; e: string };\n",
            "lists.ts");
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(source, diagnostics, isJsx: false);

        Assert.Empty(diagnostics.Diagnostics);
        var declarations = Assert.IsType<VariableStatementSyntax>(file.Statements[0]).DeclarationList.Declarations;
        Assert.Equal(["a", "b", "c", "d", "e"], declarations.Select(static item => item.Name.Value));
        var properties = Assert.IsType<ObjectLiteralExpressionSyntax>(
            Assert.IsType<VariableStatementSyntax>(file.Statements[1]).DeclarationList.Declarations[0].Initializer).Properties;
        Assert.Equal(["a", "b", "c", "d", "e"], properties.Select(static item => Assert.IsType<PropertyAssignmentSyntax>(item).Name.Value));
        var members = Assert.IsType<ObjectTypeSyntax>(Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[2]).Type).Members;
        Assert.Equal(["a", "b", "c", "d", "e"], members.Select(static item => Assert.IsType<PropertySignatureSyntax>(item).Name.Value));
    }

    [Fact]
    public void DecoratorStorageSurvivesCollectionWhileUndecoratedNodesStayEmpty()
    {
        var source = SourceText.FromString("@sealed class Box { value = 1; }", "decorators.ts");
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(source, diagnostics, isJsx: false);
        var declaration = Assert.IsType<ClassDeclarationSyntax>(Assert.Single(file.Statements));

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.True(declaration.HasDecorators);
        Assert.Equal("sealed", Assert.IsType<IdentifierExpressionSyntax>(Assert.Single(declaration.Decorators).Expression).Value);
        var member = Assert.Single(declaration.Members);
        Assert.False(member.HasDecorators);
        Assert.Empty(member.Decorators);
    }

    private static SyntaxKind ScanSingleIdentifier(string text)
    {
        var diagnostics = new DiagnosticBag();
        var scanner = new Scanner(SourceText.FromString(text), diagnostics);
        scanner.NextToken();
        Assert.Empty(diagnostics.Diagnostics);
        return scanner.Token.Kind;
    }
}
