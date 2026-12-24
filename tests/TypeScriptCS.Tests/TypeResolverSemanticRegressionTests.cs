namespace TypeScriptCS.Tests;

public sealed class TypeResolverSemanticRegressionTests
{
    [Fact]
    public void PreservesMixedGenericCreateElementOverloadReturnType()
    {
        const string source = """
            interface Doc {
              createElement<K extends keyof HTMLElementTagNameMap>(tagName: K, options?: ElementCreationOptions): HTMLElementTagNameMap[K];
              createElement<K extends keyof HTMLElementDeprecatedTagNameMap>(tagName: K, options?: ElementCreationOptions): HTMLElementDeprecatedTagNameMap[K];
              createElement(tagName: string, options?: ElementCreationOptions): HTMLElement;
            }
            declare const doc: Doc;
            const box = doc.createElement('div');
            const asDiv: HTMLDivElement = box;
            const asSpan: HTMLSpanElement = doc.createElement('span');
            const wideTag: string = 'div';
            const fallback: HTMLElement = doc.createElement(wideTag);
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void RejectsWrongMixedGenericOverloadResultAndKeepsStringFallback()
    {
        const string source = """
            interface Doc {
              createElement<K extends keyof HTMLElementTagNameMap>(tagName: K, options?: ElementCreationOptions): HTMLElementTagNameMap[K];
              createElement<K extends keyof HTMLElementDeprecatedTagNameMap>(tagName: K, options?: ElementCreationOptions): HTMLElementDeprecatedTagNameMap[K];
              createElement(tagName: string, options?: ElementCreationOptions): HTMLElement;
            }
            declare const doc: Doc;
            const spanAsDiv: HTMLDivElement = doc.createElement('span');
            const wideTag: string = 'div';
            const fallbackAsDiv: HTMLDivElement = doc.createElement(wideTag);
            """;

        var diagnostics = CompileCheck(source);

        Assert.Equal([(7, 7, 2741), (9, 7, 2741)], diagnostics.Select(static item => (item.Line, item.Column, item.Code)).ToArray());
        Assert.Contains("in type 'HTMLSpanElement'", diagnostics[0].Message);
        Assert.Contains("required in type 'HTMLDivElement'", diagnostics[0].Message);
        Assert.Contains("in type 'HTMLElement'", diagnostics[1].Message);
        Assert.Contains("required in type 'HTMLDivElement'", diagnostics[1].Message);
    }

    [Fact]
    public void ContextualReturnTypeDoesNotOverrideMixedGenericOverloadInference()
    {
        const string source = """
            interface Create {
              create<K extends 'div' | 'span'>(tag: K): { tag: K };
              create(tag: string): { tag: string };
            }
            declare const create: Create;
            const div: { tag: 'div' } = create.create('div');
            const spanFromDiv: { tag: 'span' } = create.create('div');
            const wrongDiv: { tag: 'div' } = create.create('span');
            const wide: { tag: string } = create.create('div');
            """;

        var diagnostics = CompileCheck(source);

        Assert.Equal([(7, 7, 2322), (8, 7, 2322)], diagnostics.Select(static item => (item.Line, item.Column, item.Code)).ToArray());
        Assert.Contains("Type '{ tag: \"div\"; }'", diagnostics[0].Message);
        Assert.Contains("type '{ tag: \"span\"; }'", diagnostics[0].Message);
        Assert.Contains("Type '{ tag: \"span\"; }'", diagnostics[1].Message);
        Assert.Contains("type '{ tag: \"div\"; }'", diagnostics[1].Message);
    }

    [Fact]
    public void ProvisionalObjectSpreadReturnPreservesNestedProperties()
    {
        const string source = """
            interface State {
              x: number;
              y: number;
              rects: {
                reference: { height: number };
                floating: { height: number };
              };
            }
            function withHeight(state: State, height: number) {
              return {
                ...state,
                rects: {
                  ...state.rects,
                  floating: { ...state.rects.floating, height },
                },
              };
            }
            declare const state: State;
            const updated = withHeight(state, 10);
            const x: number = updated.x;
            const height: number = updated.rects.floating.height;
            const badX: string = updated.x;
            const badHeight: string = updated.rects.floating.height;
            const badReference: string = updated.rects.reference.height;
            function accept(value: State): void {}
            accept(updated);
            """;

        var diagnostics = CompileCheck(source);

        Assert.Equal([(22, 7, 2322), (23, 7, 2322), (24, 7, 2322)], diagnostics.Select(static item => (item.Line, item.Column, item.Code)).ToArray());
        Assert.All(diagnostics, static item => Assert.Equal("Type 'number' is not assignable to type 'string'.", item.Message));
    }

    [Fact]
    public void ProvisionalGenericSpreadReturnRetainsParameterAndExplicitProperties()
    {
        const string source = """
            function extend<T extends { id: number }>(source: T, label: string) {
              return { ...source, label };
            }
            declare const item: { id: number; title: string };
            const merged = extend(item, 'label');
            const id: number = merged.id;
            const title: string = merged.title;
            const label: string = merged.label;
            const badId: string = merged.id;
            const badLabel: number = merged.label;

            function withFlag<T>(source: T) {
              return { ...source, flag: true };
            }
            const flagged = withFlag({ title: 'value' });
            const flaggedTitle: string = flagged.title;
            const flag: boolean = flagged.flag;
            const badTitle: number = flagged.title;
            """;

        var diagnostics = CompileCheck(source);

        Assert.Equal([(9, 7, 2322), (10, 7, 2322), (18, 7, 2322)], diagnostics.Select(static item => (item.Line, item.Column, item.Code)).ToArray());
        Assert.Equal("Type 'number' is not assignable to type 'string'.", diagnostics[0].Message);
        Assert.Equal("Type 'string' is not assignable to type 'number'.", diagnostics[1].Message);
        Assert.Equal("Type 'string' is not assignable to type 'number'.", diagnostics[2].Message);
    }

    [Fact]
    public void ProvisionalSpreadReturnUsesLaterExplicitPropertyType()
    {
        const string source = """
            interface Base {
              x: number;
              y: string;
              optional?: boolean;
            }
            function overrideX(source: Base) {
              return { ...source, x: 'changed' };
            }
            declare const base: Base;
            const changed = overrideX(base);
            const x: string = changed.x;
            const y: string = changed.y;
            const optional: boolean | undefined = changed.optional;
            const badX: number = changed.x;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal((14, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Type 'string' is not assignable to type 'number'.", diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2022", strict: true, sortByFile: false);
}
