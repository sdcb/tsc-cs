namespace TypeScriptCS.Tests;

public sealed class NonNullAssertionReturnInferenceRegressionTests
{
    [Fact]
    public void HoistedConditionalReturnStripsNullishFromNonNullAssertedBranch()
    {
        const string source = """
            interface VNode {
              shapeFlag: number;
              ssContent: VNode | null;
              component: object | null;
            }

            declare const vnode: VNode;
            const inner = getInnerChild(vnode);
            inner.component;

            function getInnerChild(vnode: VNode) {
              return vnode.shapeFlag & 1 ? vnode.ssContent! : vnode;
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void ConditionalReturnAfterDeclarationStripsNullishFromNonNullAssertedBranch()
    {
        const string source = """
            interface VNode {
              shapeFlag: number;
              ssContent: VNode | null;
              component: object | null;
            }

            function getInnerChild(vnode: VNode) {
              return vnode.shapeFlag & 1 ? vnode.ssContent! : vnode;
            }

            declare const vnode: VNode;
            const inner = getInnerChild(vnode);
            inner.component;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void OrdinaryNullableConditionalBranchStillInfersNull()
    {
        const string source = """
            interface VNode {
              shapeFlag: number;
              ssContent: VNode | null;
              component: object | null;
            }

            declare const vnode: VNode;
            const inner = getMaybe(vnode);
            inner.component;

            function getMaybe(vnode: VNode) {
              return vnode.shapeFlag & 1 ? vnode.ssContent : vnode;
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(9, diagnostic.Line);
        Assert.Equal(18047, diagnostic.Code);
        Assert.Contains("'inner' is possibly 'null'", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NestedConditionalReturnStripsNullishFromNonNullAssertedLeaves()
    {
        const string source = """
            interface VNode {
              shapeFlag: number;
              ssContent: VNode | null;
              component: object | null;
            }

            declare const vnode: VNode;
            declare const first: boolean;
            declare const second: boolean;
            const inner = choose(vnode, first, second);
            inner.component;

            function choose(vnode: VNode, first: boolean, second: boolean) {
              return first
                ? (second ? vnode.ssContent! : vnode)
                : (second ? vnode : vnode.ssContent!);
            }
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void NestedConditionalReturnRetainsOrdinaryNullableLeaf()
    {
        const string source = """
            interface VNode {
              shapeFlag: number;
              ssContent: VNode | null;
              component: object | null;
            }

            declare const vnode: VNode;
            declare const first: boolean;
            declare const second: boolean;
            const inner = choose(vnode, first, second);
            inner.component;

            function choose(vnode: VNode, first: boolean, second: boolean) {
              return first
                ? (second ? vnode.ssContent! : vnode)
                : (second ? vnode : vnode.ssContent);
            }
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(source);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(11, diagnostic.Line);
        Assert.Equal(18047, diagnostic.Code);
    }

    [Fact]
    public void GenericNonNullAssertedReturnAppliesAfterInstantiation()
    {
        const string source = """
            interface VNode {
              shapeFlag: number;
              ssContent: VNode | null;
              component: object | null;
            }

            declare const maybeText: string | null;
            declare const maybeVNode: VNode | null;

            const earlyText = present(maybeText);
            earlyText.toUpperCase();
            const earlyInner = getInnerChildGeneric(maybeVNode);
            earlyInner.component;

            function present<T>(value: T | null | undefined) {
              return value!;
            }

            function getInnerChildGeneric<T extends VNode | null>(value: T) {
              return value!;
            }

            const explicitText = present<string | null>(maybeText);
            explicitText.toUpperCase();
            const lateInner = getInnerChildGeneric(maybeVNode);
            lateInner.component;
            """;

        Assert.Empty(TestCompiler.CompileDiagnostics(source));
    }

    [Fact]
    public void MixedGenericConditionalStillAllowsOrdinaryNullableBranch()
    {
        const string source = """
            interface VNode {
              shapeFlag: number;
              ssContent: VNode | null;
              component: object | null;
            }

            declare const maybeVNode: VNode | null;
            declare const choose: boolean;
            const early = mixed(maybeVNode, choose);
            early.component;

            function mixed<T>(value: T | null, choose: boolean) {
              return choose ? value! : value;
            }

            const late = mixed(maybeVNode, choose);
            late.component;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(source);
        Assert.Equal([(10, 18047), (17, 18047)], diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Code)).ToArray());
    }

    [Fact]
    public void BareGenericMixedConditionalPreservesNullableBranchInEitherOrder()
    {
        const string source = """
            interface VNode {
              shapeFlag: number;
              ssContent: VNode | null;
              component: object | null;
            }

            declare const maybeVNode: VNode | null;
            declare const choose: boolean;
            const early = mixedForward<VNode | null>(maybeVNode, choose);
            early.component;

            function mixedForward<T>(value: T, choose: boolean) {
              return choose ? value! : value;
            }

            function mixedReverse<T>(value: T, choose: boolean) {
              return choose ? value : value!;
            }

            const lateForward = mixedForward<VNode | null>(maybeVNode, choose);
            lateForward.component;
            const lateReverse = mixedReverse<VNode | null>(maybeVNode, choose);
            lateReverse.component;
            """;

        var diagnostics = TestCompiler.CompileDiagnosticsWithLineCode(source);
        Assert.Equal(
            [(10, 18047), (21, 18047), (23, 18047)],
            diagnostics.Select(static diagnostic => (diagnostic.Line, diagnostic.Code)).ToArray());
    }
}
