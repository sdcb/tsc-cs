namespace TypeScriptCS.Tests;

public sealed class DecoratorTupleRestRegressionTests
{
    [Fact]
    public void StandardDecoratorsUseEffectiveTupleRestArityAndPositions()
    {
        Assert.Empty(Compile("""
            declare function dec(...args: [Function, any]): void;
            @dec
            class C {}
            """));

        Assert.Empty(Compile("""
            declare function dec(
              ...args: [() => number, ClassMethodDecoratorContext<C, () => number>]
            ): void;
            class C {
              @dec
              m(): number { return 1; }
            }
            """));

        Assert.Empty(Compile("""
            declare function dec(...args: [Function, any, number?]): void;
            @dec
            class C {}
            """));

        var fixedExtra = Assert.Single(Compile("""
            declare function dec(...args: [Function, any, number]): void;
            @dec
            class C {}
            """));
        Assert.Equal((2, 1, 1238), (fixedExtra.Line, fixedExtra.Column, fixedExtra.Code));
        Assert.Contains("with 2 arguments, but the decorator expects 3.", fixedExtra.Message);

        var variableRestBadContext = Assert.Single(Compile("""
            declare function dec(...args: [Function, ...number[]]): void;
            @dec
            class C {}
            """));
        Assert.Equal((2, 2, 1238), (variableRestBadContext.Line, variableRestBadContext.Column, variableRestBadContext.Code));
        Assert.Contains(
            "Argument of type 'ClassDecoratorContext<typeof C>' is not assignable to parameter of type 'number'.",
            variableRestBadContext.Message);

        var fixedBadContext = Assert.Single(Compile("""
            declare function dec(...args: [Function, string]): void;
            @dec
            class C {}
            """));
        Assert.Equal((2, 2, 1238), (fixedBadContext.Line, fixedBadContext.Column, fixedBadContext.Code));
        Assert.Contains(
            "Argument of type 'ClassDecoratorContext<typeof C>' is not assignable to parameter of type 'string'.",
            fixedBadContext.Message);
    }

    [Fact]
    public void LegacyDecoratorsUseEffectiveTupleRestArityAndPositions()
    {
        var legacyClass = Assert.Single(Compile("""
            declare function dec(...args: [Function, any]): void;
            @dec
            class C {}
            """, experimentalDecorators: true));
        Assert.Equal((2, 1, 1238), (legacyClass.Line, legacyClass.Column, legacyClass.Code));
        Assert.Contains("with 1 arguments, but the decorator expects 2.", legacyClass.Message);

        Assert.Empty(Compile("""
            declare function dec(...args: [Function, ...any[]]): void;
            @dec
            class C {}
            """, experimentalDecorators: true));

        var firstPosition = Assert.Single(Compile("""
            declare function dec(...args: [string, any, number]): void;
            class C { constructor(@dec x: number) {} }
            """, experimentalDecorators: true));
        Assert.Equal((2, 24, 1239), (firstPosition.Line, firstPosition.Column, firstPosition.Code));
        Assert.Contains(
            "Argument of type 'typeof C' is not assignable to parameter of type 'string'.",
            firstPosition.Message);

        var reversed = Assert.Single(Compile("""
            declare function dec(...args: [number, any, string]): void;
            class C { constructor(@dec x: number) {} }
            """, experimentalDecorators: true));
        Assert.Equal(1239, reversed.Code);
        Assert.Contains(
            "Argument of type 'typeof C' is not assignable to parameter of type 'number'.",
            reversed.Message);

        var secondPosition = Assert.Single(Compile("""
            declare function dec(...args: [any, string, number]): void;
            class C { constructor(@dec x: number) {} }
            """, experimentalDecorators: true));
        Assert.Equal(1239, secondPosition.Code);
        Assert.Contains(
            "Argument of type 'undefined' is not assignable to parameter of type 'string'.",
            secondPosition.Message);

        Assert.Empty(Compile("""
            declare function dec(...args: [any, any, number]): void;
            class C { constructor(@dec x: number) {} }
            """, experimentalDecorators: true));
    }

