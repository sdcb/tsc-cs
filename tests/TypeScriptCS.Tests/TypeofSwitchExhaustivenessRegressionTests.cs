namespace TypeScriptCS.Tests;

public sealed class TypeofSwitchExhaustivenessRegressionTests
{
    [Fact]
    public void ExhaustiveTypeofSwitchAppliesToPropertyAndUnknownOperands()
    {
        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const holder: { target: unknown };
            export function f(): number {
              switch (typeof holder.target) {
                case "undefined": return 0;
                case "object": return 0;
                case "boolean": return 0;
                case "number": return 0;
                case "bigint": return 0;
                case "string": return 0;
                case "symbol": return 0;
                case "function": return 0;
              }
            }
            """, target: "esnext", module: "esnext", noImplicitReturns: true));

        Assert.Empty(TestCompiler.CompileDiagnosticsWithPositions("""
            declare const value: any;
            export function f(): number {
              switch (typeof value) {
                case `undefined`: return 0;
                case "object": return 0;
                case "boolean": return 0;
                case "number": return 0;
                case "bigint": return 0;
                case "string": return 0;
                case "symbol": return 0;
                case "function": return 0;
              }
            }
            """, target: "esnext", module: "esnext", noImplicitReturns: true));
    }

    [Fact]
    public void TypeofSwitchWithNonStringOrMissingWitnessIsNotExhaustive()
    {
        var mixed = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const x: unknown;
            export function fExtra(): number {
              switch (typeof x) {
                case "undefined": return 0;
                case "object": return 0;
                case "boolean": return 0;
                case "number": return 0;
                case "bigint": return 0;
                case "string": return 0;
                case "symbol": return 0;
                case "function": return 0;
                case 1: return 0;
              }
            }
            """, target: "esnext", module: "esnext", noImplicitReturns: true);
        Assert.Equal(
            [(2, 27, 2366), (12, 10, 2678)],
            mixed.Select(static item => (item.Line, item.Column, item.Code)).ToArray());

        var missing = TestCompiler.CompileDiagnosticsWithPositions("""
            declare const x: unknown;
            export function f(): number {
              switch (typeof x) {
                case "undefined": return 0;
                case "object": return 0;
                case "boolean": return 0;
                case "number": return 0;
                case "bigint": return 0;
                case "string": return 0;
                case "symbol": return 0;
              }
            }
            """, target: "esnext", module: "esnext", noImplicitReturns: true);
        Assert.Equal(
            [(2, 22, 2366)],
            missing.Select(static item => (item.Line, item.Column, item.Code)).ToArray());
    }
}
