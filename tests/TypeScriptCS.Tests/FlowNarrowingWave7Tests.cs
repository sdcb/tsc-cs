using TypeScriptCS.Compilation;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;

namespace TypeScriptCS.Tests;

public sealed class FlowNarrowingWave7Tests
{
    [Fact]
    public void NarrowsInstanceofAliasInBothConditionalBranches()
    {
        const string source = """
            class ZodType {}
            function tuple(_paramsOrRest?: string | ZodType) {
              const hasRest = _paramsOrRest instanceof ZodType;
              const rest = hasRest ? _paramsOrRest : null;
              const accepted: ZodType | null = rest;
              return accepted;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void NarrowsNegatedDisjunctionAliasOnEarlyReturnPath()
    {
        const string source = """
            interface ParsePayload { value: unknown; issues: unknown[] }
            declare function handle(left: ParsePayload, right: ParsePayload): number;
            function intersection(left: ParsePayload | Promise<ParsePayload>, right: ParsePayload | Promise<ParsePayload>) {
              const async = left instanceof Promise || right instanceof Promise;
              if (async) {
                return Promise.resolve();
              }
              return handle(left, right);
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void NarrowsInstanceofAfterEarlyThrow()
    {
        const string source = """
            interface ParsePayload { value: unknown; issues: unknown[] }
            declare function run(): ParsePayload | Promise<ParsePayload>;
            function parse() {
              const result = run();
              if (result instanceof Promise) {
                throw new Error("async");
              }
              return result.issues;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void NarrowsUniqueSymbolEqualityAfterEarlyReturn()
    {
        const string source = """
            const timedOut = Symbol('timedOut');
            function normalize(text: string | typeof timedOut): string | undefined {
              if (text === timedOut) {
                return undefined;
              }
              if (!text) {
                return undefined;
              }
              return text.toUpperCase();
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void KeepsOtherSymbolsAfterUnequalSymbolComparison()
    {
        const string source = """
            function normalize(text: string | symbol, token: symbol): string | undefined {
              if (text === token) {
                return undefined;
              }
              return text.toUpperCase();
            }
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2339, diagnostic.Code);
    }

    [Fact]
    public void NarrowsUnionByConstObjectPropertyComparison()
    {
        const string source = """
            const PartType = { ATTRIBUTE: 1, CHILD: 2 } as const;
            interface ChildPartInfo { readonly type: typeof PartType.CHILD; }
            interface AttributePartInfo { readonly type: typeof PartType.ATTRIBUTE; readonly name: string; }
            type PartInfo = ChildPartInfo | AttributePartInfo;
            function read(partInfo: PartInfo) {
              if (partInfo.type !== PartType.ATTRIBUTE || partInfo.name !== 'class') {
                throw new Error();
              }
              return partInfo.name;
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void KeepsConstructSignatureObjectsAfterFunctionTypeofCheck()
    {
        const string source = """
            declare var Constructor: { new (): { value: number } };
            class Box { value = 1; }
            const classObject = Box;

            if (typeof Constructor === 'function') {
              Constructor.toString();
            }
            if (typeof classObject === 'function') {
              classObject.toString();
            }
            """;

        Assert.Empty(CompileCheck(source));
    }

    [Fact]
    public void DoesNotTreatConditionalWithOneVariableBranchAsAlwaysFalsy()
    {
        const string source = """
            declare const disabledIndices: number[] | ((index: number) => boolean) | undefined;
            const items = (typeof disabledIndices !== 'function'
              ? disabledIndices
              : null) || [1, 2];
            const stillFalsy = null || 3;
            """;

        var diagnostic = Assert.Single(CompileCheck(source));
        Assert.Equal(2873, diagnostic.Code);
    }

    private static IReadOnlyList<Diagnostic> CompileCheck(string source) =>
        TestCompiler.CompileDiagnostics(source, target: "es2020");
}
