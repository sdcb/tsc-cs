namespace TypeScriptCS.Tests;

public sealed class VueHelperCallInferenceRegressionTests
{
    [Fact]
    public void ConditionalAliasInstantiationIdentityDoesNotLeakIntoLaterHelperCall()
    {
        const string source = """
            const RESOLVE_DYNAMIC_COMPONENT: unique symbol = Symbol()
            const MERGE_PROPS: unique symbol = Symbol()
            const RENDER_SLOT: unique symbol = Symbol()

            interface CallExpression {
              type: 1
              callee: string | symbol
              arguments: unknown[]
            }

            interface RenderSlotCall extends CallExpression {
              callee: typeof RENDER_SLOT
            }

            interface ExpressionNode {
              type: number
            }

            interface ObjectExpression {
              type: 2
            }

            type PropsExpression = ObjectExpression | CallExpression | ExpressionNode
            type InferCodegenNodeType<T> = T extends typeof RENDER_SLOT
              ? RenderSlotCall
              : CallExpression

            declare function createCallExpression<T extends CallExpression['callee']>(
              callee: T,
              args?: CallExpression['arguments'],
            ): InferCodegenNodeType<T>

            interface Context {
              helper<T extends symbol>(name: T): T
            }

            declare const context: Context
            declare let propsExpression: PropsExpression | undefined

            function first(): string | symbol | CallExpression {
              return createCallExpression(context.helper(RESOLVE_DYNAMIC_COMPONENT), [])
            }

            function second() {
              propsExpression = createCallExpression(context.helper(MERGE_PROPS), [])
              return propsExpression
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, strict: true));
    }

    [Fact]
    public void HelperStillRejectsArgumentOutsideSymbolConstraint()
    {
        const string source = """
            interface Context {
              helper<T extends symbol>(name: T): T
            }

            declare const context: Context
            context.helper('not a symbol')
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, strict: true));
        Assert.Equal(2345, diagnostic.Code);
    }
}
