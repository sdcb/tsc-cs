using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class EmitLineBreakAndOverloadWaveTests
{
    [Fact]
    public void KeepsLeadingOperatorsOnIndentedContinuationLines()
    {
        const string source = """
            function choose(a: boolean, b: boolean, c: boolean) {
                return a
                    || b
                    || c;
            }
            """ + "\n";
        const string expected = """
            "use strict";
            function choose(a, b, c) {
                return a
                    || b
                    || c;
            }
            """ + "\n";

        Assert.Equal(expected, Emit(source));
    }

    [Fact]
    public void OmitsOverloadSignaturesInsideBlockBodies()
    {
        const string source = """
            function outer() {
                function inner(x: string): string;
                function inner(x: number): number;
                function inner(x: any): any { return x; }
                return inner;
            }
            """ + "\n";
        const string expected = """
            "use strict";
            function outer() {
                function inner(x) {
                    return x;
                }
                return inner;
            }
            """ + "\n";

        Assert.Equal(expected, Emit(source));
    }

    [Fact]
    public void PreservesLeadingCommentBetweenErasedTypeAndInitializer()
    {
        const string source = """
            export const name: { value: number }
                // eslint-disable-next-line
                = { value: 1 };
            """ + "\n";
        const string expected =
            "export const name \n" +
            "// eslint-disable-next-line\n" +
            "= { value: 1 };\n";

        Assert.Equal(expected, Emit(source));
    }

    [Fact]
    public void PreservesTrailingCommentOnEmbeddedStatement()
    {
        const string source = """
            function visit(items: any[]) {
                for (const desc of items) {
                    if (!desc)
                        continue; // type guard
                    use(desc);
                }
            }
            """ + "\n";
        const string expected = """
            "use strict";
            function visit(items) {
                for (const desc of items) {
                    if (!desc)
                        continue; // type guard
                    use(desc);
                }
            }
            """ + "\n";

        Assert.Equal(expected, Emit(source));
    }

    private static string Emit(string source)
    {
        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return new JavaScriptEmitter(new JavaScriptEmitOptions("esnext", "esnext")).Emit(file);
    }
}