    [Fact]
    public void ConstrainedTupleRestDecoratorsUseEffectiveArity()
    {
        Assert.Empty(Compile("""
            declare function dec<T extends [Function, any]>(...args: T): void;
            @dec
            class C {}
            """));

        Assert.Empty(Compile("""
            declare function dec<T extends readonly [Function, any]>(...args: T): void;
            @dec class C {}
            """));

        Assert.Empty(Compile("""
            declare function dec<T extends [() => number, ClassMethodDecoratorContext<C, () => number>]>(...args: T): void;
            class C { @dec m(): number { return 1; } }
            """));

        Assert.Empty(Compile("""
            declare function dec<T extends [undefined, ClassFieldDecoratorContext<C, number>]>(...args: T): void;
            class C { @dec x = 1; }
            """));
    }

    [Fact]
    public void TrailingRequiredElementsAfterVariableTupleRestMatchOracle()
    {
        var legacyPrefix = Assert.Single(Compile("""
            declare function dec(...args: [string, ...any[], string]): void;
            @dec class C {}
            """, experimentalDecorators: true));
        Assert.Equal((2, 2, 1238), (legacyPrefix.Line, legacyPrefix.Column, legacyPrefix.Code));
        Assert.Equal(
            "Unable to resolve signature of class decorator when called as an expression.\n" +
            "  Argument of type 'typeof C' is not assignable to parameter of type 'string'.",
            legacyPrefix.Message);

        var legacyMissingTail = Assert.Single(Compile("""
            declare function dec(...args: [Function, ...any[], string]): void;
            @dec class C {}
            """, experimentalDecorators: true));
        Assert.Equal((2, 1, 1238), (legacyMissingTail.Line, legacyMissingTail.Column, legacyMissingTail.Code));
        Assert.Equal(
            "Unable to resolve signature of class decorator when called as an expression.\n" +
            "  Argument of type '[]' is not assignable to parameter of type '[...any[], string]'.\n" +
            "    Source has 0 element(s) but target requires 1.",
            legacyMissingTail.Message);

        var standardTail = Assert.Single(Compile("""
            declare function dec(...args: [Function, ...any[], string]): void;
            @dec class C {}
            """));
        Assert.Equal((2, 2, 1238), (standardTail.Line, standardTail.Column, standardTail.Code));
        Assert.Equal(
            "Unable to resolve signature of class decorator when called as an expression.\n" +
            "  Argument of type '[ClassDecoratorContext<typeof C>]' is not assignable to parameter of type '[...any[], string]'.\n" +
            "    Type at position 0 in source is not compatible with type at position 1 in target.\n" +
            "      Type 'ClassDecoratorContext<typeof C>' is not assignable to type 'string'.",
            standardTail.Message);

        Assert.Empty(Compile("""
            declare function dec(...args: [Function, ...any[]]): void;
            @dec class C {}
            """));
    }

    [Fact]
    public void TupleRestRemainderChecksAlsoApplyOutsideDecorators()
    {
        var call = Assert.Single(Compile("""
            declare function f(...args: [string, ...any[], string]): void;
            f("a");
            """));
        Assert.Equal((2, 1, 2345), (call.Line, call.Column, call.Code));
        Assert.Equal(
            "Argument of type '[]' is not assignable to parameter of type '[...any[], string]'.\n" +
            "  Source has 0 element(s) but target requires 1.",
            call.Message);

        var constructor = Assert.Single(Compile("""
            declare class K { constructor(...args: [string, ...any[], string]); }
            new K("a");
            """));
        Assert.Equal((2, 1, 2345), (constructor.Line, constructor.Column, constructor.Code));
        Assert.Equal(call.Message, constructor.Message);

        var method = Assert.Single(Compile("""
            const o = { f(...args: [string, ...any[], string]) {} };
            o.f("a");
            """));
        Assert.Equal((2, 1, 2345), (method.Line, method.Column, method.Code));
        Assert.Equal(call.Message, method.Message);

        var constrained = Assert.Single(Compile("""
            declare function f<T extends [string, ...any[], string]>(...args: T): void;
            f("a");
            """));
        Assert.Equal((2, 1, 2345), (constrained.Line, constrained.Column, constrained.Code));
        Assert.Equal(call.Message, constrained.Message);
    }

