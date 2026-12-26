using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ParserRecoveryTests
{
    [Fact]
    public void ReportsUnterminatedCommentAtEndOfFileOnly()
    {
        const string text = "// trailing comment\na.public /*";
        var (source, diagnostics, _) = Parse(text);

        var diagnostic = Assert.Single(diagnostics.Diagnostics);
        Assert.Equal(1010, diagnostic.Code);
        Assert.Equal("'*/' expected.", diagnostic.Message);
        Assert.Equal(new LinePosition(1, 11), source.GetLinePosition(diagnostic.Span.Start));
        Assert.Equal(0, diagnostic.Span.Length);
    }

    [Fact]
    public void ParsesTemplateAfterComparisonWithoutUnterminatedDiagnostic()
    {
        const string text = """
            function uniqueID_54790_2(id: string | number, seenIDs: object) {
              id = "a";
              for (let i = 1; i < 3; i++) {
                const newID = `${id}`;
                if (newID in seenIDs) {
                }
              }
            }
            """;
        var (_, diagnostics, file) = Parse(text);

        Assert.Empty(diagnostics.Diagnostics);
        var function = Assert.IsType<FunctionDeclarationSyntax>(Assert.Single(file.Statements));
        var loop = Assert.IsType<ForStatementSyntax>(function.Body!.Statements[1]);
        var block = Assert.IsType<BlockSyntax>(loop.Statement);
        var variable = Assert.IsType<VariableStatementSyntax>(block.Statements[0]);
        var template = Assert.IsType<TemplateExpressionSyntax>(variable.DeclarationList.Declarations[0].Initializer);
        Assert.Equal(SyntaxKind.TemplateTail, Assert.Single(template.Spans).Literal.Kind);
    }

    [Theory]
    [InlineData("0b00_", new[] { 6188 }, new[] { 5 })]
    [InlineData("0b_110", new[] { 6188 }, new[] { 3 })]
    [InlineData("0_B0101", new[] { 6188, 1351 }, new[] { 2, 3 })]
    [InlineData("0b01__11", new[] { 6189 }, new[] { 6 })]
    [InlineData("0B0110_0110__", new[] { 6189 }, new[] { 13 })]
    [InlineData("0b___0111010_0101_1", new[] { 6188, 6188, 6188 }, new[] { 3, 4, 5 })]
    public void ReportsNumericSeparatorDiagnosticsAtOraclePositions(string text, int[] codes, int[] columns)
    {
        var (source, diagnostics, _) = Parse(text);

        Assert.Equal(codes, diagnostics.Diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        var positions = diagnostics.Diagnostics.Select(diagnostic => source.GetLinePosition(diagnostic.Span.Start)).ToArray();
        Assert.All(positions, static position => Assert.Equal(0, position.Line));
        Assert.Equal(columns, positions.Select(static position => position.Character + 1).ToArray());
        var expectedLengths = codes.Length == 2 ? new[] { 1, 5 } : Enumerable.Repeat(1, codes.Length).ToArray();
        Assert.Equal(expectedLengths, diagnostics.Diagnostics.Select(static diagnostic => diagnostic.Span.Length).ToArray());
    }

    [Theory]
    [InlineData("0b00_11;")]
    [InlineData("0B0_1;")]
    [InlineData("0b1100_0011;")]
    [InlineData("0B0_11_0101;")]
    [InlineData("1_000;")]
    [InlineData("0x1_F;")]
    [InlineData("0o7_1;")]
    public void AcceptsValidNumericSeparators(string text)
    {
        var (_, diagnostics, _) = Parse(text);

        Assert.Empty(diagnostics.Diagnostics);
    }

    [Theory]
    [InlineData("const a = 08;", new[] { 1489 }, new[] { 11 }, new[] { 2 })]
    [InlineData("const a = 08_1;", new[] { 1489, 1005 }, new[] { 11, 13 }, new[] { 2, 2 })]
    [InlineData("const a = 0123;", new[] { 1121 }, new[] { 11 }, new[] { 4 })]
    [InlineData("const a = 00000123;", new[] { 1121 }, new[] { 11 }, new[] { 8 })]
    [InlineData("const a = -0123;", new[] { 1121 }, new[] { 11 }, new[] { 5 })]
    [InlineData("const a = 1e2n;", new[] { 1352 }, new[] { 11 }, new[] { 4 })]
    [InlineData("const a = 1.0n;", new[] { 1353 }, new[] { 11 }, new[] { 4 })]
    [InlineData("const a = 1e2n3;", new[] { 1351 }, new[] { 14 }, new[] { 2 })]
    [InlineData("const a = 0_1n;", new[] { 6188 }, new[] { 12 }, new[] { 1 })]
    public void ReportsOracleLeadingZeroAndBigIntSuffixDiagnostics(
        string text,
        int[] expectedCodes,
        int[] expectedColumns,
        int[] expectedLengths)
    {
        var (source, diagnostics, _) = Parse(text);

        Assert.Equal(expectedCodes, diagnostics.Diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        var positions = diagnostics.Diagnostics.Select(diagnostic => source.GetLinePosition(diagnostic.Span.Start)).ToArray();
        Assert.All(positions, static position => Assert.Equal(0, position.Line));
        Assert.Equal(expectedColumns, positions.Select(static position => position.Character + 1).ToArray());
        Assert.Equal(expectedLengths, diagnostics.Diagnostics.Select(static diagnostic => diagnostic.Span.Length).ToArray());
    }

    [Theory]
    [InlineData("const a = 0n;")]
    [InlineData("const a = 0x1n;")]
    [InlineData("const a = 1_0n;")]
    [InlineData("const a = 0o12;")]
    [InlineData("const a = 1e2_3;")]
    [InlineData("const a = 1_0.5;")]
    public void AcceptsValidLeadingZeroAndBigIntForms(string text)
    {
        var (_, diagnostics, _) = Parse(text);

        Assert.Empty(diagnostics.Diagnostics);
    }

    [Fact]
    public void ReportsMissingElementAccessArgumentForObjectCreationArrayLiteral()
    {
        var (source, diagnostics, file) = Parse("new Foo[];");

        AssertSingleDiagnostic(source, diagnostics, 1011, 1, 9, "An element access expression should take an argument.", 0);
        var statement = Assert.IsType<ExpressionStatementSyntax>(Assert.Single(file.Statements));
        var creation = Assert.IsType<NewExpressionSyntax>(statement.Expression);
        Assert.Empty(creation.Arguments);
        var elementAccess = Assert.IsType<ElementAccessExpressionSyntax>(creation.Expression);
        Assert.Equal("Foo", Assert.IsType<IdentifierExpressionSyntax>(elementAccess.Expression).Value);
        Assert.IsType<OmittedExpressionSyntax>(elementAccess.ArgumentExpression);
    }

    [Fact]
    public void ReportsExpressionExpectedForEmptyParenthesizedExpression()
    {
        var (source, diagnostics, file) = Parse("function getObj() {\n   ().toString();\n}");

        AssertSingleDiagnostic(source, diagnostics, 1109, 2, 5, "Expression expected.", 1);
        var function = Assert.IsType<FunctionDeclarationSyntax>(Assert.Single(file.Statements));
        var statement = Assert.IsType<ExpressionStatementSyntax>(Assert.Single(function.Body!.Statements));
        var call = Assert.IsType<CallExpressionSyntax>(statement.Expression);
        var access = Assert.IsType<PropertyAccessExpressionSyntax>(call.Expression);
        var parenthesized = Assert.IsType<ParenthesizedExpressionSyntax>(access.Expression);
        Assert.IsType<OmittedExpressionSyntax>(parenthesized.Expression);
    }

    [Fact]
    public void ReportsExpressionExpectedBeforeReturnInBlock()
    {
        var (source, diagnostics, _) = Parse("function f() {\n    1 + \n    return;\n}");

        AssertSingleDiagnostic(source, diagnostics, 1109, 3, 5, "Expression expected.", 6);
    }

    [Fact]
    public void ReportsExpressionExpectedInSwitchClauses()
    {
        var text = "switch (e) {\n    case 1:\n       1 + \n    case 2:\n       1 + \n    default:\n}";
        var (source, diagnostics, _) = Parse(text);

        Assert.Collection(
            diagnostics.Diagnostics,
            diagnostic => AssertDiagnostic(source, diagnostic, 1109, 4, 5, "Expression expected.", 4),
            diagnostic => AssertDiagnostic(source, diagnostic, 1109, 6, 5, "Expression expected.", 7));
    }

    [Fact]
    public void ReportsExpressionExpectedOnceForUnclosedIfCondition()
    {
        var text = "class Foo {\n  f1() {\n    if (\n  }\n  f2() {\n  }\n  f3() {\n  }\n}";
        var (source, diagnostics, file) = Parse(text);

        AssertSingleDiagnostic(source, diagnostics, 1109, 4, 3, "Expression expected.", 1);
        var declaration = Assert.IsType<ClassDeclarationSyntax>(Assert.Single(file.Statements));
        Assert.Equal(3, declaration.Members.Count);
    }

    [Fact]
    public void RecoversArgumentListAtEnclosingReturnStatement()
    {
        var (source, diagnostics, file) = Parse("function foo() {\n   bar(\n   return x;\n}");

        AssertSingleDiagnostic(source, diagnostics, 1135, 3, 4, "Argument expression expected.", 6);
        var function = Assert.IsType<FunctionDeclarationSyntax>(Assert.Single(file.Statements));
        Assert.Equal(2, function.Body!.Statements.Count);
        Assert.IsType<ExpressionStatementSyntax>(function.Body.Statements[0]);
        Assert.IsType<ReturnStatementSyntax>(function.Body.Statements[1]);
    }

    [Fact]
    public void ReportsSingleMissingGreaterThanForUnterminatedGeneric()
    {
        var text = " interface IQService {\n        all(promises: IPromise < any > []): IPromise<";
        var (source, diagnostics, _) = Parse(text);

        AssertSingleDiagnostic(source, diagnostics, 1005, 2, 54, "'>' expected.", 0);
    }

    [Fact]
    public void RecoversNestedClassAsTopLevelDeclaration()
    {
        var text = "class C {\n\nclass D {\n}";
        var (source, diagnostics, file) = Parse(text);

        AssertSingleDiagnostic(source, diagnostics, 1068, 3, 1, "Unexpected token. A constructor, method, accessor, or property was expected.", 5);
        Assert.Equal(2, file.Statements.Count);
        var outer = Assert.IsType<ClassDeclarationSyntax>(file.Statements[0]);
        var inner = Assert.IsType<ClassDeclarationSyntax>(file.Statements[1]);
        Assert.Equal("C", outer.Name?.Value);
        Assert.Empty(outer.Members);
        Assert.Equal("D", inner.Name?.Value);
        Assert.Empty(inner.Members);
    }

    [Fact]
    public void ReportsEmptyExtendsListAndUsesFollowingBracesAsClassBody()
    {
        var (source, diagnostics, file) = Parse("class C extends {\n}");

        AssertSingleDiagnostic(source, diagnostics, 1097, 1, 16, "'extends' list cannot be empty.", 0);
        var declaration = Assert.IsType<ClassDeclarationSyntax>(Assert.Single(file.Statements));
        Assert.Equal("C", declaration.Name?.Value);
        Assert.Empty(declaration.HeritageClauses[0].Types);
        Assert.Empty(declaration.Members);
    }

    [Fact]
    public void ReportsEmptyImplementsListAndUsesFollowingBracesAsClassBody()
    {
        var (source, diagnostics, file) = Parse("class C implements {\n}");

        AssertSingleDiagnostic(source, diagnostics, 1097, 1, 19, "'implements' list cannot be empty.", 0);
        var declaration = Assert.IsType<ClassDeclarationSyntax>(Assert.Single(file.Statements));
        Assert.Empty(declaration.Members);
    }

    [Fact]
    public void ReportsTrailingVariableCommaAndParsesTopLevelReturn()
    {
        var (source, diagnostics, file) = Parse("var a,\nreturn;");

        var diagnostic = Assert.Single(diagnostics.Diagnostics);
        AssertDiagnostic(source, diagnostic, 1009, 1, 6, "Trailing comma not allowed.", 1);
        Assert.Equal(2, file.Statements.Count);
        var declaration = Assert.IsType<VariableStatementSyntax>(file.Statements[0]);
        Assert.Equal("a", Assert.Single(declaration.DeclarationList.Declarations).Name.Value);
        Assert.IsType<ReturnStatementSyntax>(file.Statements[1]);
    }

    [Fact]
    public void ParsesClassHeritageNewExpressionMemberAccess()
    {
        const string text = "class A<T> {\n    genericVar: T\n}\nclass B2<V> {\n    anon = class extends A<V> { }\n}\nclass C extends (new B2<number>().anon) {\n    name: string;\n}\n";
        var (_, diagnostics, file) = Parse(text);

        Assert.Empty(diagnostics.Diagnostics);
        var declaration = Assert.IsType<ClassDeclarationSyntax>(file.Statements[2]);
        var heritage = Assert.Single(declaration.HeritageClauses);
        var type = Assert.Single(heritage.Types);
        var parenthesized = Assert.IsType<ParenthesizedExpressionSyntax>(type.Expression);
        var access = Assert.IsType<PropertyAccessExpressionSyntax>(parenthesized.Expression);
        Assert.Equal("anon", access.Name.Value);
        var creation = Assert.IsType<NewExpressionSyntax>(access.Expression);
        Assert.Equal("B2", Assert.IsType<IdentifierExpressionSyntax>(creation.Expression).Value);
        Assert.Single(creation.TypeArguments);
    }

    private static (SourceText Source, DiagnosticBag Diagnostics, SourceFileSyntax File) Parse(string text)
    {
        var source = SourceText.FromString(text, "index.ts");
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(source, diagnostics);
        return (source, diagnostics, file);
    }

    private static void AssertSingleDiagnostic(
        SourceText source,
        DiagnosticBag diagnostics,
        int code,
        int line,
        int column,
        string message,
        int length)
    {
        AssertDiagnostic(source, Assert.Single(diagnostics.Diagnostics), code, line, column, message, length);
    }

    private static void AssertDiagnostic(
        SourceText source,
        Diagnostic diagnostic,
        int code,
        int line,
        int column,
        string message,
        int length)
    {
        Assert.Equal(code, diagnostic.Code);
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(length, diagnostic.Span.Length);
        var position = source.GetLinePosition(diagnostic.Span.Start);
        Assert.Equal(line, position.Line + 1);
        Assert.Equal(column, position.Character + 1);
    }
}
