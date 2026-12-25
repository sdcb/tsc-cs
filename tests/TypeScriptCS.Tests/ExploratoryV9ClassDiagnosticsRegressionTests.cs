using System.Text.Json;
using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class ExploratoryV9ClassDiagnosticsRegressionTests
{
    [Fact]
    public void ConstructorParameterShadowsOuterScopesReportsParameterAndLocalVariable()
    {
        const string source = """
            var x = 1;
            class C {
                b = x;
                constructor(x: string) {
                    x = 2;
                }
            }

            var y = 1;
            class D {
                b = y;
                constructor(x: string) {
                    var y = "";
                }
            }
            """;

        var diagnostics = CompileCheck(source, strict: false);

        Assert.Equal(
            [
                (3, 9, 2301, "Initializer of instance member variable 'b' cannot reference identifier 'x' declared in the constructor."),
                (5, 9, 2322, "Type 'number' is not assignable to type 'string'."),
                (11, 9, 2301, "Initializer of instance member variable 'b' cannot reference identifier 'y' declared in the constructor."),
            ],
            diagnostics);
    }

    [Fact]
    public void ConstructorFieldInitializerUsesFunctionScopedConstructorLocalsOnly()
    {
        const string source = """
            var outer = 1;
            class ParamShadow { p = outer; constructor(outer: string) {} }
            class NestedBlockLet { p = outer; constructor() { { let outer = 1; } } }
            class IfVar { p = outer; constructor() { if (true) { var outer = 1; } } }
            class TopLet { p = outer; constructor() { let outer = 1; } }
            class CatchLocal { p = outer; constructor() { try {} catch (outer) {} } }
            class ForLet { p = outer; constructor() { for (let outer = 0; outer < 1; outer++) {} } }
            class NestedFunction { p = outer; constructor() { function f() { var outer = 1; return outer; } } }
            class NestedFunctionParam { p = outer; constructor() { function f(outer: number) { return outer; } } }
            class NestedArrow { p = outer; constructor() { const f = () => { var outer = 1; }; } }
            class StaticField { static p = outer; constructor(outer: string) {} }
            class LocalFunction { p = outer; constructor() { function outer() {} } }
            class LocalClass { p = outer; constructor() { class outer {} } }
            class ForVar { p = outer; constructor() { for (var outer = 0; outer < 1; outer++) {} } }
            """;

        var diagnostics = CompileCheck(source, strict: false);

        Assert.Equal(
            [(2, 25, 2301), (4, 19, 2301), (5, 20, 2301), (12, 27, 2301), (13, 24, 2301), (14, 20, 2301)],
            diagnostics.Select(static item => (item.Line, item.Column, item.Code)).ToArray());
        Assert.All(diagnostics, static item => Assert.Contains("declared in the constructor", item.Message));
    }

    [Fact]
    public void SuperClassFieldAccessReportsTs2855ForFieldsOnly()
    {
        const string source = """
            class Base {
                pub = 1;
                protected prot = 2;
                private priv = 3;
                field = 4;
                get acc() { return 5; }
                set acc(v: number) {}
                method() { return 6; }
                constructor(protected paramProp = 7) {}
            }
            class Derived extends Base {
                m() {
                    super.pub;
                    super.prot;
                    super.priv;
                    super.field;
                    super.acc;
                    super.method();
                    super["pub"];
                    super.paramProp;
                    const f = () => super.pub;
                }
            }
            class Mid extends Base {}
            class Grand extends Mid {
                m() { super.field; }
            }
            class AutoBase { accessor x = 1; }
            class AutoChild extends AutoBase { m() { super.x; } }
            """;

        var diagnostics = CompileCheck(source, strict: false);

        Assert.Equal(
            [
                (13, 15, 2855, "Class field 'pub' defined by the parent class is not accessible in the child class via super."),
                (14, 15, 2855, "Class field 'prot' defined by the parent class is not accessible in the child class via super."),
                (15, 15, 2855, "Class field 'priv' defined by the parent class is not accessible in the child class via super."),
                (16, 15, 2855, "Class field 'field' defined by the parent class is not accessible in the child class via super."),
                (21, 31, 2855, "Class field 'pub' defined by the parent class is not accessible in the child class via super."),
                (26, 17, 2855, "Class field 'field' defined by the parent class is not accessible in the child class via super."),
            ],
            diagnostics);
    }

    [Fact]
    public void AccessorOverridingInheritedPropertyReportsTs2611Once()
    {
        const string source = """
            class A { p = 1; }
            class B extends A { get p() { return 2; } }
            class C { q = 1; }
            class D extends C { set q(v: number) {} }
            class E { r = 1; }
            class F extends E { set r(v: number) {} get r() { return 2; } }
            class G { get s() { return 1; } }
            class H extends G { get s() { return 2; } }
            abstract class I { abstract t: number; }
            abstract class J extends I { get t() { return 2; } }
            class K { u = 1; }
            class L extends K { accessor u = 2; }
            class M { p = 1; }
            class N extends M { constructor(public p = 2) { super(); } }
            class O { constructor(public v = 1) {} }
            class P extends O { get v() { return 2; } }
            class Q { q = 1; }
            class R extends Q {}
            class S extends R { get q() { return 2; } }
            class T { static w = 1; }
            class U extends T { static get w() { return 2; } }
            """;

        var diagnostics = CompileCheck(
            source,
            strict: false,
            target: "esnext",
            useDefineForClassFields: false);

        Assert.Equal(
            [
                (2, 25, 2611, "'p' is defined as a property in class 'A', but is overridden here in 'B' as an accessor."),
                (4, 25, 2611, "'q' is defined as a property in class 'C', but is overridden here in 'D' as an accessor."),
                (6, 25, 2611, "'r' is defined as a property in class 'E', but is overridden here in 'F' as an accessor."),
                (12, 30, 2611, "'u' is defined as a property in class 'K', but is overridden here in 'L' as an accessor."),
                (16, 25, 2611, "'v' is defined as a property in class 'O', but is overridden here in 'P' as an accessor."),
                (19, 25, 2611, "'q' is defined as a property in class 'R', but is overridden here in 'S' as an accessor."),
            ],
            diagnostics);
    }

    [Fact]
    public void MixinWithBaseDependingOnSelfReportsTs2345()
    {
        const string source = """
            declare class Document<Parent> {}

            declare class BaseItem extends Document<typeof Item> {}

            declare function ClientDocumentMixin<
              BaseClass extends new (...args: any[]) => any,
            >(Base: BaseClass): any;

            declare class Item extends ClientDocumentMixin(BaseItem) {}

            export {};
            """;

        var diagnostics = CompileCheck(source);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal((9, 48, 2345), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Argument of type 'typeof BaseItem' is not assignable to parameter of type 'new (...args: any[]) => any'.\n" +
            "  Type 'typeof BaseItem' provides no match for the signature 'new (...args: any[]): any'.",
            diagnostic.Message);
    }

    [Fact]
    public void GenericAccessorOverrideUsesInstantiatedClassDisplayNames()
    {
        const string source = """
            class Base<T> { p: T = null!; }
            class Derived<T> extends Base<T> { get p(): T { return null!; } }
            """;

        var diagnostic = Assert.Single(CompileCheck(source, target: "esnext"));
        Assert.Equal((2, 40, 2611), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "'p' is defined as a property in class 'Base<T>', but is overridden here in 'Derived<T>' as an accessor.",
            diagnostic.Message);
    }

    [Fact]
    public void NonCyclicOrTypeReferenceMixinArgumentsDoNotReportTs2345()
    {
        const string source = """
            declare class DocumentA<Parent> {}
            declare class OtherA {}
            declare class BaseA extends DocumentA<typeof OtherA> {}
            declare function MixinA<T extends new (...args: any[]) => any>(Base: T): any;
            declare class ItemA extends MixinA(BaseA) {}

            declare class DocumentB<Parent> {}
            declare class BaseB extends DocumentB<ItemB> {}
            declare function MixinB<T extends new (...args: any[]) => any>(Base: T): any;
            declare class ItemB extends MixinB(BaseB) {}

            declare function MixinC(Base: new (...args: any[]) => any): any;
            declare class PlainC {}
            declare class ItemC extends MixinC(PlainC) {}
            """;

        Assert.Empty(CompileCheck(source));
    }

    private static (int Line, int Column, int Code, string Message)[] CompileCheck(
        string source,
        bool strict = true,
        string target = "es2015",
        bool? useDefineForClassFields = null)
    {
        var compilerOptions = new Dictionary<string, object?>
        {
            ["target"] = target,
            ["noEmit"] = true,
            ["strict"] = strict,
            ["skipDefaultLibCheck"] = true,
        };
        if (useDefineForClassFields is not null)
        {
            compilerOptions["useDefineForClassFields"] = useDefineForClassFields.Value;
        }

        var config = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = new[] { "index.ts" },
        });
        var directory = Path.Combine(
            Path.GetTempPath(),
            "typescriptcs-exploratory-v9-class-diagnostics",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "tsconfig.json"), config);
            File.WriteAllText(Path.Combine(directory, "index.ts"), source);
            var result = Compiler.CompileProject(ProjectLoader.Load(directory), emit: false);
            return result.Diagnostics
                .OrderBy(static diagnostic => diagnostic.Span.Start)
                .ThenBy(static diagnostic => diagnostic.Code)
                .Select(diagnostic =>
                {
                    var file = result.Files.First(candidate => candidate.Source.FilePath == diagnostic.FilePath);
                    var position = file.Source.GetLinePosition(diagnostic.Span.Start);
                    return (position.Line + 1, position.Character + 1, diagnostic.Code, diagnostic.Message);
                })
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

