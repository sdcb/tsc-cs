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

        var genericClass = Assert.Single(Compile("""
            class Box<T> { value!: T; }
            const n: number = Box.prototype;
            """));
        Assert.Equal(2322, genericClass.Code);
        Assert.Equal("Type 'Box<any>' is not assignable to type 'number'.", genericClass.Message);

        Assert.Equal(
            2322,
            Assert.Single(Compile("""
                namespace N { export class C { a = 1; } }
                const n: number = N.C.prototype;
                """)).Code);

        Assert.Equal(
            2322,
            Assert.Single(Compile("""
                class C { a = 1; }
                type TC = typeof C;
                declare const D: TC;
                const n: number = D.prototype;
                """)).Code);
    }

    [Fact]
    public void ClassExpressionPrototypeUsesClassConstructorValueIdentity()
    {
        var namedAssign = Assert.Single(Compile("""
            const C = class Inner { a = 1; };
            const n: number = C.prototype;
            """));
        Assert.Equal(2322, namedAssign.Code);
        Assert.Equal("Type 'Inner' is not assignable to type 'number'.", namedAssign.Message);

        var namedMember = Assert.Single(Compile("""
            const C = class Inner { a = 1; };
            C.prototype.missing;
            """));
        Assert.Equal(2339, namedMember.Code);
        Assert.Equal("Property 'missing' does not exist on type 'Inner'.", namedMember.Message);

        Assert.Equal(
            2322,
            Assert.Single(Compile("""
                const C = class { a = 1; };
                const n: number = C.prototype;
                """)).Code);
        Assert.Equal(
            2339,
            Assert.Single(Compile("""
                const C = class { a = 1; };
                C.prototype.missing;
                """)).Code);
        Assert.Equal(
            2339,
            Assert.Single(Compile("""
                (class { a = 1; }).prototype.missing;
                """)).Code);
        Assert.Equal(
            2339,
            Assert.Single(Compile("""
                class Base { b = 1; }
                const C = class extends Base {};
                C.prototype.missing;
                """)).Code);

        Assert.Empty(Compile("""
            class C<T> { a!: T; }
            const s: string = C.prototype.a;
            """));

        Assert.Empty(Compile("""
            const C = class Inner<T> { a!: T; };
            const s: string = C.prototype.a;
            """));
    }

    [Fact]
    public void IntersectionExplicitPrototypeSurvivesNewableFunctionAugmentation()
    {
        var assign = Assert.Single(Compile("""
            interface Ctor { new (): { a: number }; }
            interface Proto { prototype: { b: string }; }
            declare const C: Ctor & Proto;
            const n: number = C.prototype;
            """));
        Assert.Equal(2322, assign.Code);
        Assert.Equal("Type '{ b: string; }' is not assignable to type 'number'.", assign.Message);

        var member = Assert.Single(Compile("""
            interface Ctor { new (): { a: number }; }
            interface Proto { prototype: { b: string }; }
            declare const C: Ctor & Proto;
            C.prototype.missing;
            """));
        Assert.Equal(2339, member.Code);
        Assert.Equal("Property 'missing' does not exist on type '{ b: string; }'.", member.Message);

        Assert.Empty(Compile("""
            interface Ctor1 { new (): { a: number }; }
            interface Ctor2 { new (): { b: string }; }
            declare const C: Ctor1 & Ctor2;
            const n: number = C.prototype;
            C.prototype.missing;
            """));

        Assert.Empty(Compile("""
            interface Ctor { new (): { a: number }; }
            interface Proto { prototype: { b: string }; }
            declare const C: Ctor | Proto;
            const n: number = C.prototype;
            C.prototype.missing;
            """));

        Assert.Equal(
            2322,
            Assert.Single(Compile("""
                interface Ctor { prototype?: { b: string }; new (): { a: number }; }
                declare const C: Ctor;
                const n: number = C.prototype;
                """)).Code);

        Assert.Equal(
            2322,
            Assert.Single(Compile("""
                interface Proto { prototype: { b: string }; }
                declare const C: (new () => { a: number }) & Proto;
                const n: number = C.prototype;
                """)).Code);

        Assert.Equal(
            2322,
            Assert.Single(Compile("""
                interface Proto { prototype: { b: string }; }
                declare const C: (() => void) & Proto;
                const n: number = C.prototype;
                """)).Code);

        var pureMember = Assert.Single(Compile("""
            interface Proto { prototype: { b: string }; }
            interface Extra { x: number; }
            declare const C: Proto & Extra;
            C.prototype.missing;
            """));
        Assert.Equal(2339, pureMember.Code);
        Assert.Equal("Property 'missing' does not exist on type '{ b: string; }'.", pureMember.Message);

        Assert.Equal(
            2322,
            Assert.Single(Compile("""
                class Base { a = 1; }
                interface Proto { prototype: { b: string }; }
                declare const C: typeof Base & Proto;
                const n: number = C.prototype;
                """)).Code);

        var classOnly = Assert.Single(Compile("""
            class Base { a = 1; }
            interface Ctor { new (): { z: number }; }
            declare const C: typeof Base & Ctor;
            C.prototype.missing;
            """));
        Assert.Equal(2339, classOnly.Code);
        Assert.Equal("Property 'missing' does not exist on type 'Base'.", classOnly.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2022",
            strict: true,
            sortByFile: false);
}
