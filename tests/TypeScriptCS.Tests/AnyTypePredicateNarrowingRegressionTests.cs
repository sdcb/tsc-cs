namespace TypeScriptCS.Tests;

public sealed class AnyTypePredicateNarrowingRegressionTests
{
    [Fact]
    public void AnyRemainsAnyAcrossFunctionAndObjectTypePredicates()
    {
        const string source = """
            declare function isFunction(value: unknown): value is Function;
            declare function isObject(value: unknown): value is Object;
            declare const comp: any;

            function read(flag: boolean) {
              if (isFunction(comp)) {
                const cid: number = comp.cid;
                comp.options.render = comp.render;
                comp.__file;
              } else {
                comp.cid;
                comp.options.render;
              }

              if (isObject(comp)) {
                comp.anything;
              } else {
                comp.anything;
              }

              if (!isFunction(comp)) {
                comp.options;
              }
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source, strict: true));
    }

    [Fact]
    public void AnyStillNarrowsToNonGlobalPredicateTypesAndKeepsFalseBranchAny()
    {
        const string source = """
            declare function isString(value: unknown): value is string;
            declare function isNumber(value: unknown): value is number;
            interface Options { cid: number; render(): void; }
            declare function isOptions(value: unknown): value is Options;
            declare const value: any;

            if (isString(value)) {
              value.length;
              value.missingString;
            } else {
              value.missingFalse;
            }

            if (isNumber(value)) {
              value.toFixed();
              value.missingNumber;
            }

            if (isOptions(value)) {
              value.cid;
              value.render();
              value.missingOptions;
            }

            if (!isString(value)) {
              value.missingNegated;
            }
            """;

        Assert.Equal(
            [(9, 2339), (16, 2339), (22, 2339)],
            TestCompiler.CompileDiagnosticsWithLineCode(source).Select(static diagnostic => (diagnostic.Line, diagnostic.Code)));
    }

    [Fact]
    public void UnknownAndUnionPredicatesStillNarrowBothBranches()
    {
        const string source = """
            declare function isString(value: unknown): value is string;
            declare function isFunction(value: unknown): value is Function;
            declare const input: unknown;

            if (isString(input)) {
              const text: string = input;
              input.missingString;
            } else {
              const invalidString: string = input;
            }

            if (isFunction(input)) {
              input.missingFunction;
            } else {
              const invalidFunction: Function = input;
            }

            declare const union: string | number;
            if (isString(union)) {
              const text: string = union;
              union.missingString;
            } else {
              const num: number = union;
              union.missingNumber;
            }
            """;

        Assert.Equal(
            [(7, 2339), (9, 2322), (13, 2339), (15, 2322), (21, 2339), (24, 2339)],
            TestCompiler.CompileDiagnosticsWithLineCode(source).Select(static diagnostic => (diagnostic.Line, diagnostic.Code)));
    }

    [Fact]
    public void AssertsPredicatesTrackAnyFunctionObjectAndUnknownTargets()
    {
        const string source = """
            declare function assertFunction(value: unknown): asserts value is Function;
            declare function assertObject(value: unknown): asserts value is Object;
            declare function assertString(value: unknown): asserts value is string;

            declare const anyValue: any;
            assertFunction(anyValue);
            anyValue.options.render = anyValue.render;
            assertObject(anyValue);
            anyValue.anything;

            declare const assertedText: any;
            assertString(assertedText);
            assertedText.missingAssertedString;

            declare let unknownValue: unknown;
            assertString(unknownValue);
            unknownValue.missing;

            declare let otherUnknown: unknown;
            assertFunction(otherUnknown);
            otherUnknown.missing;
            """;

        Assert.Equal(
            [
                (13, 2339, "Property 'missingAssertedString' does not exist on type 'string'."),
                (17, 2339, "Property 'missing' does not exist on type 'string'."),
                (21, 2339, "Property 'missing' does not exist on type 'Function'."),
            ],
            TestCompiler.CompileDiagnosticsWithLineCode(source));
    }
}
