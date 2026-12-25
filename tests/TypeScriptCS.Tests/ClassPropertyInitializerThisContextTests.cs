namespace TypeScriptCS.Tests;

public sealed class ClassPropertyInitializerThisContextTests
{
    private const string Declarations = """
        interface Disposable {
          dispose(): void;
        }
        interface Event<T> {
          (listener: (e: T) => any, thisArgs?: any, disposables?: Disposable[]): Disposable;
        }
        class EventEmitter<T> {
          event!: Event<T>;
          fire(data: T): void { void data; }
        }
        class Model {
          private readonly _emitter = new EventEmitter<Model>();
          readonly onDidChange = this._emitter.event;
          fire(): void { this._emitter.fire(this); }
        }
        """;

    [Fact]
    public void InfersChainedFieldInitializerTypeThroughThis()
    {
        const string source = Declarations + """

            function listen(model: Model): void {
              model.onDidChange(e => {
                const typed: Model = e;
                void typed;
              });
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void PreservesListenerParameterTypeForIncompatibleCallback()
    {
        const string source = Declarations + """

            function listen(model: Model): void {
              model.onDidChange((e: number) => { void e; });
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("not assignable to parameter of type", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("Model", diagnostic.Message, StringComparison.Ordinal);
    }
}
