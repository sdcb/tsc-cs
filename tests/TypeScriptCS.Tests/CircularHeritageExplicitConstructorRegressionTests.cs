namespace TypeScriptCS.Tests;

public sealed class CircularHeritageExplicitConstructorRegressionTests
{
    [Fact]
    public void ExplicitPublicConstructorsAcceptCircularMixinClasses()
    {
        Assert.Empty(Compile("""
            declare class Box<T> {}
            declare class Base extends Box<typeof Item> { constructor(); }
            declare function Mix(Base: new (...args: any[]) => any): any;
            declare class Item extends Mix(Base) {}
            export {};
            """));

        Assert.Empty(Compile("""
            class Box<T> {}
            class Base extends Box<typeof Item> { constructor() { super(); } }
            function Mix<T extends new (...args: any[]) => any>(Ctor: T): T { return Ctor; }
            class Item extends Mix(Base) { constructor() { super(); } }
            """));

        Assert.Empty(Compile("""
            declare class Box<T> {}
            declare class Base extends Box<typeof Item> {
              constructor(value: string);
              constructor(value: number);
            }
            declare function Mix(Base: new (...args: any[]) => any): any;
            declare class Item extends Mix(Base) {}
            export {};
            """));
    }

    [Fact]
    public void InaccessibleAndAbstractConstructorsReportSpecificChain()
    {
        var privateFailure = Assert.Single(Compile("""
            declare class Box<T> {}
            declare class Base extends Box<typeof Item> { private constructor(); }
            declare function Mix(Base: new (...args: any[]) => any): any;
            declare class Item extends Mix(Base) {}
            export {};
            """));
        Assert.Equal(2345, privateFailure.Code);
        Assert.Contains("Cannot assign a 'private' constructor type to a 'public' constructor type.", privateFailure.Message);

        var protectedFailure = Assert.Single(Compile("""
            declare class Box<T> {}
            declare class Base extends Box<typeof Item> { protected constructor(); }
            declare function Mix(Base: new (...args: any[]) => any): any;
            declare class Item extends Mix(Base) {}
            export {};
            """));
        Assert.Equal(2345, protectedFailure.Code);
        Assert.Contains("Cannot assign a 'protected' constructor type to a 'public' constructor type.", protectedFailure.Message);

        var abstractFailure = Assert.Single(Compile("""
            declare abstract class Box<T> {}
            declare abstract class Base extends Box<typeof Item> { constructor(); }
            declare function Mix(Base: new (...args: any[]) => any): any;
            declare class Item extends Mix(Base) {}
            export {};
            """));
        Assert.Equal(2345, abstractFailure.Code);
        Assert.Contains("Cannot assign an abstract constructor type to a non-abstract constructor type.", abstractFailure.Message);
    }

    [Fact]
    public void ConcreteExplicitConstructorSatisfiesAbstractConstraint()
    {
        Assert.Empty(Compile("""
            declare class Box<T> {}
            declare class Base extends Box<typeof Item> { constructor(); }
            declare function Mix(Base: abstract new (...args: any[]) => any): any;
            declare class Item extends Mix(Base) {}
            export {};
            """));
    }

    [Fact]
    public void AbstractTargetFailureDisplaysAbstractNew()
    {
        var diagnostic = Assert.Single(Compile("""
            declare class Box<T> {}
            declare class Base extends Box<typeof Item> { private constructor(); }
            declare function Mix(Base: abstract new (...args: any[]) => any): any;
            declare class Item extends Mix(Base) {}
            export {};
            """));
        Assert.Equal(2345, diagnostic.Code);
        Assert.Contains("parameter of type 'abstract new (...args: any[]) => any'", diagnostic.Message);
        Assert.Contains("Cannot assign a 'private' constructor type to a 'public' constructor type.", diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(string source) =>
        TestCompiler.CompileDiagnosticsWithPositions(source);
}