    [Fact]
    public void ConstructorTupleSpreadsUseEachTupleElementAsAnArgument()
    {
        Assert.Empty(Compile("""
            declare const xs: [string, string];
            declare class K { constructor(...args: [string, ...any[], string]); }
            new K(...xs);
            """));

        Assert.Empty(Compile("""
            declare const xs: [string, string, string];
            declare class K { constructor(...args: [string, ...any[], string]); }
            new K(...xs);
            """));

        Assert.Empty(Compile("""
            declare const xs: [string, string];
            const K = class { constructor(...args: [string, ...any[], string]) {} };
            new K(...xs);
            """));

        Assert.Empty(Compile("""
            declare const xs: [string, string];
            declare const K: new (...args: [string, ...any[], string]) => any;
            new K(...xs);
            """));

        Assert.Empty(Compile("""
            declare const xs: [string, string];
            interface K { new (...args: [string, ...any[], string]): any; }
            declare const C: K;
            new C(...xs);
            """));

        Assert.Empty(Compile("""
            declare const xs: readonly [string, string];
            declare class K { constructor(...args: [string, ...any[], string]); }
            new K(...xs);
            """));
    }

    [Fact]
    public void ConstructorTupleSpreadsRejectInvalidRemainderElements()
    {
        AssertInvalidConstructorSpread("""
            declare const xs: [string, number];
            declare class K { constructor(...args: [string, ...any[], string]); }
            new K(...xs);
            """, line: 3);

        AssertInvalidConstructorSpread("""
            declare class K { constructor(...args: [string, ...any[], string]); }
            new K(...(["a", 1] as [string, number]));
            """, line: 2);

        AssertInvalidConstructorSpread("""
            declare const xs: [string, number];
            const K = class { constructor(...args: [string, ...any[], string]) {} };
            new K(...xs);
            """, line: 3);

        AssertInvalidConstructorSpread("""
            declare const xs: [string, number];
            declare const K: new (...args: [string, ...any[], string]) => any;
            new K(...xs);
            """, line: 3);

        AssertInvalidConstructorSpread("""
            declare const xs: [string, number];
            interface K { new (...args: [string, ...any[], string]): any; }
            declare const C: K;
            new C(...xs);
            """, line: 4);

        AssertInvalidConstructorSpread("""
            declare const xs: readonly [string, number];
            declare class K { constructor(...args: [string, ...any[], string]); }
            new K(...xs);
            """, line: 3);

        var numberRest = Assert.Single(Compile("""
            declare const xs: [string, number];
            declare class K { constructor(...args: [string, ...number[], string]); }
            new K(...xs);
            """));
        Assert.Equal((3, 7, 2345), (numberRest.Line, numberRest.Column, numberRest.Code));
        Assert.Equal(
            "Argument of type '[number]' is not assignable to parameter of type '[...number[], string]'.\n" +
            "  Type at position 0 in source is not compatible with type at position 1 in target.\n" +
            "    Type 'number' is not assignable to type 'string'.",
            numberRest.Message);
    }

    [Fact]
    public void InvalidConstrainedTupleRestDecoratorsAreRejected()
    {
        var diagnostic = Assert.Single(Compile("""
            declare function dec<T extends [Function, string]>(...args: T): void;
            @dec class C {}
            """));
        Assert.Equal((2, 2, 1238), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Unable to resolve signature of class decorator when called as an expression.\n" +
            "  Argument of type 'ClassDecoratorContext<typeof C>' is not assignable to parameter of type 'string'.",
            diagnostic.Message);
    }

    [Fact]
    public void PrefixAndTailMethodDecoratorDiagnosticUsesDecoratorSpan()
    {
        var diagnostic = Assert.Single(Compile("""
            declare function dec(...args: [() => number, any, ...any[], string]): void;
            class C { @dec m(): number { return 1; } }
            """));
        Assert.Equal((2, 11, 1241), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Unable to resolve signature of method decorator when called as an expression.\n" +
            "  Argument of type '[]' is not assignable to parameter of type '[...any[], string]'.\n" +
            "    Source has 0 element(s) but target requires 1.",
            diagnostic.Message);
    }

    private static void AssertInvalidConstructorSpread(string source, int line)
    {
        var diagnostic = Assert.Single(Compile(source));
        Assert.Equal((line, 7, 2345), (diagnostic.Line, diagnostic.Column, diagnostic.Code));
        Assert.Equal(
            "Argument of type '[number]' is not assignable to parameter of type '[...any[], string]'.\n" +
            "  Type at position 0 in source is not compatible with type at position 1 in target.\n" +
            "    Type 'number' is not assignable to type 'string'.",
            diagnostic.Message);
    }

    private static (int Line, int Column, int Code, string Message)[] Compile(
        string source,
        bool experimentalDecorators = false) =>
        TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "esnext",
            strict: null,
            sortByFile: false,
            module: "esnext",
            experimentalDecorators: experimentalDecorators);
}
