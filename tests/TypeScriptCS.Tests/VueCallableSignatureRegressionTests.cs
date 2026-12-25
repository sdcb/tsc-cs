namespace TypeScriptCS.Tests;

public sealed class VueCallableSignatureRegressionTests
{
    [Fact]
    public void CallableUnionWithDifferentArityAcceptsWidestSignature()
    {
        const string source = """
            export {};
            declare const noop: () => void;
            declare const check: ((job: number) => boolean) | typeof noop;
            check(1);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2020"));
    }

    [Fact]
    public void CallableUnionStillRequiresCombinedParametersAndIntersections()
    {
        const string source = """
            export {};
            declare const noop: () => void;
            declare const check: ((job: number) => boolean) | typeof noop;
            check();
            declare const incompatible: ((x: string) => void) | ((x: number, y: boolean) => void);
            incompatible("a", true);
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source, target: "es2020");
        Assert.Equal([2554, 2345], diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Expected 1 arguments, but got 0.", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Contains("not assignable to parameter of type", diagnostics[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InterfaceExtendsCallableTypeAliasAndRetainsCallSignature()
    {
        const string source = """
            export {};
            type WatchStopHandle = () => void;
            interface WatchHandle extends WatchStopHandle {
              pause: () => void;
              stop: () => void;
            }
            declare let handle: WatchHandle;
            handle();
            handle.pause();
            handle.stop = handle;
            const stop: () => void = handle;
            void stop;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2020"));
    }

    [Fact]
    public void CallbackRestParameterReceivesContextualTupleAndForwardsIt()
    {
        const string source = """
            export {};
            type OnCleanup = (cleanupFn: () => void) => void;
            type WatchCallback = (
              value: number,
              oldValue: string,
              onCleanup: OnCleanup,
            ) => any;
            declare let callback: WatchCallback | null;
            if (callback) {
              const original = callback;
              callback = (...args) => original(...args);
            }
            declare let expressionCallback: WatchCallback | null;
            if (expressionCallback) {
              const original = expressionCallback;
              expressionCallback = function (...args) {
                return original(...args);
              };
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2020"));
    }

    [Fact]
    public void ObjectLiteralMethodBindsThisToContextualInterface()
    {
        const string source = """
            type Install<Options = any[]> = Options extends unknown[]
              ? (app: App, ...options: Options) => any
              : (app: App, options: Options) => any;
            type Plugin<Options = any[]> = Install<Options> & { install?: Install<Options> };
            interface App {
              use<Options extends unknown[]>(plugin: Plugin<Options>, ...options: Options): this;
              use<Options>(plugin: Plugin<Options>, options: Options): this;
              mixin(x: string): this;
            }
            declare let app: App;
            const value: App = {
              use(plugin: Plugin, ...options: any[]) { return app; },
              mixin(x) { return app; },
            };
            void value;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2018"));
    }

    [Fact]
    public void TrailingExpectErrorDirectiveSuppressesFollowingLine()
    {
        const string source = """
            export {};
            declare const condition: boolean;
            declare function consume(a: number, b: number, c: number): void;
            const values = [1, 2, 3];
            condition
              ? 1
              : // @ts-expect-error inline directive
                consume(...values);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "es2020"));
    }

    [Fact]
    public void DirectiveTextInsideStringLiteralDoesNotSuppressNextLine()
    {
        const string source = """
            export {};
            const message = "// @ts-expect-error";
            const wrong: number = "bad";
            void [message, wrong];
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source, target: "es2020"));
        Assert.Equal(2322, diagnostic.Code);
    }
}


