namespace TypeScriptCS.Tests;

public sealed class ApparentTypeAndPrototypeRegressionTests
{
    [Fact]
    public void ExternalModuleWrapperInterfacesDoNotLeakIntoApparentTypes()
    {
        var objectLeak = Compile("""
            export {};
            interface Object { localOnly: string; }
            const o = {};
            o.localOnly;
            """);
        var objectDiagnostic = Assert.Single(objectLeak);
        Assert.Equal(2339, objectDiagnostic.Code);
        Assert.Equal("Property 'localOnly' does not exist on type '{}'.", objectDiagnostic.Message);

        Assert.Empty(Compile("""
            export {};
            interface Object { toString(): number; }
            const o = {};
            const s: string = o.toString();
            """));

        foreach (var source in new[]
        {
            "export {}; interface String { localOnly: string; } \"x\".localOnly;",
            "export {}; interface Array<T> { localOnly: string; } const a: number[] = []; a.localOnly;",
            "export {}; interface Function { localOnly: string; } const f = () => 1; f.localOnly;",
            "export {}; interface String { localOnly: string; } function f<T extends string>(x: T) { x.localOnly; }",
        })
        {
            var diagnostic = Assert.Single(Compile(source));
            Assert.Equal(2339, diagnostic.Code);
            Assert.Contains("'localOnly'", diagnostic.Message, StringComparison.Ordinal);
        }

        Assert.Empty(Compile("""
            interface Object { localOnly: string; }
            const o = {};
            const s: string = o.localOnly;
            """));

        Assert.Empty(Compile("""
            export {};
            interface Object { localOnly: string; }
            const o: Object = { localOnly: "ok" };
            """));
    }

    [Fact]
    public void ConstructSignatureInterfacePrototypeStaysIntrinsicAny()
    {
        Assert.Empty(Compile("""
            interface Ctor { new (): { a: number }; }
            declare const C: Ctor;
            const n: number = C.prototype;
            """));

        Assert.Empty(Compile("""
            interface Ctor { new (): { a: number }; }
            declare const C: Ctor;
            C.prototype.anything;
            """));

        Assert.Empty(Compile("""
            interface Ctor {
              new (): { a: number };
              new (): { b: string };
            }
            declare const C: Ctor;
            C.prototype.b;
            """));

        Assert.Empty(Compile("""
            declare const C: new () => { a: number };
            const n: number = C.prototype;
            """));

        Assert.Equal(
            2322,
            Assert.Single(Compile("""
                class C {}
                const n: number = C.prototype;
                """)).Code);

        Assert.Equal(
            2322,
            Assert.Single(Compile("""
                interface Ctor { prototype: { b: string }; new (): { a: number }; }
                declare const C: Ctor;
                const n: number = C.prototype;
                """)).Code);
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2022",
            strict: true,
            sortByFile: false);
}
