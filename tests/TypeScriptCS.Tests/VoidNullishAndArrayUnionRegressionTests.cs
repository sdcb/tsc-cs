namespace TypeScriptCS.Tests;

public sealed class VoidNullishAndArrayUnionRegressionTests
{
    [Fact]
    public void CopiesVoidAsUndefinedForNullishCoalescingAndNonNullAssertion()
    {
        const string source = """
            interface Item { readonly value: number; }
            declare function maybeItem(): Item | void;
            function next(): Item {
              return maybeItem() ?? { value: 1 };
            }
            const inferred = maybeItem() ?? { value: 1 };
            const exact: Item = inferred;
            const bad: string = inferred;

            declare const maybeString: string | void;
            const coalesced = maybeString ?? "x";
            const coalescedCheck: number = coalesced;
            const asserted = maybeString!;
            const assertedCheck: number = asserted;

            declare const maybeUndefined: string | undefined;
            const undefinedCheck: number = maybeUndefined ?? "x";
            const undefinedAsserted: number = maybeUndefined!;

            declare const maybeNull: string | null;
            const nullCheck: number = maybeNull ?? "x";
            const nullAsserted: number = maybeNull!;

            void next; void exact; void bad; void coalesced; void coalescedCheck;
            void asserted; void assertedCheck; void maybeString; void maybeUndefined;
            void undefinedCheck; void undefinedAsserted; void maybeNull; void nullCheck; void nullAsserted;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, sortByFile: false);

        Assert.Equal(7, diagnostics.Length);
        Assert.All(diagnostics, static diagnostic => Assert.Equal(2322, diagnostic.Code));
        Assert.Contains("Type 'Item' is not assignable to type 'string'", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.All(diagnostics.Skip(1), static diagnostic =>
        {
            Assert.Contains("Type 'string' is not assignable to type 'number'", diagnostic.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("void", diagnostic.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void DoesNotSuppressNullishReceiverOrVoidPropertyAccessDiagnostics()
    {
        const string source = """
            declare const maybeVoid: string | void;
            const coalescedVoid = maybeVoid ?? "x";
            const voidLength = maybeVoid.length;

            declare const maybeUndefined: string | undefined;
            const coalescedUndefined = maybeUndefined ?? "x";
            const undefinedLength = maybeUndefined.length;

            declare const maybeNull: string | null;
            const coalescedNull = maybeNull ?? "x";
            const nullLength = maybeNull.length;

            void coalescedVoid; void coalescedUndefined; void coalescedNull;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, sortByFile: false);

        Assert.Equal(new[] { 2339, 18048, 18047 }, diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
        Assert.Contains("Property 'length' does not exist on type 'void | string'", diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Contains("'maybeUndefined' is possibly 'undefined'", diagnostics[1].Message, StringComparison.Ordinal);
        Assert.Contains("'maybeNull' is possibly 'null'", diagnostics[2].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddsOptionalUndefinedToMissingPropertiesInFreshObjectLiteralArrayUnion()
    {
        const string source = """
            declare const choose: boolean;
            const computedKey = "param";

            export const rows = [
              { label: "plain", detail: "x" },
              { label: "with-param", detail: "y", param: "publisher.extension" },
            ].map(variable => variable.param ? variable.param : variable.label);

            export const truthy = [
              { label: "a", detail: "x" },
              { label: "b", detail: "y", param: "p" },
            ].map(v => v.param ? v.param.toUpperCase() : v.label);

            export const equality = [
              { label: "a", detail: "x" },
              { label: "b", detail: "y", param: "p" },
            ].map(v => v.param === "p" ? v.param.toUpperCase() : v.label);

            export const notUndefined = [
              { label: "a", detail: "x" },
              { label: "b", detail: "y", param: "p" },
            ].map(v => v.param !== undefined ? v.param.toUpperCase() : v.label);

            export const numeric = [
              { 0: "a", label: "x" },
              { 0: "b", label: "y", param: "p" },
            ].map(v => v.param ? v.param : v.label);

            export const computed = [
              { label: "x", detail: "a" },
              { label: "y", detail: "b", [computedKey]: "p" },
            ].map(v => v.param ? v.param : v.label);

            export const conditional = [
              choose ? { label: "a", detail: "x" } : { label: "b", detail: "z" },
              { label: "c", detail: "y", param: "p" },
            ].map(v => v.param ? v.param : v.label);
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void DoesNotNormalizeNamedInterfacesVariableObjectsOrDynamicComputedKeys()
    {
        const string source = """
            interface NamedA { label: string; detail: string; }
            interface NamedB { label: string; detail: string; param: string; }
            declare const namedA: NamedA;
            declare const namedB: NamedB;
            export const named = [namedA, namedB].map(v => v.param ? v.param : v.label);

            const constA = { label: "a", detail: "x" };
            const constB = { label: "b", detail: "y", param: "p" };
            export const fromConsts = [constA, constB].map(v => v.param ? v.param : v.label);

            let letA = { label: "a", detail: "x" };
            let letB = { label: "b", detail: "y", param: "p" };
            export const fromLets = [letA, letB].map(v => v.param ? v.param : v.label);

            export const dynamicComputed = [
              { label: "x", detail: "a" },
              { label: "y", detail: "b", [Math.random() ? "param" : "other"]: "p" },
            ].map(v => v.param ? v.param : v.label);
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, sortByFile: false);

        Assert.Equal(8, diagnostics.Length);
        Assert.All(diagnostics, static diagnostic =>
        {
            Assert.Equal(2339, diagnostic.Code);
            Assert.Contains("Property 'param' does not exist", diagnostic.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void KeepsDuplicateKeyAndExcessPropertyDiagnostics()
    {
        const string source = """
            export const duplicate = [
              { label: "x", detail: "a", param: "first", param: "second" },
              { label: "y", detail: "b", param: "p" },
            ].map(v => v.param ? v.param : v.label);
            const directExcess: { label: string } = { label: "x", param: "p" };
            const arrayExcess: { label: string }[] = [{ label: "x", param: "p" }];
            void directExcess; void arrayExcess;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithPositions(source, sortByFile: false);

        Assert.Equal(new[] { 1117, 2353, 2353 }, diagnostics.Select(static diagnostic => diagnostic.Code).ToArray());
    }
}
