namespace TypeScriptCS.Tests;

public sealed class AwaitIntersectionRegressionTests
{
    [Fact]
    public void AwaitIntersectionUnwrapsPromiseAndExcludesOuterMembers()
    {
        const string source = """
            type KyResponse<T = unknown> = {
              clone: () => KyResponse<T>;
              json: <J = T>() => Promise<J>;
            } & Response;
            type ResponsePromise<T = unknown> = {
              outerOnly: () => string;
              text: () => Promise<string>;
              json: {
                <JsonType = T>(): Promise<JsonType>;
                <Schema>(schema: Schema): Promise<Schema>;
              };
            } & Promise<KyResponse<T>>;
            declare const result: ResponsePromise<unknown>;
            async function read() {
              const response = await result;
              const body: ReadableStream<Uint8Array> | null = response.body;
              const cloned: KyResponse<unknown> = response.clone();
              const outerShortcut = response.outerOnly;
              return { body, cloned, outerShortcut };
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2339, diagnostic.Code);
        Assert.Contains("'outerOnly'", diagnostic.Message);
    }

    [Fact]
    public void AwaitIntersectionCombinesMultiplePromiseLikeConstituentsAndDropsOuterMembers()
    {
        const string source = """
            type Combined = Promise<{ first: string }> & PromiseLike<{ second: number }> & { outerOnly: boolean };
            type Nested = Promise<PromiseLike<{ nested: boolean }>> & { outerOnly: string };
            declare const combined: Combined;
            declare const nested: Nested;
            async function run() {
              const value = await combined;
              const first: string = value.first;
              const second: number = value.second;
              const wrong: string = value.second;
              const outer = value.outerOnly;
              const nestedValue = await nested;
              const flag: boolean = nestedValue.nested;
              const hiddenOuter = nestedValue.outerOnly;
              return { first, second, wrong, outer, flag, hiddenOuter };
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);
        Assert.Equal(3, diagnostics.Count);
        Assert.Equal(2322, diagnostics[0].Code);
        Assert.Contains("number", diagnostics[0].Message);
        Assert.Contains("string", diagnostics[0].Message);
        Assert.Equal(2339, diagnostics[1].Code);
        Assert.Contains("'outerOnly'", diagnostics[1].Message);
        Assert.Equal(2339, diagnostics[2].Code);
        Assert.Contains("'outerOnly'", diagnostics[2].Message);
    }

    [Fact]
    public void AwaitKeepsOrdinaryIntersectionsAndNonPromiseValuesUnchanged()
    {
        const string source = """
            type Plain = { label: string } & { count: number };
            declare const plain: Plain;
            declare const text: string;
            async function run() {
              const value = await plain;
              const label: string = value.label;
              const count: number = value.count;
              const wrong: string = value.count;
              const missing = value.missing;
              const unchangedText: string = await text;
              return { label, count, wrong, missing, unchangedText };
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);
        Assert.Equal(2, diagnostics.Count);
        Assert.Equal(2322, diagnostics[0].Code);
        Assert.Equal(2339, diagnostics[1].Code);
    }

    [Fact]
    public void AwaitUnionOfPromiseAndNonPromiseStillDistributes()
    {
        const string source = """
            declare const value: Promise<number> | string;
            async function run() {
              const awaited = await value;
              const allowed: number | string = awaited;
              const invalid: number = awaited;
              return { allowed, invalid };
            }
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("number", diagnostic.Message);
        Assert.Contains("string", diagnostic.Message);
    }
}

