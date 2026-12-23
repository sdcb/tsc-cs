using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ClassStaticBlockParserWaveTests
{
    [Fact]
    public void ReportsDecoratorsAndModifiersOnStaticBlocks()
    {
        const string source = """
            class C {
                @decorator
                static { }
                async static { }
                public static { }
                readonly private static { }
            }
            """ + "\n";
        var diagnostics = new DiagnosticBag();
        _ = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);

        Assert.Equal(
            [
                (2, 5, 1206),
                (4, 5, 1184),
                (5, 5, 1184),
                (6, 5, 1184),
            ],
            diagnostics.Diagnostics
                .Select(diagnostic =>
                {
                    var position = SourceText.FromString(source, "index.ts").GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, position.Character + 1, diagnostic.Code);
                })
                .ToArray());
    }
}
