using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class HeldoutV3ParserWaveTests
{
    [Fact]
    public void ReportsUnexpectedIdentifierAfterRepeatedStaticMemberModifier()
    {
        var diagnostic = Assert.Single(ParseDiagnostics("""
            class C {
              static static Foo;
            }
            """));
        Assert.Equal((2, 10, 1434), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Unexpected keyword or identifier.", diagnostic.Message);

        Assert.Empty(ParseDiagnostics("""
            class C {
              static static = 1;
              static static() {}
            }
            """));
    }

    [Fact]
    public void ReportsMissingPropertyInitializerAndUnexpectedIdentifier()
    {
        var unexpected = Assert.Single(ParseDiagnostics("""
            class C {
              x y;
            }
            """));
        Assert.Equal((2, 3, 1434), (unexpected.Line, unexpected.Column, unexpected.Code));

        var initializer = Assert.Single(ParseDiagnostics("""
            class C {
              x: number y;
            }
            """));
        Assert.Equal((2, 13, 1442), (initializer.Line, initializer.Column, initializer.Code));

        var literal = Assert.Single(ParseDiagnostics("""
            class C {
              "x" y;
            }
            """));
        Assert.Equal((2, 7, 1005), (literal.Line, literal.Column, literal.Code));
    }

    [Fact]
    public void ParsesDeclareAccessorAndAccessorPrefixedImports()
    {
        const string source = """
            abstract class C1 {
                declare accessor c: any;
            }
            accessor import "x";
            accessor import {} from "x";
            accessor import N2 = N1;
            """;

        Assert.Equal(
            [(2, 13, 1243), (4, 1, 1275), (5, 1, 1275), (6, 1, 1275)],
            ParseDiagnostics(source)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
    }

    [Fact]
    public void ReportsAccessorModifierGrammarAndAllowsValidAccessorProperty()
    {
        const string source = """
            abstract class C1 {
                accessor accessor a: any;
                readonly accessor b: any;
                declare accessor c: any;
                accessor public d: any;
                accessor abstract g: any;
                accessor i() {}
                accessor l?: any;
                accessor readonly m: any;
                accessor declare n: any;
            }
            class C2 extends C1 {
                accessor override g: any;
            }
            interface I1 {
                accessor a: number;
            }
            accessor class C3 {}
            """;

        Assert.Equal(
            [
                (2, 14, 1030),
                (3, 14, 1243),
                (4, 13, 1243),
                (5, 14, 1029),
                (6, 14, 1029),
                (7, 5, 1275),
                (8, 15, 1276),
                (9, 14, 1243),
                (10, 14, 1243),
                (13, 14, 1029),
                (16, 5, 1070),
                (18, 1, 1275),
            ],
            ParseDiagnostics(source)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());

        Assert.Empty(ParseDiagnostics("""
            abstract class C {
                accessor value: number = 1;
                public accessor other: string;
            }
            """));
    }

    [Fact]
    public void ReportsDefaultExportInNamespaceAtDeclarationStart()
    {
        const string source = """
            namespace Foo {
              export default foo;
            }
            namespace Bar {
              export default class C {}
            }
            """;

        Assert.Equal(
            [(2, 3, 1319), (5, 10, 1319)],
            ParseDiagnostics(source)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
    }

    [Fact]
    public void ReportsForInAndForOfDeclarationGrammar()
    {
        Assert.Equal(
            [(1, 10, 2483)],
            ParseDiagnostics("for (var a: number of X) {}")
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 10, 2404)],
            ParseDiagnostics("for (var a: number in X) {}")
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 13, 1188)],
            ParseDiagnostics("for (let a, b of X) {}")
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Equal(
            [(1, 10, 1190)],
            ParseDiagnostics("for (let a = 1 of X) {}")
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
                .ToArray());
        Assert.Empty(ParseDiagnostics("for (let a of X) {}"));
    }

    [Fact]
    public void ReportsParameterDeclarationRecoveryAndInvalidCharacterMessage()
    {
        Assert.Equal(
            [(2, 5, 1138, "Parameter declaration expected.")],
            ParseDiagnostics("""
                function a(
                    : T) { }
                """)
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code, diagnostic.Message))
                .ToArray());

        Assert.Equal(
            [(1, 15, 1003, "Identifier expected.")],
            ParseDiagnostics("function f(...: T) {}")
                .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code, diagnostic.Message))
                .ToArray());

        var invalid = Assert.Single(ParseDiagnostics("function Foo() ¬ {}"));
        Assert.Equal((1, 16, 1127, "Invalid character."), (invalid.Line, invalid.Column, invalid.Code, invalid.Message));
    }

    [Fact]
    public void KeepsValidModifierOrderingAndParametersClean()
    {
        Assert.Empty(ParseDiagnostics("const f = (a: number, ...b: string[]) => a;"));
        Assert.Empty(ParseDiagnostics("class C { public static readonly x = 1; static { } }"));
    }

    private static IReadOnlyList<(int Line, int Column, int Code, string Message)> ParseDiagnostics(string source)
    {
        var sourceText = SourceText.FromString(source, "index.ts");
        var diagnostics = new DiagnosticBag();
        _ = Parser.ParseSourceFile(sourceText, diagnostics);
        return diagnostics.Diagnostics
            .Select(diagnostic =>
            {
                var position = sourceText.GetLinePosition(diagnostic.Span.Start);
                return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
            })
            .ToArray();
    }
}

