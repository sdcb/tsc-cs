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
}
