using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ParserScannerPerformanceTests
{
    [Fact]
    public void KeywordSuffixFastPathMatchesEveryKeywordWithLongTailAndRejectsSuffixNearMisses()
    {
        foreach (var kind in Enum.GetValues<SyntaxKind>().Where(static kind => kind.IsKeyword()))
        {
            var keyword = kind.GetText();
            var (source, tokens, diagnostics) = Scan(keyword + " 1234567890");
            Assert.Empty(diagnostics.Diagnostics);
            var token = tokens[0];
            Assert.Equal(kind, token.Kind);
            Assert.Equal(keyword, source.ToString(token.Span));

            var changedLast = keyword[..^1] + (keyword[^1] == 'x' ? 'z' : 'x');
            var (_, nearMissTokens, nearMissDiagnostics) = Scan(changedLast + " 1234567890");
            Assert.Empty(nearMissDiagnostics.Diagnostics);
            Assert.Equal(SyntaxKind.Identifier, nearMissTokens[0].Kind);
            Assert.Equal(changedLast.Length, nearMissTokens[0].End);
        }
    }

    [Fact]
    public void DigitFastPathPreservesBoundariesAndFallsBackForComplexNumericForms()
    {
        var text = "12345 67890, 12abc 12.5 12e3 12_3 12n 0x12 123\u00A0 123\u03B1";
        var (source, tokens, diagnostics) = Scan(text);

        Assert.Equal(
            [
                SyntaxKind.NumericLiteral,
                SyntaxKind.NumericLiteral,
                SyntaxKind.CommaToken,
                SyntaxKind.NumericLiteral,
                SyntaxKind.Identifier,
                SyntaxKind.NumericLiteral,
                SyntaxKind.NumericLiteral,
                SyntaxKind.NumericLiteral,
                SyntaxKind.BigIntLiteral,
                SyntaxKind.NumericLiteral,
                SyntaxKind.NumericLiteral,
                SyntaxKind.NumericLiteral,
                SyntaxKind.Identifier,
                SyntaxKind.EndOfFileToken,
            ],
            tokens.Select(static token => token.Kind));
        Assert.Equal("12345", source.ToString(tokens[0].Span));
        Assert.Equal("67890", source.ToString(tokens[1].Span));
        Assert.Equal("12", source.ToString(tokens[3].Span));
        Assert.Equal("abc", source.ToString(tokens[4].Span));
        Assert.Equal("12.5", source.ToString(tokens[5].Span));
        Assert.Equal("12e3", source.ToString(tokens[6].Span));
        Assert.Equal("12_3", source.ToString(tokens[7].Span));
        Assert.Equal("12n", source.ToString(tokens[8].Span));
        Assert.Equal("0x12", source.ToString(tokens[9].Span));
        Assert.Equal("123", source.ToString(tokens[10].Span));
        Assert.Equal("123", source.ToString(tokens[11].Span));
        Assert.Equal("α", source.ToString(tokens[12].Span));
        Assert.Equal([1351, 1351], diagnostics.Diagnostics.Select(static diagnostic => diagnostic.Code));
    }

    [Fact]
    public void AsciiTriviaFastPathPreservesLineBreaksCommentsAndUnicodeSpaces()
    {
        var text = " \t\r\n  alpha \r bravo\tcharlie // tail\r\n\u00A0delta / echo\u2028foxtrot";
        var source = SourceText.FromString(text);
        var diagnostics = new DiagnosticBag();
        var scanner = new Scanner(source, diagnostics);
        var tokens = new List<Token>();
        do
        {
            scanner.NextToken();
            tokens.Add(scanner.Token);
        }
        while (scanner.Token.Kind != SyntaxKind.EndOfFileToken);

        Assert.Empty(diagnostics.Diagnostics);
        Assert.Equal(
            [
                SyntaxKind.Identifier,
                SyntaxKind.Identifier,
                SyntaxKind.Identifier,
                SyntaxKind.Identifier,
                SyntaxKind.SlashToken,
                SyntaxKind.Identifier,
                SyntaxKind.Identifier,
                SyntaxKind.EndOfFileToken,
            ],
            tokens.Select(static token => token.Kind));
        Assert.Equal(["alpha", "bravo", "charlie", "delta", "/", "echo", "foxtrot"],
            tokens.Take(tokens.Count - 1).Select(token => source.ToString(token.Span)));
        Assert.Equal([true, true, false, true, false, false, true], tokens.Take(tokens.Count - 1).Select(static token => token.PrecedingLineBreak));
        Assert.Equal(0, tokens[0].FullStart);
        Assert.Equal(Encoding.UTF8.GetByteCount(" \t\r\n  "), tokens[0].Start);
        Assert.Equal(tokens[2].End, tokens[3].FullStart);
        Assert.Equal(tokens[3].End, tokens[4].FullStart);
    }

    [Fact]
    public void TypeMemberLookaheadFastPathsPreserveMemberKindsAndRecoveryDiagnostics()
    {
        var source = SourceText.FromString(
            "type Members = {\n" +
            "  direct: number;\n" +
            "  spaced : string;\n" +
            "  commented /* gap */ : boolean;\n" +
            "  optional?: string;\n" +
            "  method(): void;\n" +
            "  generic<T>(): T;\n" +
            "  comma, semicolon;\n" +
            "  readonly modified: number;\n" +
            "  number: string;\n" +
            "  nextLine: boolean\n" +
            "  final: symbol\n" +
            "};\n" +
            "type Braced = { tail };",
            "members.ts");
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(source, diagnostics, isJsx: false);

        Assert.Empty(diagnostics.Diagnostics);
        var objectType = Assert.IsType<ObjectTypeSyntax>(Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[0]).Type);
        Assert.Equal(
            [
                "direct", "spaced", "commented", "optional", "method", "generic",
                "comma", "semicolon", "modified", "number", "nextLine", "final",
            ],
            objectType.Members.Select(GetMemberName));
        Assert.IsType<MethodSignatureSyntax>(objectType.Members[4]);
        Assert.IsType<MethodSignatureSyntax>(objectType.Members[5]);
        Assert.Equal(SyntaxModifiers.Readonly, Assert.IsType<PropertySignatureSyntax>(objectType.Members[8]).Modifiers);
        Assert.True(Assert.IsType<PropertySignatureSyntax>(objectType.Members[3]).IsOptional);

        var braced = Assert.IsType<ObjectTypeSyntax>(Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[1]).Type);
        Assert.Equal("tail", GetMemberName(Assert.Single(braced.Members)));

        var invalidBytes = Encoding.UTF8.GetBytes("type Bad = { prop ");
        var malformed = new byte[invalidBytes.Length + 3];
        Buffer.BlockCopy(invalidBytes, 0, malformed, 0, invalidBytes.Length);
        malformed[invalidBytes.Length] = 0xFF;
        malformed[invalidBytes.Length + 1] = (byte)' ';
        malformed[invalidBytes.Length + 2] = (byte)'}';
        var malformedDiagnostics = new DiagnosticBag();
        _ = Parser.ParseSourceFile(SourceText.FromUtf8(malformed), malformedDiagnostics, isJsx: false);
        Assert.Contains(malformedDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1490);
        Assert.Contains(malformedDiagnostics.Diagnostics, static diagnostic => diagnostic.Code == 1131);
    }

    [Fact]
    public void TypeMemberLookaheadRetainsIndexAndMappedSignatures()
    {
        var source = SourceText.FromString(
            "type Indexed = { [key: string]: number; fixed: string };\n" +
            "type Mapped<T> = { [K in keyof T]: T[K] };",
            "signatures.ts");
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(source, diagnostics, isJsx: false);

        Assert.Empty(diagnostics.Diagnostics);
        var indexed = Assert.IsType<ObjectTypeSyntax>(Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[0]).Type);
        Assert.IsType<IndexSignatureSyntax>(indexed.Members[0]);
        Assert.Equal("fixed", Assert.IsType<PropertySignatureSyntax>(indexed.Members[1]).Name.Value);
        var mapped = Assert.IsType<MappedTypeSyntax>(Assert.IsType<TypeAliasDeclarationSyntax>(file.Statements[1]).Type);
        Assert.Equal("K", mapped.TypeParameterName.Value);
    }

    [Fact]
    public void TopLevelModuleFlagFastPathPreservesAllDeclarationCategories()
    {
        var cases = new (string Source, bool IsExternalModule, bool HasAnyExport)[]
        {
            ("export interface A {}", true, true),
            ("export type A = string;", true, true),
            ("export const a = 1;", true, true),
            ("export function f() {}", true, true),
            ("export class C {}", true, true),
            ("export enum E { A }", true, true),
            ("export namespace N {}", true, true),
            ("export import x = require('x');", true, true),
            ("import x = require('x');", true, false),
            ("import 'x';", true, false),
            ("export {};", true, true),
            ("export default 1;", true, true),
            ("export as namespace Foo;", true, true),
            ("const a = 1;\nexport const b = 2;", true, true),
            ("import 'x';\nexport const b = 2;", true, true),
            ("import 'x';\nconst a = 1;\nconst b = 2;", true, false),
            ("export const a = 1;\nconst b = 2;\nimport 'x';", true, true),
            ("const a = 1;\nconst b = 2;", false, false),
        };

        foreach (var (sourceText, isExternalModule, hasAnyExport) in cases)
        {
            var diagnostics = new DiagnosticBag();
            var file = Parser.ParseSourceFile(SourceText.FromString(sourceText, "flags.ts"), diagnostics, isJsx: false);
            Assert.Equal(isExternalModule, file.IsExternalModule);
            Assert.Equal(hasAnyExport, file.HasAnyExport);
        }
    }

    private static string GetMemberName(TypeElementSyntax member) => member switch
    {
        PropertySignatureSyntax property => property.Name.Value,
        MethodSignatureSyntax method => method.Name.Value,
        _ => throw new Xunit.Sdk.XunitException($"Unexpected member kind {member.Kind}."),
    };

    private static (SourceText Source, List<Token> Tokens, DiagnosticBag Diagnostics) Scan(string text)
    {
        var source = SourceText.FromString(text);
        var diagnostics = new DiagnosticBag();
        var scanner = new Scanner(source, diagnostics);
        var tokens = new List<Token>();
        do
        {
            scanner.NextToken();
            tokens.Add(scanner.Token);
        }
        while (scanner.Token.Kind != SyntaxKind.EndOfFileToken);

        return (source, tokens, diagnostics);
    }
}
