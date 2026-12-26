namespace TypeScriptCS.Tests;

public sealed class NonNullableArrayIndexRegressionTests
{
    [Fact]
    public void NonNullableArrayIndexPreservesFunctionsReturningRequestAndResponse()
    {
        const string source = """
            type ArrayElement<T> = NonNullable<readonly T[] | undefined>[number];
            declare const requestHook: ArrayElement<() => Request>;
            declare const responseHook: ArrayElement<() => Response>;
            const requestFn: () => Request = requestHook;
            const responseFn: () => Response = responseHook;
            const badRequest: string = requestHook;
            const badResponse: string = responseHook;
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);
        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, diagnostic => Assert.Equal(2322, diagnostic.Code));
    }

    [Fact]
    public void DirectArrayIndexPreservesFunctionsReturningRequestResponseAndBody()
    {
        const string source = """
            type ArrayElement<T extends readonly unknown[]> = T[number];
            declare const requests: readonly (() => Request)[];
            declare const responses: readonly (() => Response)[];
            declare const bodies: readonly (() => Body)[];
            const requestFn: ArrayElement<typeof requests> = requests[0];
            const responseFn: ArrayElement<typeof responses> = responses[0];
            const bodyFn: ArrayElement<typeof bodies> = bodies[0];
            const badRequest: string = requests[0];
            const badResponse: string = responses[0];
            const badBody: string = bodies[0];
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);
        Assert.Equal(3, diagnostics.Count);
        Assert.All(diagnostics, diagnostic => Assert.Equal(2322, diagnostic.Code));
    }

    [Fact]
    public void PolymorphicThisReturnDoesNotDeferConcreteArrayElementMaterialization()
    {
        const string source = """
            class Builder {
              self(): this { return this; }
            }
            interface Fluent {
              clone(): this;
            }
            type ArrayElement<T> = NonNullable<readonly T[] | undefined>[number];
            declare const builderHook: ArrayElement<() => Builder>;
            declare const fluentHook: ArrayElement<() => Fluent>;
            const okBuilder: () => Builder = builderHook;
            const okFluent: () => Fluent = fluentHook;
            const badBuilder: string = builderHook;
            const badFluent: string = fluentHook;
            const missingBuilder = builderHook.self;
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);
        Assert.Equal(3, diagnostics.Count);
        Assert.Equal(2322, diagnostics[0].Code);
        Assert.Equal(2322, diagnostics[1].Code);
        Assert.Equal(2339, diagnostics[2].Code);
        Assert.Contains("'self'", diagnostics[2].Message);
    }

    [Fact]
    public void DatePrimitiveAndGenericArrayIndexControlsStayTyped()
    {
        const string source = """
            type ArrayElement<T> = NonNullable<readonly T[] | undefined>[number];
            declare const dateHook: ArrayElement<() => Date>;
            declare const stringValue: ArrayElement<string>;
            declare const numberValue: ArrayElement<number>;
            const dateFn: () => Date = dateHook;
            const text: string = stringValue;
            const count: number = numberValue;
            const badDate: string = dateHook;
            const badString: number = stringValue;
            const badNumber: boolean = numberValue;
            function first<T>(values: readonly T[]): ArrayElement<T> { return values[0]; }
            const genericNumber: number = first([1, 2] as const);
            const badGeneric: string = first([1, 2] as const);
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);
        Assert.Equal(4, diagnostics.Count);
        Assert.All(diagnostics, diagnostic => Assert.Equal(2322, diagnostic.Code));
    }

    [Fact]
    public void InvalidAccessOnResolvedArrayElementsStillReportsErrors()
    {
        const string source = """
            type ArrayElement<T> = NonNullable<readonly T[] | undefined>[number];
            declare const requestHook: ArrayElement<() => Request>;
            declare const requestFns: readonly (() => Request)[];
            const missingHookProperty = requestHook.missing;
            const missingElementProperty = requestFns[0].missing;
            const badElementAssignment: string = requestFns[0];
            """;

        var diagnostics = TestCompiler.CompileDiagnostics(source);
        Assert.Equal(3, diagnostics.Count);
        Assert.Equal(2339, diagnostics[0].Code);
        Assert.Equal(2339, diagnostics[1].Code);
        Assert.Equal(2322, diagnostics[2].Code);
        Assert.Contains("'missing'", diagnostics[0].Message);
        Assert.Contains("'missing'", diagnostics[1].Message);
    }

    [Fact]
    public void ReadonlyMappedOptionsNormalizeNonNullableIndexedCredentials()
    {
        const string source = """
            interface NormalizedOptions extends Readonly<RequestInit> {
              readonly credentials?: NonNullable<RequestInit['credentials']>;
            }
            declare const options: NormalizedOptions;
            const readonlyOptions: Readonly<NormalizedOptions> = options;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, target: "esnext", exactOptionalPropertyTypes: true));
    }

    [Fact]
    public void GenericIntersectionTargetNormalizesDeferredIndexedAccess()
    {
        const string source = """
            type NonNullableAlias<T> = T & {};
            interface Options { value?: string; }
            type Value = NonNullableAlias<Options['value']>;
            declare const value: Value;
            const ok: Value = 'ok';
            const bad: number = value;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnostics(source));
        Assert.Equal(2322, diagnostic.Code);
        Assert.Contains("string", diagnostic.Message);
        Assert.Contains("number", diagnostic.Message);
    }
}

