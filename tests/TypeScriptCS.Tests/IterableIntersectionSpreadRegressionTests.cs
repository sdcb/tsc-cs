namespace TypeScriptCS.Tests;

public sealed class IterableIntersectionSpreadRegressionTests
{
    [Fact]
    public void GenericAppendPrependInsertSpreadsArrayLikeIntersections()
    {
        const string source = """
            const convert = <T>(value: T) => (Array.isArray(value) ? value : [value]);
            const append = <T>(data: T[], value: T | T[]): T[] => [
              ...data,
              ...convert(value),
            ];
            const prepend = <T>(data: T[], value: T | T[]): T[] => [
              ...convert(value),
              ...convert(data),
            ];
            function insert<T>(data: T[], index: number, value?: T | T[]): (T | undefined)[] {
              return [
                ...data.slice(0, index),
                ...convert(value),
                ...data.slice(index),
              ];
            }
            function direct<T>(value: T) {
              const converted = convert(value);
              return [...converted];
            }
            const appended: number[] = append([1], 2);
            const prepended: number[] = prepend([1], [2]);
            const inserted: (number | undefined)[] = insert([1], 0, 2);
            const insertedWithoutValue: (number | undefined)[] = insert([1], 0);
            const converted = direct(1);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void SpreadIntersectionCombinesIterableElementsAndKeepsNonIterableMembers()
    {
        const string source = """
            interface Named { name: string; }
            interface Aged { age: number; }
            declare const both: Named[] & Aged[];
            const spreadBoth = [...both];
            const bothElement: Named & Aged = spreadBoth[0];
            const wrongBoth: string = spreadBoth[0].age;
            declare const marked: Named[] & { marker: boolean };
            const spreadMarked = [...marked];
            const firstName: string = spreadMarked[0].name;
            const wrongName: number = spreadMarked[0].name;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(source);
        Assert.Equal(2, diagnostics.Length);
        Assert.Equal((6, 2322), (diagnostics[0].Line, diagnostics[0].Code));
        Assert.Equal((10, 2322), (diagnostics[1].Line, diagnostics[1].Code));
        Assert.Contains("number", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Contains("string", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Contains("string", diagnostics[1].Message, StringComparison.Ordinal);
        Assert.Contains("number", diagnostics[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SpreadExtractsElementsFromNumericIndexAndSymbolIteratorObjects()
    {
        const string source = """
            interface NumericCollection<T> {
              readonly length: number;
              readonly [index: number]: T;
            }
            interface IterableCollection<T> {
              [Symbol.iterator](): Iterator<T>;
            }
            declare const numeric: NumericCollection<number>;
            const numericValues: number[] = [...numeric];
            const wrongNumeric: string = numericValues[0];
            declare const iterable: IterableCollection<boolean>;
            const iterableValues: boolean[] = [...iterable];
            const wrongIterable: string = iterableValues[0];
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(source);
        Assert.Equal(2, diagnostics.Length);
        Assert.Equal((10, 2322), (diagnostics[0].Line, diagnostics[0].Code));
        Assert.Equal((13, 2322), (diagnostics[1].Line, diagnostics[1].Code));
    }

    [Fact]
    public void SpreadKeepsMapSetAndDomCollectionElementTypes()
    {
        const string source = """
            declare const map: Map<string, number>;
            const entries: [string, number][] = [...map];
            const wrongMap: [number, string] = entries[0];
            declare const set: Set<boolean>;
            const flags: boolean[] = [...set];
            const wrongSet: string = flags[0];
            declare const options: HTMLCollectionOf<HTMLOptionElement>;
            const values: string[] = [...options].map(option => option.value);
            const wrongDom: number = values[0];
            declare const optionCollection: HTMLOptionsCollection;
            const selected: boolean[] = [...optionCollection].map(option => option.selected);
            const wrongSelected: string = selected[0];
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(source);
        Assert.Equal(4, diagnostics.Length);
        Assert.Equal((3, 2322), (diagnostics[0].Line, diagnostics[0].Code));
        Assert.Equal((6, 2322), (diagnostics[1].Line, diagnostics[1].Code));
        Assert.Equal((9, 2322), (diagnostics[2].Line, diagnostics[2].Code));
        Assert.Equal((12, 2322), (diagnostics[3].Line, diagnostics[3].Code));
    }

    [Fact]
    public void SpreadDoesNotExtractFromMixedUnionWithNonIterableMember()
    {
        const string source = """
            interface IterableValue { [Symbol.iterator](): Iterator<string>; }
            declare const mixed: IterableValue | number;
            const spread = [...mixed];
            const keepsUnion: (IterableValue | number)[] = spread;
            const wrong: string[] = spread;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(source);
        Assert.DoesNotContain(diagnostics, static diagnostic => diagnostic.Line == 4);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((3, 2488), (diagnostic.Line, diagnostic.Code));
        Assert.Contains("number | IterableValue", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("[Symbol.iterator]", diagnostic.Message, StringComparison.Ordinal);
    }
}

