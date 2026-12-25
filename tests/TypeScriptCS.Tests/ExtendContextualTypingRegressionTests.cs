namespace TypeScriptCS.Tests;

public sealed class ExtendContextualTypingRegressionTests
{
    [Fact]
    public void ObjectAssignExtensionContextualizesAssertedSourceObjectLiteral()
    {
        const string source = """
            type PublicPropertiesMap = Record<string, (i: { ctx: string }) => unknown>
            declare const map: PublicPropertiesMap
            declare const extend: typeof Object.assign

            extend(map, {
              $set: i => i.ctx,
              $delete: i => i.ctx,
            } as PublicPropertiesMap)

            Object.assign(map, ({
              $mount: i => i.ctx,
            } as PublicPropertiesMap))

            const angle = <PublicPropertiesMap>{
              $destroy: i => i.ctx,
            }

            declare function merge<T extends {}, U>(target: T, source: U): T & U
            merge(map, { $slots: i => i.ctx } as PublicPropertiesMap)

            void angle
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void TypeAssertionTargetContextuallyTypesNestedAggregatesAndCallbacks()
    {
        const string source = """
            type Fn = (i: { marker: string }) => unknown
            type PMap = Record<string, Fn>

            const array = [i => i.marker] as Fn[]
            const tuple = [i => i.marker] as [Fn]
            const nested = { wrap: { $set: i => i.marker } } as { wrap: PMap }
            const nestedArray = [{ $set: i => i.marker }] as PMap[]
            const functionLiteral = {
              $set: function (i) {
                return i.marker
              },
            } as PMap
            const chained = { $set: i => i.marker } as PMap as PMap
            const satisfiedArrow = (i => i.marker) satisfies Fn
            const satisfiedArray = [i => i.marker] satisfies Fn[]
            const satisfiedNested = { wrap: { $set: i => i.marker } } satisfies { wrap: PMap }

            void array
            void tuple
            void nested
            void nestedArray
            void functionLiteral
            void chained
            void satisfiedArrow
            void satisfiedArray
            void satisfiedNested
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void UnassertedOrUnknownMaskedSourceStillReportsImplicitAny()
    {
        const string source = """
            type Fn = (i: { marker: string }) => unknown
            type PMap = Record<string, Fn>
            declare const map: PMap
            declare const extend: typeof Object.assign

            extend(map, {
              $set: i => i.marker,
            })

            const masked = ({
              $set: i => i.marker,
            } as unknown) as PMap

            void masked
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);

        Assert.Equal([7006, 7006], diagnostics.Select(static diagnostic => diagnostic.Code));
        Assert.All(
            diagnostics,
            static diagnostic => Assert.Equal("Parameter 'i' implicitly has an 'any' type.", diagnostic.Message));
    }

    [Fact]
    public void AssertionDoesNotOverrideGenericArgumentInference()
    {
        const string source = """
            interface Context<T> {
              Provider: (props: { value: T; children?: unknown }) => unknown;
              Consumer: (props: { children: (value: T) => unknown }) => unknown;
              displayName?: string;
            }
            type FieldErrors<T> = { [K in keyof T]?: string };
            interface FormState<T> { errors: FieldErrors<T> }
            interface UseFormGetFieldState<T> { (formState: FormState<T>): void }
            interface UseFormReturn<T extends Record<string, any>> {
              getFieldState: UseFormGetFieldState<T>;
            }
            declare function useContext<T>(context: Context<T>): T;
            declare const HookFormContext: Context<UseFormReturn<Record<string, any>> | null>;
            export const useFormContext = <T extends Record<string, any>>(): UseFormReturn<T> =>
              useContext(HookFormContext) as UseFormReturn<T>;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }
}
