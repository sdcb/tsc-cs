namespace TypeScriptCS.Tests;

public sealed class AsyncMethodReturnedObjectLiteralInferenceTests
{
    [Fact]
    public void InfersObjectLiteralGettersAndMethodsInAsyncImplementationReturns()
    {
        const string source = """
            interface Thenable<T> {
              then<R = T>(onfulfilled?: (value: T) => R): Thenable<R>;
            }
            type ProviderResult<T> = T | undefined | null | Thenable<T | undefined | null>;
            interface Item { name: string; }
            interface Navigation<T> { next(from: T): T; }
            interface Provider<T> { getChildren(element?: T): T[]; }
            interface SymbolTreeModel<T> {
              provider: Provider<T>;
              message: string | undefined;
              navigation?: Navigation<T>;
              dispose?(): void;
            }
            interface SymbolTreeInput<T> {
              resolve(): ProviderResult<SymbolTreeModel<T>>;
            }

            class Model implements Navigation<Item> {
              next(from: Item): Item { return from; }
            }
            class ProviderImpl implements Provider<Item> {
              getChildren(element?: Item): Item[] { void element; return []; }
            }
            class Input implements SymbolTreeInput<Item> {
              async resolve() {
                const model = new Model();
                const provider = new ProviderImpl();
                if (!provider) {
                  return;
                }
                return {
                  provider,
                  get message() { return model.next({ name: 'x' }) ? undefined : 'none'; },
                  navigation: model,
                  dispose() { void provider; },
                };
              }
            }

            declare function setInput(input: SymbolTreeInput<unknown>): void;
            setInput(new Input());
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }
}
