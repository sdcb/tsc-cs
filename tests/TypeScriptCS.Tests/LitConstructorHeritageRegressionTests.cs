namespace TypeScriptCS.Tests;

public sealed class LitConstructorHeritageRegressionTests
{
    [Fact]
    public void NewExpressionUsesIntersectionConstructSignatureInstanceType()
    {
        const string source = """
            class Result {
              value: number;
              private constructor(value: number) { this.value = value; }
            }
            type ConstructableResult = Result & {
              new (value: number): Result;
            };
            const ctor = Result as unknown as ConstructableResult;
            const created = new ctor(42);
            const value: number = created.value;
            const result: Result = created;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void IntersectionConstructSignatureStillChecksArgumentsAndResultType()
    {
        const string source = """
            class Result {
              value: number;
              private constructor(value: number) { this.value = value; }
            }
            type ConstructableResult = Result & {
              new (value: number): Result;
            };
            const ctor = Result as unknown as ConstructableResult;
            const invalid = new ctor("bad");
            const wrong: string = invalid.value;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);
        Assert.Equal(
            [(9, 2345), (10, 2322)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Code)).ToArray());
    }

    [Fact]
    public void ClassExpressionInheritsIntersectionHeritageMembers()
    {
        const string source = """
            class Base {
              baseValue = 1;
              baseMethod(): string { return "base"; }
            }
            declare const baseConstructor: new () => Base & { extra: string };
            const Derived = class extends baseConstructor {
              own = 2;
              readExtra(): string { return this.extra; }
            };
            declare const derived: InstanceType<typeof Derived>;
            const base: Base = derived;
            const baseValue: number = derived.baseValue;
            const extra: string = derived.extra;
            const own: number = derived.own;
            const method: string = derived.baseMethod();

            declare const intersectionConstructor: (new () => Base) & { tag: string };
            const DerivedFromIntersection = class extends intersectionConstructor {
              other = 3;
            };
            declare const derivedFromIntersection: InstanceType<typeof DerivedFromIntersection>;
            const baseFromIntersection: Base = derivedFromIntersection;
            const other: number = derivedFromIntersection.other;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void ClassExpressionHeritageRetainsInheritedMemberTypes()
    {
        const string source = """
            declare const baseConstructor: new () => { required: string } & { extra: number };
            const Derived = class extends baseConstructor {
              own = true;
            };
            declare const derived: InstanceType<typeof Derived>;
            const wrongRequired: number = derived.required;
            const wrongExtra: string = derived.extra;
            const wrongObject: { missing: boolean } = derived;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);
        Assert.Equal(
            [(6, 2322), (7, 2322), (8, 2741)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Code)).ToArray());
    }

    [Fact]
    public void StructuredValuesAreAssignableAndComparableToGlobalObject()
    {
        const string source = """
            interface Plain {
              value: number;
            }
            declare const plain: Plain;
            const asObject: Object = plain;
            const compare = plain !== Object.prototype;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void ComparableObjectsWithoutOverlapStillReportNoOverlap()
    {
        const string source = """
            interface Left { a: number; }
            interface Right { b: string; }
            declare const left: Left;
            declare const right: Right;
            const comparison = left !== right;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source);
        Assert.Equal(
            [(5, 2367)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Code)).ToArray());
    }

    [Fact]
    public void LocalObjectInterfaceIsNotTreatedAsGlobalObject()
    {
        const string source = """
            export {};
            interface Object { only: number; }
            declare const plain: { value: number };
            const invalid: Object = plain;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, module: "es2022");
        Assert.Equal(
            [(4, 2741)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Code)).ToArray());
    }
}
