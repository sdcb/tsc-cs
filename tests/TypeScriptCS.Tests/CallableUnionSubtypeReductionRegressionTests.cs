namespace TypeScriptCS.Tests;

public sealed class CallableUnionSubtypeReductionRegressionTests
{
    [Fact]
    public void ReducesZeroArgumentFunctionInUseEffectEventConditionalUnion()
    {
        const string source = """
            type AnyFunction = (...args: any[]) => any;
            declare function useEffectEvent<T extends AnyFunction>(callback?: T): T;
            declare const unstable: ((event: MouseEvent) => boolean) | undefined;
            const outsidePressFn = useEffectEvent(
              typeof unstable === 'function' ? unstable : () => false,
            );
            const outsidePress =
              typeof unstable === 'function' ? outsidePressFn : unstable;
            declare const event: MouseEvent;
            export const value = typeof outsidePress === 'function' && !outsidePress(event);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void ReducesZeroArgumentSubtypeForBothBranchOrdersAndCallableInterfaces()
    {
        const string source = """
            export {};
            type One = (event: MouseEvent) => boolean;
            type Zero = () => boolean;
            interface OneCallable { (event: MouseEvent): boolean; }
            interface ZeroCallable { (): boolean; }
            declare const condition: boolean;
            declare const one: One;
            declare const zero: Zero;
            declare const oneCallable: OneCallable;
            declare const zeroCallable: ZeroCallable;
            declare const event: MouseEvent;

            const zeroFirst = condition ? zero : one;
            const oneFirst = condition ? one : zero;
            const interfaceZeroFirst = condition ? zeroCallable : oneCallable;
            const interfaceOneFirst = condition ? oneCallable : zeroCallable;
            zeroFirst(event);
            oneFirst(event);
            interfaceZeroFirst(event);
            interfaceOneFirst(event);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void ReducedCallableUnionStillRequiresItsRemainingArgument()
    {
        const string source = """
            export {};
            declare const condition: boolean;
            const handler = condition
              ? () => false
              : (event: MouseEvent) => false;
            handler();
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2554, diagnostic.Code);
        Assert.Contains("Expected 1 arguments, but got 0.", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RetainsFunctionUnionWithIncompatibleParameterTypes()
    {
        const string source = """
            export {};
            type Incompatible = ((value: string) => void) | ((value: number) => void);
            declare const incompatible: Incompatible;
            declare const text: string;
            incompatible(text);
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("is not assignable to parameter of type", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RetainsFunctionUnionWithIncompatibleReturnTypes()
    {
        const string source = """
            export {};
            type ValueFns = (() => number) | (() => string);
            declare const valueFns: ValueFns;
            const result = valueFns();
            const expected: string | number = result;
            const wrong: boolean = result;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.StartsWith(
            "Type 'string | number' is not assignable to type 'boolean'.",
            diagnostic.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void DoesNotReduceConcreteFunctionUnionToAnyReturningCandidate()
    {
        const string source = """
            export {};
            declare const condition: boolean;
            const handler = condition
              ? (value: unknown): any => 0
              : (value: string): boolean => false;
            const wrong: boolean = handler;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("(value: unknown) => any", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("(value: string) => boolean", diagnostic.Message, StringComparison.Ordinal);
    }
}
