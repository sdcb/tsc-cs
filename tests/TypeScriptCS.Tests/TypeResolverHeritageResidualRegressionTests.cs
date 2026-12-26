namespace TypeScriptCS.Tests;

public sealed class TypeResolverHeritageResidualRegressionTests
{
    [Fact]
    public void LocalClassesShadowBuiltinArrayHeritage()
    {
        const string source = """
            export {};
            class Array<T> { self!: T; }
            class ReadonlyArray<T> { readonlySelf!: T; }
            class X extends Array<string> {}
            class Y extends ReadonlyArray<number> {}
            declare const x: X;
            declare const y: Y;
            const a: string = x.self;
            const b: number = y.readonlySelf;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void LocalClassNamedArrayDoesNotInheritBuiltinArrayMembers()
    {
        const string source = """
            export {};
            class Array<T> { self!: T; }
            class X extends Array<string> {}
            declare const x: X;
            x.push("x");
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((5, 3, 2339), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Property 'push' does not exist on type 'X'.", diagnostic.Message);
    }

    [Fact]
    public void LocalTypeOnlyArrayDoesNotShadowGlobalArrayValue()
    {
        const string source = """
            export {};
            interface Array<T> { custom: T; }
            class X extends Array<string> {}
            declare const x: X;
            const v: string = x[0];
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void ValueConstructorWinsOverSameNamedInterfaceInClassHeritage()
    {
        const string source = """
            export {};
            interface Base { typeOnly: string; }
            const Base = class { valueOnly = 42; };
            class X extends Base {}
            declare const x: X;
            const v: number = x.valueOnly;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void GenericValueConstructorWinsOverTypeOnlyInterface()
    {
        const string source = """
            export {};
            interface Base<T> { t: T; }
            const Base = class<T> { v!: T; };
            class X extends Base<string> {}
            declare const x: X;
            const v: string = x.v;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void ConstructOverloadSelectsMatchingTypeArgumentArity()
    {
        const string source = """
            declare const Base: {
              new <A, B>(): { two: "two" };
              new <T>(): { one: T };
            };
            class X extends Base<string> {}
            declare const x: X;
            const v: string = x.one;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void ConstructOverloadDoesNotLeakNonMatchingSignature()
    {
        const string source = """
            declare const Base: {
              new <A, B>(): { two: "two" };
              new <T>(): { one: T };
            };
            class X extends Base<string> {}
            declare const x: X;
            const bad: "two" = x.two;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((7, 22, 2339), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Property 'two' does not exist on type 'X'.", diagnostic.Message);
    }

    [Fact]
    public void ClassExpressionConstructDefaultAppliesToHeritage()
    {
        const string source = """
            const Base = class<T = string> { self!: T; };
            class X extends Base {}
            declare const x: X;
            const v: string = x.self;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void DependentConstructDefaultUsesEarlierTypeArgument()
    {
        const string source = """
            declare const Base: new <T, U = T[]>() => { first: T; second: U };
            class X extends Base<string> {}
            declare const x: X;
            const v: string[] = x.second;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void AmbientConstructDefaultParticipatesInConditionalType()
    {
        const string source = """
            declare const Base: new <T = string>() => { self: T };
            class X extends Base {}
            type IsString = X["self"] extends string ? true : false;
            const bad: false = null as any as IsString;
            """;

        var diagnostic = Assert.Single(TestCompiler.CompileDiagnosticsWithPositions(source));
        Assert.Equal((4, 7, 2322), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal("Type 'true' is not assignable to type 'false'.", diagnostic.Message);
    }

    [Fact]
    public void InterfaceHeritageAndImplementsStillPreferTypeSpace()
    {
        const string source = """
            interface Base { typeOnly: string; }
            const Base = class { valueOnly = 42; };
            interface I extends Base {}
            declare const i: I;
            const s: string = i.typeOnly;
            class X implements Base { typeOnly = "x"; }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }
}
