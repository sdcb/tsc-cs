namespace TypeScriptCS.Tests;

public sealed class HeldoutV7CallSignatureInheritanceTests
{
    [Fact]
    public void ReportsConstrainedGenericCallSignatureHeritageConformanceErrors()
    {
        const string source = """
            class Base { foo: string = ""; }
            class Derived extends Base { bar: string = ""; }

            interface A {
              a10: (...x: Base[]) => Base;
              a11: (x: { foo: string }, y: { foo: string; bar: string }) => Base;
              a15: (x: { a: string; b: number }) => number;
            }

            interface I4B extends A {
              a10: <T extends Derived>(...x: T[]) => T;
            }

            interface I4C extends A {
              a11: <T extends Derived>(x: T, y: T) => T;
            }

            interface I7 extends A {
              a15: <T extends Base>(x: { a: T; b: T }) => number;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: true,
            noErrorTruncation: true,
            sortByFile: false);

        Assert.Equal(
            [
                (
                    10,
                    11,
                    2430,
                    "Interface 'I4B' incorrectly extends interface 'A'.\n" +
                    "  Types of property 'a10' are incompatible.\n" +
                    "    Type '<T extends Derived>(...x: T[]) => T' is not assignable to type '(...x: Base[]) => Base'.\n" +
                    "      Types of parameters 'x' and 'x' are incompatible.\n" +
                    "        Property 'bar' is missing in type 'Base' but required in type 'Derived'."),
                (
                    14,
                    11,
                    2430,
                    "Interface 'I4C' incorrectly extends interface 'A'.\n" +
                    "  Types of property 'a11' are incompatible.\n" +
                    "    Type '<T extends Derived>(x: T, y: T) => T' is not assignable to type '(x: { foo: string; }, y: { foo: string; bar: string; }) => Base'.\n" +
                    "      Types of parameters 'x' and 'x' are incompatible.\n" +
                    "        Property 'bar' is missing in type '{ foo: string; }' but required in type 'Derived'."),
                (
                    18,
                    11,
                    2430,
                    "Interface 'I7' incorrectly extends interface 'A'.\n" +
                    "  Types of property 'a15' are incompatible.\n" +
                    "    Type '<T extends Base>(x: { a: T; b: T; }) => number' is not assignable to type '(x: { a: string; b: number; }) => number'.\n" +
                    "      Types of parameters 'x' and 'x' are incompatible.\n" +
                    "        Type '{ a: string; b: number; }' is not assignable to type '{ a: Base; b: Base; }'.\n" +
                    "          Types of property 'a' are incompatible.\n" +
                    "            Type 'string' is not assignable to type 'Base'."),
            ],
            diagnostics);
    }

    [Fact]
    public void ReportsCallSignatureVarianceAndGenericInheritanceNegatives()
    {
        const string source = """
            class VBase { foo: string = ""; }
            class VDerived extends VBase { bar: string = ""; }

            interface PropertyTarget {
              fn: (x: VBase) => VBase;
            }
            interface BadPropertyCallSignature extends PropertyTarget {
              fn: <T extends VDerived>(x: T) => T;
            }
            interface MethodTarget {
              fn(x: VBase): VBase;
            }
            interface GenericMethodInheritance extends MethodTarget {
              fn<T extends VDerived>(x: T): T;
            }

            interface DependentTarget {
              combine: (x: { u: string }, y: { t: number }) => { u: string };
            }
            interface BadDependentGenericInheritance extends DependentTarget {
              combine: <T, U extends T>(x: { u: U }, y: { t: T }) => { u: U };
            }

            interface FactoryTarget {
              make: new (x: { foo: string }) => VBase;
            }
            interface BadGenericConstructInheritance extends FactoryTarget {
              make: new <T extends VDerived>(x: T) => T;
            }
            """;

        // GenericMethodInheritance is valid: method signatures compare parameters bivariantly,
        // unlike property call signatures which use strict variance under strictFunctionTypes.
        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: true,
            noErrorTruncation: true,
            sortByFile: false);

        Assert.Equal(
            [
                (
                    7,
                    11,
                    2430,
                    "Interface 'BadPropertyCallSignature' incorrectly extends interface 'PropertyTarget'.\n" +
                    "  Types of property 'fn' are incompatible.\n" +
                    "    Type '<T extends VDerived>(x: T) => T' is not assignable to type '(x: VBase) => VBase'.\n" +
                    "      Types of parameters 'x' and 'x' are incompatible.\n" +
                    "        Property 'bar' is missing in type 'VBase' but required in type 'VDerived'."),
                (
                    20,
                    11,
                    2430,
                    "Interface 'BadDependentGenericInheritance' incorrectly extends interface 'DependentTarget'.\n" +
                    "  Types of property 'combine' are incompatible.\n" +
                    "    Type '<T, U extends T>(x: { u: U; }, y: { t: T; }) => { u: U; }' is not assignable to type '(x: { u: string; }, y: { t: number; }) => { u: string; }'.\n" +
                    "      Types of parameters 'x' and 'x' are incompatible.\n" +
                    "        Type '{ u: string; }' is not assignable to type '{ u: number; }'.\n" +
                    "          Types of property 'u' are incompatible.\n" +
                    "            Type 'string' is not assignable to type 'number'."),
                (
                    27,
                    11,
                    2430,
                    "Interface 'BadGenericConstructInheritance' incorrectly extends interface 'FactoryTarget'.\n" +
                    "  Types of property 'make' are incompatible.\n" +
                    "    Type 'new <T extends VDerived>(x: T) => T' is not assignable to type 'new (x: { foo: string; }) => VBase'.\n" +
                    "      Types of parameters 'x' and 'x' are incompatible.\n" +
                    "        Property 'bar' is missing in type '{ foo: string; }' but required in type 'VDerived'."),
            ],
            diagnostics);
    }

    [Fact]
    public void CollapsesConstrainedGenericReturnMismatchInCallSignatureHeritage()
    {
        const string source = """
            interface ReturnTarget {
              a16: (x: number) => number;
            }
            interface BadConstrainedReturn extends ReturnTarget {
              a16: <T extends string>(x: number) => T;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(
            source,
            target: "es2015",
            strict: true,
            noErrorTruncation: true,
            sortByFile: false);

        Assert.Equal(
            [
                (
                    4,
                    11,
                    2430,
                    "Interface 'BadConstrainedReturn' incorrectly extends interface 'ReturnTarget'.\n" +
                    "  The types returned by 'a16(...)' are incompatible between these types.\n" +
                    "    Type 'string' is not assignable to type 'number'."),
            ],
            diagnostics);
    }
}

