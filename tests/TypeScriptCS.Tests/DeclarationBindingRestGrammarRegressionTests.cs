namespace TypeScriptCS.Tests;

public sealed class DeclarationBindingRestGrammarRegressionTests
{
    private const string RestElementMustBeLast =
        "A rest element must be last in a destructuring pattern.";
    private const string RestTrailingComma =
        "A rest parameter or binding pattern may not have a trailing comma.";
    private const string RestCannotHavePropertyName =
        "A rest element cannot have a property name.";
    private const string RestCannotHaveInitializer =
        "A rest element cannot have an initializer.";

    [Fact]
    public void DeclarationBindingRestMustBeLastReportsTs2462()
    {
        Assert.Equal(
            [(1, 11, 2462, RestElementMustBeLast)],
            Compile("const [...a, b] = [1, 2];"));
        Assert.Equal(
            [(1, 12, 2462, RestElementMustBeLast)],
            Compile("const { ...a, b } = { a: 1, b: 2 };"));
        Assert.Equal(
            [(1, 16, 2462, RestElementMustBeLast)],
            Compile("function f([...a, b]: [number, number]) {}"));
        Assert.Equal(
            [(1, 17, 2462, RestElementMustBeLast)],
            Compile("function f({ ...a, b }: { a: number; b: number }) {}"));
        Assert.Equal(
            [(1, 16, 2462, RestElementMustBeLast)],
            Compile("const { x: [...a, b] } = { x: [1, 2] };"));
        Assert.Equal(
            [(1, 16, 2462, RestElementMustBeLast)],
            Compile("for (const [...a, b] of [[1, 2]]) {}"));
        Assert.Equal(
            [
                (1, 15, 2488, "Type 'unknown' must have a '[Symbol.iterator]()' method that returns an iterator."),
                (1, 19, 2462, RestElementMustBeLast),
            ],
            Compile("try {} catch ([...a, b]) {}"));

        Assert.Equal(
            [(1, 11, 2462, RestElementMustBeLast)],
            Compile("const [...a = [], b] = [1, 2];"));
        Assert.Equal(
            [(1, 11, 2462, RestElementMustBeLast)],
            Compile("const [...a, b,] = [1, 2];"));
    }

    [Fact]
    public void DeclarationBindingRestTrailingCommaReportsTs1013()
    {
        Assert.Equal(
            [(1, 12, 1013, RestTrailingComma)],
            Compile("const [...a,] = [1, 2];"));
        Assert.Equal(
            [(1, 12, 1013, RestTrailingComma)],
            Compile("const {...a,} = { a: 1 };"));
        Assert.Equal(
            [(1, 17, 1013, RestTrailingComma)],
            Compile("function f([...a,]: number[]) {}"));
        Assert.Equal(
            [(1, 17, 1013, RestTrailingComma)],
            Compile("function f({...a,}: object) {}"));
        Assert.Equal(
            [(1, 17, 1013, RestTrailingComma)],
            Compile("const { x: [...a,] } = { x: [1] };"));
        Assert.Equal(
            [(1, 18, 1013, RestTrailingComma)],
            Compile("const [...a /*c*/,] = [];"));
    }

    [Fact]
    public void RestParameterListOuterTrailingCommaReportsTs1013ExceptAmbient()
    {
        Assert.Equal(
            [(1, 29, 1013, RestTrailingComma)],
            Compile("function f(...rest: number[],) {}"));
        Assert.Equal(
            [(1, 26, 1013, RestTrailingComma)],
            Compile("const f = (...a: number[],) => {};"));
        Assert.Equal(
            [(1, 37, 1013, RestTrailingComma)],
            Compile("class C { constructor(...a: number[],) {} }"));
        Assert.Equal(
            [(1, 27, 1013, RestTrailingComma)],
            Compile("function* f(...a: number[],) {}"));
        Assert.Equal(
            [(1, 32, 1013, RestTrailingComma)],
            Compile("async function f(...a: number[],) {}"));
        Assert.Equal(
            [(1, 25, 1013, RestTrailingComma)],
            Compile("type F = (...a: number[],) => void;"));
        Assert.Equal(
            [(1, 31, 1013, RestTrailingComma)],
            Compile("interface I { m(...a: number[],): void; }"));
        Assert.Equal(
            [(1, 27, 1013, RestTrailingComma)],
            Compile("class C { m(...a: number[],): void; m(...a: number[]) {} }"));
        Assert.Empty(Compile("declare function f(...rest: number[],): void;"));
    }

