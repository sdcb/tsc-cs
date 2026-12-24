namespace TypeScriptCS.Tests;

public sealed class LitDomInferenceRegressionTests
{
    [Fact]
    public void ObjectLiteralMethodThisContextualizesAssignedElementsFilter()
    {
        const string source = """
            declare class ReactiveElement {
              readonly renderRoot: HTMLElement | DocumentFragment;
            }
            interface QueryAssignedNodesOptions extends AssignedNodesOptions {
              slot?: string;
            }
            interface QueryAssignedElementsOptions extends QueryAssignedNodesOptions {
              selector?: string;
            }
            declare function describeProperty(
              obj: object,
              name: PropertyKey,
              descriptor: PropertyDescriptor,
            ): unknown;
            function queryAssignedElements(options?: QueryAssignedElementsOptions) {
              return <V extends Array<Element>>(obj: object, name: PropertyKey) => {
                const {slot, selector} = options ?? {};
                const slotSelector = `slot${slot ? `[name=${slot}]` : ':not([name])'}`;
                return describeProperty(obj, name, {
                  get(this: ReactiveElement): V {
                    const slotEl = this.renderRoot?.querySelector<HTMLSlotElement>(slotSelector);
                    const elements = slotEl?.assignedElements(options) ?? [];
                    return (
                      selector === undefined
                        ? elements
                        : elements.filter((node) => node.matches(selector))
                    ) as V;
                  },
                });
              };
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void OptionalAssignedElementsCallUsesNullishFallbackArrayContext()
    {
        const string source = """
            declare const slotEl: HTMLSlotElement | undefined;
            declare const options: AssignedNodesOptions | undefined;
            declare const selector: string;
            const elements = slotEl?.assignedElements(options) ?? [];
            const matched = elements.filter((node) => node.matches(selector));
            const nodeName: string = matched[0].nodeName;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void OptionalAssignedElementsFilterStillRejectsInvalidMatchesArgument()
    {
        const string source = """
            declare const slotEl: HTMLSlotElement | undefined;
            const elements = slotEl?.assignedElements() ?? [];
            const invalid = elements.filter((node) => node.matches(123));
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(3, diagnostic.Line);
        Assert.Equal(2769, diagnostic.Code);
    }

    [Fact]
    public void NonNullAssertionPropagatesContextualReturnToGenericQuerySelector()
    {
        const string source = """
            class CustomElement extends HTMLElement {
              custom = 1;
            }
            declare const container: HTMLElement;
            declare const elementName: string;
            declare function create<T extends {a: number} = {a: number}>(): T | null;
            const queried: CustomElement = container.querySelector(elementName)!;
            const explicitQuery: CustomElement = container.querySelector<CustomElement>(elementName)!;
            const slot: HTMLSlotElement = container.querySelector<HTMLSlotElement>("slot")!;
            const explicitSlot: HTMLSlotElement = container.querySelector<HTMLSlotElement>("slot")!;
            const created: {a: number; b: string} = create()!;
            const value: number = queried.custom;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void NonNullAssertionKeepsElementAndGenericIncompatibilityDiagnostics()
    {
        const string source = """
            class CustomElement extends HTMLElement {
              custom = 1;
            }
            declare const container: HTMLElement;
            declare const elementName: string;
            declare function create<T extends {a: number} = {a: number}>(): T | null;
            const badNumber: number = container.querySelector(elementName)!;
            const badCustom: CustomElement = container.querySelector<HTMLElement>(elementName)!;
            const badGeneric: number = create()!;
            const badLiteral: number = container.querySelector<HTMLSlotElement>("slot")!;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(source);
        Assert.Equal(
            [(7, 2322), (8, 2741), (9, 2322), (10, 2322)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Code)).ToArray());
    }

    [Fact]
    public void ObjectLiteralMethodExplicitThisStillReportsInvalidElementMember()
    {
        const string source = """
            declare class ReactiveElement {
              readonly renderRoot: HTMLElement | DocumentFragment;
            }
            const descriptor = {
              get(this: ReactiveElement) {
                const elements = this.renderRoot?.querySelector<HTMLSlotElement>("slot")?.assignedElements() ?? [];
                return elements.filter((node) => node.notAnElementMember());
              },
            };
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(7, diagnostic.Line);
        Assert.Equal(2339, diagnostic.Code);
    }
}
