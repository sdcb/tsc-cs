namespace TypeScriptCS.Tests;

public sealed class ObjectRestAndSpreadBindingTests
{
    [Fact]
    public void ObjectRestReportsComputedKeyIndexErrorsAndDuplicateVarTypeMismatch()
    {
        const string source = """
            var o = { a: 1, b: 'no' };
            let computed = 'b';
            let computed2 = 'a';
            var { [computed]: stillNotGreat, [computed2]: soSo,  ...o } = o;
            ({ [computed]: stillNotGreat, [computed2]: soSo, ...o } = o);
            """;

        const string indexSignatureMessage =
            "Type '{ a: number; b: string; }' has no matching index signature for type 'string'.";
        var diagnostics = CompileCheck(source, target: "es2015", strict: false);

        Assert.Equal(
            new[]
            {
                (4, 8, 2537, indexSignatureMessage),
                (4, 35, 2537, indexSignatureMessage),
                (4, 57, 2403, "Subsequent variable declarations must have the same type.  Variable 'o' must be of type '{ a: number; b: string; }', but here has type '{}'."),
                (5, 5, 2537, indexSignatureMessage),
                (5, 32, 2537, indexSignatureMessage),
                (5, 53, 2739, "Type '{}' is missing the following properties from type '{ a: number; b: string; }': a, b"),
            },
            diagnostics);
    }

    [Fact]
    public void ObjectSpreadOmitsClassMethodsAndAccessorsButRetainsInterfaceAndLiteralMembers()
    {
        const string source = """
            class K {
                p = 12;
                m() { }
                get g() { return 0; }
            }
            interface I {
                p: number;
                m(): void;
                readonly g: number;
            }

            let k = new K();
            let sk = { ...k };
            let ssk = { ...k, ...k };
            sk.p;
            sk.m(); // error
            sk.g; // error
            ssk.p;
            ssk.m(); // error
            ssk.g; // error

            let i: I = { p: 12, m() { }, get g() { return 0; } };
            let si = { ...i };
            let ssi = { ...i, ...i };
            si.p;
            si.m(); // ok
            si.g; // ok
            ssi.p;
            ssi.m(); // ok
            ssi.g; // ok

            let o = { p: 12, m() { }, get g() { return 0; } };
            let so = { ...o };
            let sso = { ...o, ...o };
            so.p;
            so.m(); // ok
            so.g; // ok
            sso.p;
            sso.m(); // ok
            sso.g; // ok
            """;

        var diagnostics = CompileCheck(source, target: "esnext", strict: true);

        Assert.Equal(
            new[]
            {
                (16, 4, 2339, "Property 'm' does not exist on type '{ p: number; }'."),
                (17, 4, 2339, "Property 'g' does not exist on type '{ p: number; }'."),
                (19, 5, 2339, "Property 'm' does not exist on type '{ p: number; }'."),
                (20, 5, 2339, "Property 'g' does not exist on type '{ p: number; }'."),
            },
            diagnostics);
    }

    [Fact]
    public void LocalObjectRestKeepsOmittedPropertiesAndExcludesRestProperty()
    {
        const string source = """
            function test(source: { a: number; b: string }) {
                const { a, ...rest } = source;
                const value: string = rest.b;
                rest.a;
                void value;
            }
            """;

        var diagnostics = CompileCheck(source, target: "es2022", strict: true);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((4, 10, 2339), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Property 'a' does not exist on type '{ b: string; }'.", diagnostic.Message);
    }

    [Fact]
    public void NamedIntersectionAliasRestKeepsFallbackForDeferredMembers()
    {
        const string source = """
            type Base = { onKeyDown?: (event: unknown) => void };
            type Props = { children?: string } & Base & { defaultValue?: string };
            declare const props: Props;
            const { children, defaultValue, ...etc } = props;
            etc.onKeyDown;
            void children;
            void defaultValue;
            """;

        Assert.Empty(CompileCheck(source, target: "es2022", strict: true));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        string target,
        bool strict) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: target,
            strict: strict,
            noErrorTruncation: true,
            sortByFile: false);
}