    [Fact]
    public void NestedAmbientTypeContextsSuppressRestTrailingComma()
    {
        Assert.Empty(Compile("declare namespace N { interface I { m(...a: number[],): void; } }"));
        Assert.Empty(Compile("declare interface I { m(...a: number[],): void; }"));
        Assert.Empty(Compile("export {}; declare global { interface I { m(...a: number[],): void; } }"));
        Assert.Empty(Compile("declare const f: (...a: number[],) => void;"));
        Assert.Empty(Compile("declare const o: { m(...a: number[],): void };"));
        Assert.Empty(Compile("declare const o: { (...a: number[],): void };"));
        Assert.Empty(Compile("declare type T = (...a: number[],) => void;"));
        Assert.Empty(Compile("declare module \"x\" { interface I { m(...a: number[],): void; } }"));
        Assert.Empty(Compile("declare class C { m(): { f(...a: number[],): void }; }"));

        Assert.Contains(
            Compile("type T = { m(...a: number[],): void };"),
            static diagnostic => diagnostic.Code == 1013);
        Assert.Contains(
            Compile("namespace N { interface I { m(...a: number[],): void; } }"),
            static diagnostic => diagnostic.Code == 1013);
    }

    [Fact]
    public void DeclarationBindingRestPropertyAndInitializerBoundariesMatchOracle()
    {
        Assert.Equal(
            [(1, 15, 2566, RestCannotHavePropertyName)],
            Compile("const { ...x: y } = { x: 1 };"));
        Assert.Equal(
            [(1, 15, 2566, RestCannotHavePropertyName)],
            Compile("const { ...x: y = 1 } = {};"));
        Assert.Equal(
            [
                (1, 15, 2566, RestCannotHavePropertyName),
                (1, 16, 1013, RestTrailingComma),
            ],
            Compile("const { ...x: y, } = {};"));

        Assert.Equal(
            [(1, 13, 1186, RestCannotHaveInitializer)],
            Compile("const [...a = []] = [];"));
        Assert.Equal(
            [(1, 14, 1186, RestCannotHaveInitializer)],
            Compile("const { ...a = {} } = {};"));
        Assert.Equal(
            [
                (1, 13, 1186, RestCannotHaveInitializer),
                (1, 17, 1013, RestTrailingComma),
            ],
            Compile("const [...a = [],] = [];"));
        Assert.Equal(
            [(1, 19, 1186, RestCannotHaveInitializer)],
            Compile("const [...a /*c*/ = []] = [];"));
    }

    [Fact]
    public void LegalDeclarationBindingRestControlsRemainDiagnosticFree()
    {
        Assert.Empty(Compile("const [a, ...rest] = [1, 2];"));
        Assert.Empty(Compile("const { a, ...rest } = { a: 1, b: 2 };"));
        Assert.Empty(Compile("const [...rest] = [1, 2];"));
        Assert.Empty(Compile("const { ...rest } = { a: 1 };"));
        Assert.Empty(Compile("function f(...a: number[]) {}"));
        Assert.Empty(Compile("function f([...a]: number[]) {}"));
        Assert.Empty(Compile("function f({...a}: { a: number }) {}"));
        Assert.Empty(Compile("for (const [...a] of [[1]]) {}"));
        Assert.Empty(Compile("const { x: [...a] } = { x: [1] };"));
        Assert.Empty(Compile("const { x: { ...rest } } = { x: { a: 1 } };"));
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source);
}

