namespace TypeScriptCS.Tests;

public sealed class CircularSimplifyingConditionalRegressionTests
{
    [Fact]
    public void AllowsCircularlySelfConstrainingMappedAliasInGenericSignature()
    {
        // Reduced from circularlySimplifyingConditionalTypesNoCrash.ts. Instantiating the
        // generic signature's constraint re-enters Shared with the same type arguments while
        // resolving Shared's own declared constraint, before its mapped body is cached.
        const string source = """
            type Omit<T, K extends keyof T> = Pick<T, Exclude<keyof T, K>>;

            type Shared<
              InjectedProps,
              DecorationTargetProps extends Shared<InjectedProps, DecorationTargetProps>
            > = {
              [P in Extract<keyof InjectedProps, keyof DecorationTargetProps>]:
                InjectedProps[P] extends DecorationTargetProps[P]
                  ? DecorationTargetProps[P]
                  : never;
            };

            interface ComponentClass<P> {
              defaultProps?: Partial<P>;
            }

            interface InferableComponentEnhancerWithProps<TInjectedProps, TNeedsProps> {
              <P extends Shared<TInjectedProps, P>>(
                component: ComponentClass<P>,
              ): ComponentClass<Omit<P, keyof Shared<TInjectedProps, P>> & TNeedsProps> & {
                WrappedComponent: ComponentClass<P>;
              };
            }

            declare const enhancer: InferableComponentEnhancerWithProps<
              { id: string },
              { own: number }
            >;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2015"));
    }

    [Fact]
    public void PreservesExcessiveDepthForGenuineInfiniteRecursiveAliases()
    {
        const string source = """
            type Loop<T> = T extends any ? Loop<T> : never;
            type LoopResult = Loop<string>;
            type Recursive<T> = { [P in keyof T]: Recursive<T> };
            type Wrapped = { value: Recursive<[number, number]> };
            """;

        Assert.Equal(
            [
                (2, 19, 2589, "Type instantiation is excessively deep and possibly infinite."),
                (4, 25, 2589, "Type instantiation is excessively deep and possibly infinite."),
            ],
            TestCompiler.CompileDiagnosticsWithPositions(source, target: "es2015", sortByFile: false));
    }
}
