namespace TypeScriptCS.Tests;

public sealed class ParserDecoratorAndClassExpressionRecoveryTests
{
    [Fact]
    public void DecoratedMembersStillValidateModifierGrammar()
    {
        Assert.Equal(
            [(2, 23, 1028)],
            Compile("""
                declare const dec: any;
                class C { @dec public private x = 1; }
                """));
        Assert.Equal(
            [(2, 16, 1031)],
            Compile("""
                declare const dec: any;
                class C { @dec export x = 1; }
                """));
        Assert.Equal(
            [(2, 25, 1029)],
            Compile("""
                declare const dec: any;
                class C { @dec readonly static x = 1; }
                """));
        Assert.Equal(
            [(2, 22, 1030)],
            Compile("""
                declare const dec: any;
                class C { @dec async async m() {} }
                """));
        Assert.Equal(
            [(2, 23, 1028)],
            Compile("""
                declare const dec: any;
                class C { @dec public private m() {} }
                """));
        Assert.Equal(
            [(2, 16, 18010)],
            Compile("""
                declare const dec: any;
                class C { @dec private #x = 1; }
                """));
        Assert.Empty(Compile("""
            declare const dec: any;
            class C { @dec public readonly x = 1; @dec public m() {} }
            """));
    }

    [Fact]
    public void DecoratedDeclarationsStillValidateModifierGrammar()
    {
        Assert.Equal(
            [(2, 13, 1030)],
            Compile("""
                declare const dec: any;
                @dec export export class C {}
                """));
    }

    [Fact]
    public void InvalidParameterDecoratorShortCircuitsModifierGrammarUnlessLegacyAllowsIt()
    {
        Assert.Equal(
            [(2, 23, 1206)],
            Compile("""
                declare const dec: any;
                class C { constructor(@dec public private x: number) {} }
                """));
        Assert.Equal(
            [(2, 35, 1028)],
            Compile("""
                declare const dec: any;
                class C { constructor(@dec public private x: number) {} }
                """,
                experimentalDecorators: true));
        Assert.Equal(
            [(2, 12, 1206), (2, 12, 2369)],
            Compile("""
                declare const dec: any;
                function f(@dec public private x: number) {}
                """));
    }

    [Fact]
    public void DecoratedMemberModifierErrorsDoNotBlockLaterSemanticDiagnostics()
    {
        var exportDiagnostics = Compile("""
            declare const dec: any;
            class C { @dec export x = 1; m(): number { return "bad"; } }
            """);
        Assert.Equal([1031, 2322], exportDiagnostics.Select(static item => item.Code).ToArray());

        var privateHashDiagnostics = Compile("""
            declare const dec: any;
            class C { @dec private #x = 1; m(): number { return "bad"; } }
            """);
        Assert.Equal([18010, 2322], privateHashDiagnostics.Select(static item => item.Code).ToArray());
    }

    [Fact]
    public void AnonymousClassExpressionReportsMissingBodyInsteadOfMissingName()
    {
        Assert.Equal(
            [(1, 16, 1005)],
            Compile("const C = class;"));
        Assert.Equal(
            [(1, 17, 1005)],
            Compile("const C = class = 1;"));

        Assert.Empty(Compile("const C = class {};"));
        Assert.Empty(Compile("const C = class<T> {};"));
        Assert.Empty(Compile("const C = class Named<T> {};"));
        Assert.Empty(Compile("class B {}\nconst C = class extends B {};"));
        Assert.Empty(Compile("interface I {}\nconst C = class implements I {};"));
        Assert.Empty(Compile("export default class {}"));
    }

    [Fact]
    public void LegacyParameterDecoratorEligibilityRejectsClassExpressionsAndGetters()
    {
        Assert.Equal(
            [(2, 31, 1206)],
            Compile("""
                declare const dec: any;
                const X = class { constructor(@dec public private x: number) {} };
                """, experimentalDecorators: true));

        Assert.Equal(
            [(2, 15, 1054), (2, 17, 1206), (2, 17, 2369)],
            Compile("""
                declare const dec: any;
                class C { get x(@dec public private v: number) { return 1; } }
                """, experimentalDecorators: true));
    }

    [Fact]
    public void LegacyDecoratedPrivateIdentifierDoesNotLeakModifierError()
    {
        Assert.Equal(
            [(2, 11, 1206), (2, 46, 2322)],
            Compile("""
                declare const dec: any;
                class C { @dec private #x = 1; m(): number { return "bad"; } }
                """, experimentalDecorators: true));
    }

    private static (int Line, int Column, int Code)[] Compile(
        string source,
        bool experimentalDecorators = false) =>
        TestCompiler.CompileDiagnosticsWithPositions(
                source,
                target: "esnext",
                module: "esnext",
                experimentalDecorators: experimentalDecorators)
            .Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code))
            .ToArray();
}
