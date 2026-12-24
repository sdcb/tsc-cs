namespace TypeScriptCS.Tests;

public sealed class FloatingArrowInheritanceRegressionTests
{
    private const string ReactLikeProps = """
        declare namespace JSX {
          interface IntrinsicElements {
            svg: SVGProps;
          }
        }
        interface Component<P = {}, S = {}> { props: P; state: S }
        type ComponentClass<P> = new (props: P) => Component<P>;
        type FunctionComponent<P> = (props: P) => unknown;
        type JSXElementConstructor<P> = FunctionComponent<P> | ComponentClass<P>;
        type ComponentProps<T extends keyof JSX.IntrinsicElements | JSXElementConstructor<any>> =
          T extends JSXElementConstructor<infer P> ? P
          : T extends keyof JSX.IntrinsicElements ? JSX.IntrinsicElements[T]
          : {};
        type PropsWithoutRef<P> =
          P extends any ? ('ref' extends keyof P ? Omit<P, 'ref'> : P) : P;
        type PropsWithRef<P> =
          'ref' extends keyof P
            ? P extends { ref?: infer R | undefined }
              ? string extends R ? PropsWithoutRef<P> & { ref?: Exclude<R, string> | undefined } : P
              : P
            : P;
        type ComponentPropsWithRef<T extends keyof JSX.IntrinsicElements | JSXElementConstructor<any>> =
          T extends (new (props: infer P) => Component<any, any>)
            ? PropsWithoutRef<P> & { ref?: unknown }
            : PropsWithRef<ComponentProps<T>>;
        interface SVGProps {
          fill?: string;
          width?: string | number;
          ref?: LegacyRef<SelfBox>;
        }
        interface SelfBox {
          fill?: string;
          next?: SelfBox;
          touch(): this;
        }
        type RefObject<T> = { readonly current: T | null };
        type LegacyRef<T> = string | RefObject<T> | null;
        """;

    [Fact]
    public void InterfaceHeritageMaterializesConditionalIntersectionWithThisReturningMember()
    {
        const string source = ReactLikeProps + """
            interface FloatingArrowProps extends ComponentPropsWithRef<'svg'> {
              context: { placement: string };
            }
            type DirectProps = ComponentPropsWithRef<'svg'>;
            declare const directProps: DirectProps;
            const directFill: string | undefined = directProps.fill;
            function arrow(props: FloatingArrowProps) {
              const {context, ...rest} = props;
              const fill: string | undefined = rest.fill;
              const ref: LegacyRef<SelfBox> | undefined = rest.ref;
              return {context, fill, ref};
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void InterfaceHeritageInheritedPropertyRetainsConcreteType()
    {
        const string source = ReactLikeProps + """
            interface FloatingArrowProps extends ComponentPropsWithRef<'svg'> {
              context: { placement: string };
            }
            function arrow(props: FloatingArrowProps) {
              const {context, ...rest} = props;
              const wrong: number = rest.fill;
              return {context, wrong};
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2022"));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("string | undefined", diagnostic.Message);
    }

    private const string ConditionalProps = """
        interface SelfBox {
          touch(): this;
          next?: SelfBox;
        }
        type RefObject<T> = { readonly current: T | null };
        type SelectProps<T> =
          T extends RefObject<SelfBox>
            ? { matched: string; shared: string; ref?: string | RefObject<SelfBox> | null }
            : { fallback: number; shared: string; ref?: string | RefObject<SelfBox> | null };
        """;

    [Fact]
    public void ConditionalHeritageSelectsMatchingAndFallbackBranches()
    {
        const string source = ConditionalProps + """
            interface MatchedProps extends SelectProps<RefObject<SelfBox>> {}
            interface FallbackProps extends SelectProps<{ readonly current: { other: true } | null }> {}
            declare const matched: MatchedProps;
            declare const fallback: FallbackProps;
            const matchedValue: string = matched.matched;
            const matchedShared: string = matched.shared;
            const fallbackValue: number = fallback.fallback;
            const fallbackShared: string = fallback.shared;
            const matchedRef: string | RefObject<SelfBox> | null | undefined = matched.ref;
            const fallbackRef: string | RefObject<SelfBox> | null | undefined = fallback.ref;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2022"));
    }

    [Fact]
    public void ConditionalHeritageDoesNotMergeInheritedBranches()
    {
        const string source = ConditionalProps + """
            interface MatchedProps extends SelectProps<RefObject<SelfBox>> {}
            interface FallbackProps extends SelectProps<{ readonly current: { other: true } | null }> {}
            declare const matched: MatchedProps;
            declare const fallback: FallbackProps;
            matched.fallback;
            fallback.matched;
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source, target: "es2022");
        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, static diagnostic => Assert.Equal(2339, diagnostic.Code));
    }
}

