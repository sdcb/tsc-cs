namespace TypeScriptCS.Tests;

public sealed class ArrayIsArrayNegativeNarrowingRegressionTests
{
    [Fact]
    public void NegatedArrayGuardNarrowsNestedDiscriminantToPropertyCarrier()
    {
        const string source = """
            const isArray: typeof Array.isArray = Array.isArray;

            enum NodeTypes {
              TEXT = 1,
              INTERPOLATION = 2,
              JS_OBJECT_EXPRESSION = 3,
            }

            interface TextNode { type: NodeTypes.TEXT; content: string }
            interface InterpolationNode { type: NodeTypes.INTERPOLATION; content: string }
            interface Property { key: string; value: unknown }
            interface SlotsObjectExpression {
              type: NodeTypes.JS_OBJECT_EXPRESSION;
              properties: Property[];
            }

            type TemplateChildNode = TextNode | InterpolationNode | SlotsObjectExpression;
            interface VNodeCall {
              children: TemplateChildNode[] | TemplateChildNode | undefined;
            }

            export function readSlots(node: VNodeCall) {
              if (
                node.children &&
                !isArray(node.children) &&
                node.children.type === NodeTypes.JS_OBJECT_EXPRESSION
              ) {
                const properties: Property[] = node.children.properties;
                void properties;
              }
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true));
    }

    [Fact]
    public void NegatedArrayGuardCarriesNarrowedPrefixThroughRootUnion()
    {
        const string source = """
            const isArray: typeof Array.isArray = Array.isArray;

            enum NodeTypes {
              TEXT = 1,
              JS_OBJECT_EXPRESSION = 3,
            }

            interface TextNode { type: NodeTypes.TEXT; content: string }
            interface SlotsObjectExpression {
              type: NodeTypes.JS_OBJECT_EXPRESSION;
              properties: string[];
            }
            type Child = TextNode | SlotsObjectExpression;

            type ArrayHolder = { children: Child[] | Child | undefined };
            type PlainHolder = { children: Child | undefined };

            export function readSlots(holder: ArrayHolder | PlainHolder) {
              if (
                holder.children &&
                !isArray(holder.children) &&
                holder.children.type === NodeTypes.JS_OBJECT_EXPRESSION
              ) {
                const properties: string[] = holder.children.properties;
                void properties;
              }
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true));
    }

    [Fact]
    public void ArrayGuardPreservesPositiveBranchAndDirectUnionNegation()
    {
        const string source = """
            const isArray: typeof Array.isArray = Array.isArray;

            interface Payload { payload: string }
            interface Options { options: number[] }

            export function inspect(value: Payload[] | Options) {
              if (isArray(value)) {
                const first: Payload | undefined = value[0];
                const joined: string = value.map(item => item.payload).join(',');
                void first;
                void joined;
              } else {
                const options: number[] = value.options;
                void options;
              }
            }

            export function inspectHolder(holder: { children: Payload[] | Options }) {
              if (isArray(holder.children)) {
                const first: Payload | undefined = holder.children[0];
                void first;
              } else {
                const options: number[] = holder.children.options;
                void options;
              }
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022", strict: true));
    }

    [Fact]
    public void NegatedArrayGuardPreservesUnknownAnyObjectsAndRemainingUnionDiagnostics()
    {
        const string source = """
            const isArray: typeof Array.isArray = Array.isArray;

            interface Named { name: string }
            interface Options { options: number[] }

            export function unknownValue(value: unknown) {
              if (!isArray(value)) {
                const invalid: string = value;
                void invalid;
              }
            }

            export function anyValue(value: any) {
              if (!isArray(value)) {
                return value.missing;
              }
              return undefined;
            }

            export function concrete(value: Named) {
              if (!isArray(value)) {
                return value.name;
              }
              return undefined;
            }

            export function allArrays(value: Named[] | string[]) {
              if (!isArray(value)) {
                const impossible: never = value;
                void impossible;
              }
            }

            export function remainingUnion(value: Named[] | Options) {
              if (!isArray(value)) {
                return value.missing;
              }
              return undefined;
            }
            """;

        Assert.Equal(
            [
                (8, 2322, "Type 'unknown' is not assignable to type 'string'."),
                (36, 2339, "Property 'missing' does not exist on type 'Options'."),
            ],
            TestCompiler.CompileDiagnosticsWithLineCode(source, target: "es2022", strict: true));
    }
}
