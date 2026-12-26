namespace TypeScriptCS.Tests;

public sealed class DiagnosticDirectiveTests
{
    [Fact]
    public void ExpectErrorSuppressesFollowingLinesIncludingAcrossBlankLine()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics(
            "// @ts-expect-error\nconst value: number = 'bad';\n",
            target: "es2022"));

        Assert.Empty(TestCompiler.CompileDiagnostics(
            "// @ts-expect-error\n\nconst value: number = 'bad';\n",
            target: "es2022"));

    }

    [Fact]
    public void IgnoreDirectiveSuppressesErrorsWithoutUnusedWarning()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics(
            "// @ts-ignore\nconst value: number = 'bad';\n",
            target: "es2022"));
        Assert.Empty(TestCompiler.CompileDiagnostics(
            "// @ts-ignore\nconst value = 1;\n",
            target: "es2022"));
    }

    [Fact]
    public void ExpectErrorSuppressesParserModifierDiagnostic()
    {
        const string source = """
            export class C {
                // @ts-expect-error 'accessor' modifier cannot be used with 'declare' modifier.
                declare accessor value: number;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void UnusedExpectErrorReportsTs2578AtDirectiveStart()
    {
        const string source = """
            // @ts-expect-error
            const value: number = 1;
            void value;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2578, diagnostic.Code);
        Assert.Equal(0, diagnostic.Span.Start);
        Assert.Equal("Unused '@ts-expect-error' directive.", diagnostic.Message);
    }

    [Fact]
    public void SameLineOverwrittenExpectErrorDirectivesOnlyReportFinalDirective()
    {
        Assert.Empty(TestCompiler.CompileDiagnostics(
            "/* @ts-expect-error */ /* @ts-ignore */\nconst value: number = 'bad';\n",
            target: "es2022"));
        Assert.Empty(TestCompiler.CompileDiagnostics(
            "/* @ts-ignore */ /* @ts-expect-error */\nconst value: number = 'bad';\n",
            target: "es2022"));

        const string unused = "/* @ts-expect-error */ /* @ts-expect-error */\nconst value: number = 1;\nvoid value;\n";
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(unused, target: "es2022"));
        Assert.Equal(2578, diagnostic.Code);
        Assert.Equal(unused.LastIndexOf("/*", StringComparison.Ordinal), diagnostic.Span.Start);
        Assert.Equal("Unused '@ts-expect-error' directive.", diagnostic.Message);
    }

    [Fact]
    public void UnusedExpectErrorHandlesInlineBlockAndEofDirectives()
    {
        const string inline = "const value: number = 1; // @ts-expect-error\nvoid value;\n";
        var inlineDiagnostic = Assert.Single(TestCompiler.CompileDiagnostics(inline, target: "es2022"));
        Assert.Equal(2578, inlineDiagnostic.Code);
        Assert.Equal(inline.IndexOf("//", StringComparison.Ordinal), inlineDiagnostic.Span.Start);

        const string block = "/* @ts-expect-error */\nconst value: number = 1;\nvoid value;\n";
        var blockDiagnostic = Assert.Single(TestCompiler.CompileDiagnostics(block, target: "es2022"));
        Assert.Equal(2578, blockDiagnostic.Code);
        Assert.Equal(0, blockDiagnostic.Span.Start);

        const string eof = "void 1;\n// @ts-expect-error\n";
        var eofDiagnostic = Assert.Single(TestCompiler.CompileDiagnostics(eof, target: "es2022"));
        Assert.Equal(2578, eofDiagnostic.Code);
        Assert.Equal(eof.IndexOf("//", StringComparison.Ordinal), eofDiagnostic.Span.Start);
    }

    [Theory]
    [InlineData("// note @ts-expect-error\n")]
    [InlineData("/* note @ts-expect-error */\n")]
    [InlineData("// note @ts-ignore\n")]
    public void MarkerTextNotAtDirectiveStartDoesNotSuppress(string directive)
    {
        var source = directive + "const value: number = 'bad';\nvoid value;\n";

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Equal(source.IndexOf("value:", StringComparison.Ordinal), diagnostic.Span.Start);
    }

    [Fact]
    public void FinalLineOfMultiLineBlockCommentIsDirective()
    {
        const string used = "/*\n * @ts-expect-error */\nconst value: number = 'bad';\nvoid value;\n";
        Assert.Empty(TestCompiler.CompileDiagnostics(used, target: "es2022"));

        const string unused = "/*\n * @ts-expect-error */\nconst value: number = 1;\nvoid value;\n";
        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(unused, target: "es2022"));
        Assert.Equal(2578, diagnostic.Code);
        Assert.Equal(unused.IndexOf('@') - 3, diagnostic.Span.Start);
    }

    [Fact]
    public void TsNoCheckSuppressesSemanticAndModuleDiagnosticsButKeepsSyntax()
    {
        const string semantic = """
            // @ts-nocheck
            import { missing } from "./does-not-exist";
            const value: number = "bad";
            void missing; void value;
            """;
        Assert.Empty(TestCompiler.CompileDiagnostics(semantic, target: "es2022"));

        const string syntax = """
            // @ts-nocheck
            const = ;
            """;
        var syntaxDiagnostic = Assert.Single(TestCompiler.CompileDiagnostics(syntax, target: "es2022"));
        Assert.Equal(1134, syntaxDiagnostic.Code);

        const string blockPragma = """
            /* @ts-nocheck */
            const value: number = "bad";
            void value;
            """;
        var semanticDiagnostic = Assert.Single(TestCompiler.CompileDiagnostics(blockPragma, target: "es2022"));
        Assert.Equal(2322, semanticDiagnostic.Code);
    }

    [Fact]
    public void TsNoCheckLastPragmaWinsAfterShebangAndLeadingComments()
    {
        const string disabled = """
            #!/usr/bin/env node
            // leading note
            /// <reference lib="es2015" />
            // @ts-check
            // @ts-nocheck
            const value: number = "bad";
            void value;
            """;
        Assert.Empty(TestCompiler.CompileDiagnostics(disabled, target: "es2022"));
    }
}
