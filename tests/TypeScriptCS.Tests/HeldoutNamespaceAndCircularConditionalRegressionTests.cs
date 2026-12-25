namespace TypeScriptCS.Tests;

public sealed class HeldoutNamespaceAndCircularConditionalRegressionTests
{
    [Fact]
    public void NamespaceTypeParameterConstraintResolvesInDeclaringResolver()
    {
        var diagnostics = TestCompiler.CompileDiagnostics("""
            export = React;
            export as namespace React;

            declare namespace React {
              type ReactNode = string;
              type JSXElementConstructor<P> = (props: P) => ReactNode;
              type LazyExoticComponent<T extends JSXElementConstructor<any>> = {
                readonly _result: T;
              };
            }

            declare global {
              type UnwrapLazy<C> = C extends React.LazyExoticComponent<infer T> ? T : never;
            }
            """, module: "commonjs");

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void SelfConstrainedMappedConditionalDoesNotReportExcessiveInstantiation()
    {
        var diagnostics = TestCompiler.CompileDiagnostics("""
            type Omit<T, K extends keyof T> = Pick<T, Exclude<keyof T, K>>;

            type Shared<
                InjectedProps,
                DecorationTargetProps extends Shared<InjectedProps, DecorationTargetProps>
                > = {
                    [P in Extract<keyof InjectedProps, keyof DecorationTargetProps>]:
                        InjectedProps[P] extends DecorationTargetProps[P] ? DecorationTargetProps[P] : never;
                };

            interface ComponentClass<P> {
                defaultProps?: Partial<P>;
            }

            interface InferableComponentEnhancerWithProps<TInjectedProps, TNeedsProps> {
                <P extends Shared<TInjectedProps, P>>(
                    component: ComponentClass<P>
                ): ComponentClass<Omit<P, keyof Shared<TInjectedProps, P>> & TNeedsProps> & { WrappedComponent: ComponentClass<P> }
            }

            interface Connect {
                <TStateProps, TOwnProps>(mapStateToProps: unknown): InferableComponentEnhancerWithProps<TStateProps, TOwnProps>;
                <TDispatchProps, TOwnProps>(
                    mapStateToProps: null | undefined,
                    mapDispatchToProps: unknown,
                    mergeProps: null | undefined,
                    options: unknown
                ): InferableComponentEnhancerWithProps<TDispatchProps, TOwnProps>;
            }

            declare var connect: Connect;

            const myStoreConnect: Connect = function(
                mapStateToProps?: any,
                mapDispatchToProps?: any,
                mergeProps?: any,
                options: unknown = {},
            ) {
                return connect(
                    mapStateToProps,
                    mapDispatchToProps,
                    mergeProps,
                    options,
                );
            };

            export {};
            """, target: "es2015");

        Assert.Empty(diagnostics);
    }
}
