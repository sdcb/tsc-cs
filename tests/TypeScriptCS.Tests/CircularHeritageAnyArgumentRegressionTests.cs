namespace TypeScriptCS.Tests;

public sealed class CircularHeritageAnyArgumentRegressionTests
{
    [Fact]
    public void ExplicitAnyTypeArgumentsAcceptCircularMixinClasses()
    {
        Assert.Empty(Compile("""
            declare class Slot<T> {}
            declare class Ancestor extends Slot<typeof Descendant> {}
            declare function Mixin<C extends new (...args: any[]) => any>(Ctor: C): any;
            declare class Descendant extends Mixin<any>(Ancestor) {}
            export {};
            """));

        Assert.Empty(Compile("""
            type Arbitrary = any;
            declare class Carrier<T> {}
            declare class Source extends Carrier<typeof Target> {}
            declare function Lift<U extends new (...args: any[]) => any>(arg: U): any;
            declare class Target extends Lift<Arbitrary>(Source) {}
            export {};
            """));

        Assert.Empty(Compile("""
            declare class Receptacle<T> {}
            declare class LaunchBase extends Receptacle<typeof Launch> {}
            declare function WrapAll<M extends new (...args: any[]) => any>(...ctors: M[]): any;
            declare class Launch extends WrapAll<any>(LaunchBase) {}
            export {};
            """));
    }

    [Fact]
    public void InferredAnyArgumentsAcceptCircularMixinClasses()
    {
        Assert.Empty(Compile("""
            declare const leading: any;
            declare class Envelope<T> {}
            declare class Parent extends Envelope<typeof Child> {}
            declare function Join<C extends new (...args: any[]) => any>(seed: C, base: C): any;
            declare class Child extends Join(leading, Parent) {}
            export {};
            """));

        Assert.Empty(Compile("""
            declare const sample: any;
            declare class Vault<T> {}
            declare class Core extends Vault<typeof Satellite> {}
            declare function Combine<M extends new (...args: any[]) => any>(...ctors: M[]): any;
            declare class Satellite extends Combine(sample, Core) {}
            export {};
            """));
    }

    [Fact]
    public void NonAnyCircularMixinArgumentStillReportsTs2345()
    {
        var diagnostics = Compile("""
            declare class Bin<T> {}
            declare class P extends Bin<typeof Q> {}
            declare function Extend<E extends new (...args: any[]) => any>(Ctor: E): any;
            declare class Q extends Extend(P) {}
            export {};
            """);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(2345, diagnostic.Code);
    }

    [Fact]
    public void NonCyclicAndUnconstrainedAnyControlsStayClean()
    {
        Assert.Empty(Compile("""
            declare class Bin<T> {}
            declare class P extends Bin<number> {}
            declare function Extend<E extends new (...args: any[]) => any>(Ctor: E): any;
            declare class Q extends Extend<any>(P) {}
            export {};
            """));

        Assert.Empty(Compile("""
            declare class Box<T> {}
            declare class Left extends Box<typeof Right> {}
            declare function AnyParam(value: any): any;
            declare class Right extends AnyParam(Left) {}
            export {};
            """));
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source);
}
