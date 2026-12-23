using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class ParserAmbiguousTypeArgumentTests
{
    [Fact]
    public void DistinguishesChainedComparisonsFromTypeArgumentLists()
    {
        const string source = """
            declare const a: any, b: any, c: any, d: any, e: any;
            declare function foo<T>(value: any): any;
            declare function identity<T>(value: T): T;
            declare type T = any;

            const x = a < b && foo<T>(1) > (c);
            const y = a < b && identity<T>(1) > (c) ? d : e;
            const z = foo<Array<Map<string, number>>>(c);
            const tagged = identity<T>`value`;
            """;

        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "index.ts"), diagnostics);

        Assert.Empty(diagnostics.Diagnostics);
        Assert.Equal(8, file.Statements.Count);
    }
}
