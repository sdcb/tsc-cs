using System.Reflection;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ParserTemplateRegexTests
{
    [Fact]
    public void TemplateTypeAndExpressionRecoverAtEofImmediatelyAfterInterpolationStart()
    {
        var typeDiagnostics = ParseDiagnostics("type T = \x60${\r\n");
        Assert.Equal(
            [(1, 13, 1110), (2, 1, 1005)],
            typeDiagnostics);

        var expressionDiagnostics = ParseDiagnostics("const t = \x60${\r\n");
        Assert.Equal(
            [(1, 14, 1109), (2, 1, 1005)],
            expressionDiagnostics);
    }

    private static (int Line, int Column, int Code)[] ParseDiagnostics(string text)
    {
        var source = SourceText.FromString(text, "file.ts");
        var diagnostics = new DiagnosticBag();
        Parser.ParseSourceFile(source, diagnostics);
        return diagnostics.Diagnostics
            .Select(diagnostic =>
            {
                var position = source.GetLinePosition(diagnostic.Span.Start);
                return (position.Line + 1, position.Character + 1, diagnostic.Code);
            })
            .ToArray();
    }

    [Fact]
    public void DisallowInDoesNotLeakIntoNestedExpressionBoundaries()
    {
        Assert.Empty(ParseDiagnostics("for (`${\"a\" in {a: 1}}`; false; ) break;"));
        Assert.Empty(ParseDiagnostics("for (function() { return \"a\" in {a: 1}; }; false; ) break;"));
        Assert.Empty(ParseDiagnostics("for (a[\"b\" in {b: 1}]; false; ) break;"));
        Assert.Empty(ParseDiagnostics("for (() => \"a\" in {a: 1}; false; ) break;"));
    }

    [Fact]
    public void SpeculativeArrowLookaheadDoesNotLeakCommentDirectives()
    {
        var suppress = TestCompiler.CompileDiagnosticsWithPositions(
            "const f = (x = /\\/*@ts-expect-error*/) => x;\nconst y: number = 'bad';",
            target: "esnext",
            strict: true);
        Assert.Equal(
            [(2, 7, 2322)],
            suppress.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)));

        var ignore = TestCompiler.CompileDiagnosticsWithPositions(
            "const f = (x = /\\/*@ts-ignore*/) => x;\nconst y: number = 'bad';",
            target: "esnext",
            strict: true);
        Assert.Equal(
            [(2, 7, 2322)],
            ignore.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)));

        Assert.Empty(TestCompiler.CompileDiagnostics(
            "const f = (x = /\\/*@ts-expect-error*/) => x;\nconst y: number = 1;",
            target: "esnext",
            strict: true));
    }

    [Fact]
    public void RegexLiteralsInsideArrowDefaultsAreNotBalancedAsStructuralTokens()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics(
            "const f = (x = /]/) => x;\nconst g = (x = /}/) => x;\nconst h = (x = `${/`/.source}`) => x;",
            target: "esnext",
            strict: true));
    }

    [Fact]
    public void ParsesTemplatesTaggedTemplatesAndTemplateLiteralTypes()
    {
        const string text =
            "const greeting = `hello ${name}!`;\n" +
            "const complex = `sum=${(a + b) * 2}, nested=${`[${value}]`}`;\n" +
            "const tagged = tag<Map<string, number>>`value=${value}`;\n" +
            "const plain = `literal \\${ok}`;\n" +
            "type Pattern = `prefix-${string}-${number}`;";
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(SourceText.FromString(text), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        Assert.Equal(5, file.Statements.Count);

        var greeting = Assert.IsType<TemplateExpressionSyntax>(InitializerOf(file, 0));
        Assert.Equal(SyntaxKind.TemplateHead, greeting.Head.Kind);
        Assert.Equal("hello ", greeting.Head.RawText);
        var greetingSpan = Assert.Single(greeting.Spans);
        var greetingName = Assert.IsType<IdentifierExpressionSyntax>(greetingSpan.Expression);
        Assert.Equal("name", greetingName.Value);
        Assert.Equal(SyntaxKind.TemplateTail, greetingSpan.Literal.Kind);
        Assert.Equal("!", greetingSpan.Literal.RawText);

        var complex = Assert.IsType<TemplateExpressionSyntax>(InitializerOf(file, 1));
        Assert.Equal(2, complex.Spans.Count);
        Assert.IsType<BinaryExpressionSyntax>(complex.Spans[0].Expression);
        Assert.Equal(SyntaxKind.TemplateMiddle, complex.Spans[0].Literal.Kind);
        Assert.Equal(", nested=", complex.Spans[0].Literal.RawText);
        var nested = Assert.IsType<TemplateExpressionSyntax>(complex.Spans[1].Expression);
        Assert.Equal("[", nested.Head.RawText);
        Assert.Equal("]", Assert.Single(nested.Spans).Literal.RawText);
        Assert.Equal(string.Empty, complex.Spans[1].Literal.RawText);

        var tagged = Assert.IsType<TaggedTemplateExpressionSyntax>(InitializerOf(file, 2));
        Assert.Equal("tag", Assert.IsType<IdentifierExpressionSyntax>(tagged.Tag).Value);
        var typeArgument = Assert.IsType<TypeReferenceSyntax>(Assert.Single(tagged.TypeArguments));
        Assert.Equal("Map", typeArgument.TypeName.Value);
        Assert.Equal(2, typeArgument.TypeArguments.Count);
        Assert.IsType<TemplateExpressionSyntax>(tagged.Template);

        var plain = Assert.IsType<LiteralExpressionSyntax>(InitializerOf(file, 3));
        Assert.Equal(SyntaxKind.NoSubstitutionTemplateLiteral, plain.Kind);
        Assert.Equal("`literal \\${ok}`", plain.Text);

        var alias = Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[4]);
        var templateType = Assert.IsType<TemplateLiteralTypeSyntax>(alias.Type);
        Assert.Equal("prefix-", templateType.Head.RawText);
        Assert.Equal(2, templateType.Spans.Count);
        Assert.Equal(SyntaxKind.StringType, templateType.Spans[0].Type.Kind);
        Assert.Equal("-", templateType.Spans[0].Literal.RawText);
        Assert.Equal(SyntaxKind.NumberType, templateType.Spans[1].Type.Kind);
        Assert.Equal(SyntaxKind.TemplateTail, templateType.Spans[1].Literal.Kind);
    }

    [Fact]
    public void DistinguishesRegexLiteralsFromDivisionAndRescansShiftsAndGenerics()
    {
        const string text =
            "const regex = /https?:\\/\\/[a-z]+/gi;\n" +
            "const equalsRegex = /=/;\n" +
            "const quotient = total / count / 2;\n" +
            "total /= count;\n" +
            "const shifted = total >> 1;\n" +
            "const unsigned = total >>> 2;\n" +
            "const compare = total >= 1;\n" +
            "const nested: Map<string, Array<number>> = new Map<string, Array<number>>();\n" +
            "function pick(value: string): RegExp { return /ok\\d+/; }";
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(SourceText.FromString(text), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        var regex = Assert.IsType<RegularExpressionLiteralSyntax>(InitializerOf(file, 0));
        Assert.Equal("https?:\\/\\/[a-z]+", regex.Pattern);
        Assert.Equal("gi", regex.Flags);

        var equalsRegex = Assert.IsType<RegularExpressionLiteralSyntax>(InitializerOf(file, 1));
        Assert.Equal("=", equalsRegex.Pattern);
        Assert.Equal(string.Empty, equalsRegex.Flags);

        var quotient = Assert.IsType<BinaryExpressionSyntax>(InitializerOf(file, 2));
        Assert.Equal(SyntaxKind.SlashToken, quotient.OperatorToken);
        Assert.IsType<BinaryExpressionSyntax>(quotient.Left);

        var compound = Assert.IsType<AssignmentExpressionSyntax>(Assert.IsType<ExpressionStatementSyntax>(file.Statements[3]).Expression);
        Assert.Equal(SyntaxKind.SlashEqualsToken, compound.OperatorToken);

        var shifted = Assert.IsType<BinaryExpressionSyntax>(InitializerOf(file, 4));
        Assert.Equal(SyntaxKind.GreaterThanGreaterThanToken, shifted.OperatorToken);
        var unsigned = Assert.IsType<BinaryExpressionSyntax>(InitializerOf(file, 5));
        Assert.Equal(SyntaxKind.GreaterThanGreaterThanGreaterThanToken, unsigned.OperatorToken);
        var compare = Assert.IsType<BinaryExpressionSyntax>(InitializerOf(file, 6));
        Assert.Equal(SyntaxKind.GreaterThanEqualsToken, compare.OperatorToken);

        var nestedDeclaration = Assert.IsType<VariableStatementSyntax>(file.Statements[7]);
        var annotated = Assert.IsType<TypeReferenceSyntax>(nestedDeclaration.DeclarationList.Declarations[0].Type);
        var nestedType = Assert.IsType<TypeReferenceSyntax>(annotated.TypeArguments[1]);
        Assert.Equal("Array", nestedType.TypeName.Value);
        var created = Assert.IsType<NewExpressionSyntax>(nestedDeclaration.DeclarationList.Declarations[0].Initializer);
        Assert.Equal(2, created.TypeArguments.Count);

        var function = Assert.IsType<FunctionDeclarationSyntax>(file.Statements[8]);
        var returnStatement = Assert.IsType<ReturnStatementSyntax>(Assert.Single(function.Body!.Statements));
        var functionRegex = Assert.IsType<RegularExpressionLiteralSyntax>(returnStatement.Expression);
        Assert.Equal("ok\\d+", functionRegex.Pattern);
    }

    [Fact]
    public void KeepsLiteralAndIdentifierSpansRawUntilDecodedAndCachesIdentifierText()
    {
        const string text = "const café = \"世界\";\nconst other = 42;";
        var source = SourceText.FromString(text);
        var diagnostics = new DiagnosticBag();

        var file = Parser.ParseSourceFile(source, diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        var declaration = Assert.IsType<VariableStatementSyntax>(file.Statements[0]).DeclarationList.Declarations[0];
        var identifierField = typeof(IdentifierNameSyntax).GetField("_decodedText", BindingFlags.Instance | BindingFlags.NonPublic);
        var literalField = typeof(LiteralExpressionSyntax).GetField("_decodedText", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(identifierField);
        Assert.NotNull(literalField);

        Assert.Null(identifierField.GetValue(declaration.Name));
        Assert.Null(literalField.GetValue(declaration.Initializer));
        Assert.Equal(5, declaration.Name.Span.Length);
        Assert.Equal(source.ToString(declaration.Name.Span), declaration.Name.Value);
        var decodedIdentifier = identifierField.GetValue(declaration.Name);
        Assert.NotNull(decodedIdentifier);
        Assert.Same(decodedIdentifier, identifierField.GetValue(declaration.Name));
        Assert.Same(declaration.Name.Value, declaration.Name.Text);

        var literal = Assert.IsType<LiteralExpressionSyntax>(declaration.Initializer);
        Assert.Equal("\"世界\"", literal.Value);
        var decodedLiteral = literalField.GetValue(literal);
        Assert.NotNull(decodedLiteral);
        Assert.Same(decodedLiteral, literalField.GetValue(literal));
    }

    [Fact]
    public void RecoversAfterUnterminatedRegexAndTemplateSubstitution()
    {
        var regexDiagnostics = new DiagnosticBag();
        var regexFile = Parser.ParseSourceFile(SourceText.FromString("const bad = /abc\nconst next = 1;"), regexDiagnostics);

        Assert.Contains(regexDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1161);
        Assert.Equal(2, regexFile.Statements.Count);
        Assert.IsType<RegularExpressionLiteralSyntax>(InitializerOf(regexFile, 0));
        Assert.Equal("next", Assert.IsType<VariableStatementSyntax>(regexFile.Statements[1]).DeclarationList.Declarations[0].Name.Value);

        var templateDiagnostics = new DiagnosticBag();
        var templateFile = Parser.ParseSourceFile(SourceText.FromString("const bad = `a${value\nconst next = 1;"), templateDiagnostics);

        Assert.Contains(templateDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1005);
        Assert.Equal(2, templateFile.Statements.Count);
        Assert.IsType<TemplateExpressionSyntax>(InitializerOf(templateFile, 0));
        Assert.Equal("next", Assert.IsType<VariableStatementSyntax>(templateFile.Statements[1]).DeclarationList.Declarations[0].Name.Value);
    }

    private static ExpressionSyntax InitializerOf(SourceFileSyntax file, int statementIndex)
    {
        var statement = Assert.IsType<VariableStatementSyntax>(file.Statements[statementIndex]);
        return Assert.IsAssignableFrom<ExpressionSyntax>(statement.DeclarationList.Declarations[0].Initializer);
    }
}
