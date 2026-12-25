namespace TypeScriptCS.Tests;

public sealed class StringSymbolIndexSignatureRegressionTests
{
    [Fact]
    public void StringOrSymbolIndexSignatureAllowsOrdinaryPropertiesAndSymbols()
    {
        const string source = """
            interface RendererNode {
              [key: string | symbol]: any;
            }
            interface RendererElement extends RendererNode {}

            declare const node: RendererNode;
            node.__vnode = 1;
            const value: number = node._vnode;
            node[Symbol.iterator];

            declare const element: RendererElement;
            element._vnode = 2;
            const elementValue: number = element._vnode;
            element[Symbol.iterator];
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void UnionIndexSignatureMembersResolveStringNumberAndSymbolKeys()
    {
        const string source = """
            interface StringSymbolMap {
              [key: string | symbol]: number;
            }
            declare const map: StringSymbolMap;
            const property: number = map.value;
            const symbol: number = map[Symbol.iterator];
            const numeric: number = map[0];
            const wrongSymbol: string = map[Symbol.iterator];

            type Keys = string | symbol;
            interface AliasMap {
              [key: Keys]: number;
            }
            declare const aliasMap: AliasMap;
            const aliasProperty: number = aliasMap.value;
            const aliasSymbol: number = aliasMap[Symbol.iterator];

            interface NumberSymbolMap {
              [key: number | symbol]: number;
            }
            declare const numberSymbol: NumberSymbolMap;
            const numberValue: number = numberSymbol[0];
            const symbolValue: number = numberSymbol[Symbol.iterator];
            numberSymbol.missing;

            interface StringNumberMap {
              [key: string | number]: number;
            }
            declare const stringNumber: StringNumberMap;
            const stringNumberValue: number = stringNumber[0];
            stringNumber[Symbol.iterator];
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);
        Assert.Equal([2322, 2339, 2538], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Equal("Type 'number' is not assignable to type 'string'.", diagnostics[0].Message);
        Assert.Equal("Property 'missing' does not exist on type 'NumberSymbolMap'.", diagnostics[1].Message);
        Assert.Contains("cannot be used as an index type.", diagnostics[2].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnionIndexSignatureNormalizationPreservesReadonlyKeyOfAndDisplay()
    {
        const string source = """
            declare const readonlyMap: { readonly [key: string | symbol]: number };
            readonlyMap.value = 1;
            readonlyMap[Symbol.iterator] = 2;

            type Keys = keyof { [key: string | symbol]: number };
            const stringKey: Keys = "value";
            const symbolKey: Keys = Symbol.iterator;
            const numberKey: Keys = 0;

            declare const display: { [key: string | number]: number };
            const wrongDisplay: string = display;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);
        Assert.Equal(
            [(2, 1, 2542), (3, 1, 2542), (11, 7, 2322)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Column, diagnostic.Code)).ToArray());
        Assert.Equal(
            "Index signature in type '{ readonly [key: string]: number; readonly [key: symbol]: number; }' only permits reading.",
            diagnostics[0].Message);
        Assert.Equal(
            "Type '{ [key: string]: number; [key: number]: number; }' is not assignable to type 'string'.",
            diagnostics[2].Message);
    }
}
