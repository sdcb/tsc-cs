namespace TypeScriptCS.Tests;

public sealed class ContextualTypePropagationRegressionTests
{
    [Fact]
    public void LogicalOrContextualizesFallbackCallbacks()
    {
        const string source = """
            declare const maybeFn: ((value: string) => string) | undefined;
            export const fn = maybeFn || (value => value.toUpperCase());
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void LogicalOrKeepsTypedArrayElementBeforeSpread()
    {
        const string source = """
            declare const auto: {
              overflows?: Array<{ placement: 'top' | 'bottom'; overflows: number[] }>;
            } | undefined;
            export function sortOverflows() {
              const all = [
                ...(auto?.overflows || []),
                { placement: 'top' as const, overflows: [1, 2] },
              ];
              const amount = ({ overflows }: (typeof all)[number]) =>
                overflows[0] + overflows[1];
              return all.sort((a, b) => amount(a) - amount(b));
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void TrailingEmptyArrayUsesOtherConditionalBranchType()
    {
        const string source = """
            declare const maybe: string[] | undefined;
            const values = maybe ? maybe : [];
            const rejected: never = values;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("Type 'string[]' is not assignable to type 'never'.", diagnostic.Message);
        Assert.DoesNotContain("any[]", diagnostic.Message);
    }

    [Fact]
    public void DeclaredLiteralUnionsAreNotWidenedDuringLocalAssignments()
    {
        const string source = """
            interface Props {
              focus?: boolean | 'auto' | undefined;
            }
            export function select(
              { focus = 'auto' }: Props,
              mode: 'auto' | number,
            ) {
              const selectedFocus: 'auto' | boolean = focus;
              const selectedMode: 'auto' | number = mode;
              return { selectedFocus, selectedMode };
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void ArrayLiteralOverloadChoiceContextualizesReadonlyMapEntries()
    {
        const string source = """
            type K = 'select' | 'combobox' | 'label';
            type V = 'listbox' | false;
            const map = new Map<K, V>([
              ['select', 'listbox'],
              ['combobox', 'listbox'],
              ['label', false],
            ]);
            const nested = new Map<K, Array<[K, V]>>([
              ['select', [['select', 'listbox']]],
            ]);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void GenericReturnContextPreservesLiteralMembersInPrimitiveUnion()
    {
        const string source = """
            interface Props {
              'aria-expanded'?: boolean | 'true' | 'false';
            }
            declare function useMemo<T>(factory: () => T, deps: readonly unknown[]): T;
            declare const open: boolean;
            const reference: Props = useMemo(() => ({
              'aria-expanded': open ? 'true' : 'false',
            }), []);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void GenericMemoAssertionUsesCallbackReturnInference()
    {
        const string source = """
            type BivariantCallback<T extends (...args: any[]) => any> = {
              bivariance(...args: Parameters<T>): ReturnType<T>;
            }['bivariance'];
            type ReferenceType = { contextElement?: Element } | Element;
            type Prettify<T> = { [K in keyof T]: T[K] } & {};
            interface Base<RT extends ReferenceType = ReferenceType> {
              refs: { setReference: (node: RT | null) => void };
            }
            interface Extended<RT> {
              setReference: BivariantCallback<(node: RT | null) => void>;
            }
            type Combined<RT extends ReferenceType> = Prettify<Base & { refs: Extended<RT> }>;
            declare function useMemo<T>(factory: () => T, deps: readonly unknown[]): T;
            function allowedAssertion<RT extends ReferenceType>() {
              const refs = {setReference: (node: RT | null) => { void node; }};
              return useMemo(() => ({refs}), [refs]) as Combined<RT>;
            }
            function rejectedAnnotation<RT extends ReferenceType>() {
              const refs = {setReference: (node: RT | null) => { void node; }};
              const result: Combined<RT> = useMemo(() => ({refs}), [refs]);
              return result;
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("The types of 'refs.setReference' are incompatible", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OptionalMethodCallKeepsOverloadCallbackContext()
    {
        const string source = """
            interface Node { id: string | undefined; parentId: string | null }
            interface Tree { nodesRef: { current: Array<Node> } }
            declare const tree: Tree | null;
            const found = tree?.nodesRef.current.find((node) => node.id === 'x');
            declare const arr: Node[] | undefined;
            const optional = arr?.find((node) => node.parentId === null);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void GenericIdentityConditionalInfersForwardRefPropsParameter()
    {
        const string source = """
            type PropsWithoutRef<P> =
              P extends any ? ('ref' extends keyof P ? Omit<P, 'ref'> : P) : P;
            interface Render<T, P = {}> {
              (props: P, ref: T): unknown;
            }
            declare function forwardRef<T, P = {}>(
              render: Render<T, PropsWithoutRef<P>>,
            ): { props: PropsWithoutRef<P> & { ref: T } };
            interface FloatingArrowProps {
              context: { placement: string };
              ref?: unknown;
            }
            declare function FloatingArrow(
              props: FloatingArrowProps,
              ref: { tag: 'div' },
            ): unknown;
            const component = forwardRef(FloatingArrow);
            const props: FloatingArrowProps = component.props;
            const context = component.props.context;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void IndexedMethodEventHandlerRemainsBivariant()
    {
        const string source = """
            type EventHandler<E> = { bivarianceHack(event: E): void }['bivarianceHack'];
            interface BaseEvent { type: string }
            interface MouseEvent extends BaseEvent { clientX: number }
            interface PointerEvent extends MouseEvent { pointerId: number }
            declare const pointerHandler: (event: PointerEvent) => void;
            const clickHandler: EventHandler<MouseEvent> = pointerHandler;
            declare const invalid: (event: number) => void;
            const bad: EventHandler<MouseEvent> = invalid;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2322, diagnostic.Code);
    }

    [Fact]
    public void EmptyObjectFallbackAdoptsAllOptionalNullishContextType()
    {
        const string source = """
            interface Config { platform?: { name: string }; x?: number }
            declare const options: Partial<Config> | undefined;
            const merged = options ?? {};
            const platform = merged.platform;
            const name: string | undefined = platform?.name;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void EmptyObjectLiteralStillReportsMissingRequiredProperty()
    {
        const string source = """
            const missing: { required: number } = {};
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2741, diagnostic.Code);
    }

    [Fact]
    public void InterfaceHeritageIntersectionPreservesInheritedPropsForRest()
    {
        const string source = """
            declare namespace JSX {
              interface IntrinsicElements {
                svg: { fill?: string; width?: string | number; height?: string | number };
              }
            }
            type ComponentProps<T> = T extends keyof JSX.IntrinsicElements
              ? JSX.IntrinsicElements[T]
              : never;
            type PropsWithRef<T> = ComponentProps<T> & { ref?: unknown };
            interface FloatingArrowProps extends PropsWithRef<'svg'> {
              context: { placement: string };
              width?: number;
              height?: number;
            }
            function arrow(props: FloatingArrowProps) {
              const direct: string | undefined = props.fill;
              const { context, width, height, ...rest } = props;
              const fill: string | undefined = rest.fill;
              return { context, rest, direct, fill };
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void LogicalOperandsForwardReturnContextToGenericOverloads()
    {
        const string source = """
            interface Element { tag: string }
            interface HtmlElement extends Element { style: object }
            interface Queryable {
              query<K extends 'div' | 'span'>(selector: K): { div: HtmlElement; span: HtmlElement }[K] | null;
              query<E extends Element = Element>(selector: string): E | null;
            }
            declare const queryable: Queryable;
            declare const fallback: HtmlElement;
            export function fromOr(): HtmlElement {
              return queryable.query(`[${'x'}]`) || fallback;
            }
            export function fromNullish(): HtmlElement {
              return queryable.query(`[${'x'}]`) ?? fallback;
            }
            declare function id<T extends Element = Element>(): T;
            export function fromAnd(): HtmlElement {
              return id() && fallback;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void UncontextualizedBlockArrowInfersReturnTypeFromBody()
    {
        const string source = """
            const add = (x: number) => {
              return x + 1;
            };
            const shown: never = add;
            const wrong: string = add(1);
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source, target: "es2022");
        Assert.Equal([2322, 2322], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Type '(x: number) => number' is not assignable to type 'never'.", diagnostics[0].Message);
        Assert.Contains("Type 'number' is not assignable to type 'string'.", diagnostics[1].Message);
    }
}
