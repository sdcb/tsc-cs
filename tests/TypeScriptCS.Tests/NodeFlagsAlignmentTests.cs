using TypeScriptCS.Syntax;

namespace TypeScriptCS.Tests;

public sealed class NodeFlagsAlignmentTests
{
    [Fact]
    public void PinnedNodeFlagsMatchUpstreamNumericAssignments()
    {
        var expected = new (NodeFlags Flag, uint Value)[]
        {
            (NodeFlags.None, 0u),
            (NodeFlags.Let, 1u << 0),
            (NodeFlags.Const, 1u << 1),
            (NodeFlags.Using, 1u << 2),
            (NodeFlags.Reparsed, 1u << 3),
            (NodeFlags.Synthesized, 1u << 4),
            (NodeFlags.OptionalChain, 1u << 5),
            (NodeFlags.ExportContext, 1u << 6),
            (NodeFlags.ContainsThis, 1u << 7),
            (NodeFlags.HasImplicitReturn, 1u << 8),
            (NodeFlags.HasExplicitReturn, 1u << 9),
            (NodeFlags.DisallowInContext, 1u << 10),
            (NodeFlags.YieldContext, 1u << 11),
            (NodeFlags.DecoratorContext, 1u << 12),
            (NodeFlags.AwaitContext, 1u << 13),
            (NodeFlags.DisallowConditionalTypesContext, 1u << 14),
            (NodeFlags.ThisNodeHasError, 1u << 15),
            (NodeFlags.JavaScriptFile, 1u << 16),
            (NodeFlags.ThisNodeOrAnySubNodesHasError, 1u << 17),
            (NodeFlags.HasAsyncFunctions, 1u << 18),
            (NodeFlags.PossiblyContainsDynamicImport, 1u << 19),
            (NodeFlags.PossiblyContainsImportMeta, 1u << 20),
            (NodeFlags.HasJSDoc, 1u << 21),
            (NodeFlags.JSDoc, 1u << 22),
            (NodeFlags.Ambient, 1u << 23),
            (NodeFlags.InWithStatement, 1u << 24),
            (NodeFlags.JsonFile, 1u << 25),
            (NodeFlags.PossiblyContainsDeprecatedTag, 1u << 26),
            (NodeFlags.Unreachable, 1u << 27),
            (NodeFlags.ReparserTransformedLiteral, 1u << 28),
        };

        foreach (var (flag, value) in expected)
        {
            Assert.Equal(value, (uint)flag);
        }
    }

    [Fact]
    public void CompositeAndReusedBitMasksMatchUpstream()
    {
        Assert.Equal(NodeFlags.Let | NodeFlags.Const | NodeFlags.Using, NodeFlags.BlockScoped);
        Assert.Equal(NodeFlags.Const | NodeFlags.Using, NodeFlags.Constant);
        Assert.Equal(NodeFlags.Constant, NodeFlags.AwaitUsing);
        Assert.Equal(NodeFlags.HasImplicitReturn | NodeFlags.HasExplicitReturn, NodeFlags.ReachabilityCheckFlags);
        Assert.Equal(
            NodeFlags.ReachabilityCheckFlags | NodeFlags.HasAsyncFunctions,
            NodeFlags.ReachabilityAndEmitFlags);
        Assert.Equal(NodeFlags.ContainsThis, NodeFlags.IdentifierHasExtendedUnicodeEscape);
        Assert.Equal(NodeFlags.HasAsyncFunctions, NodeFlags.IdentifierIsInJSDocNamespace);
        Assert.Equal(NodeFlags.OptionalChain, NodeFlags.NestedNamespace);

        Assert.Equal(0x00000007u, (uint)NodeFlags.BlockScoped);
        Assert.Equal(0x00000006u, (uint)NodeFlags.Constant);
        Assert.Equal((1u << 10) | (1u << 11) | (1u << 12) | (1u << 13) | (1u << 14) | (1u << 16) | (1u << 23) | (1u << 24), (uint)NodeFlags.ContextFlags);
        Assert.Equal((1u << 11) | (1u << 13), (uint)NodeFlags.TypeExcludesFlags);
        Assert.Equal((1u << 19) | (1u << 20), (uint)NodeFlags.PermanentlySetIncrementalFlags);
    }

    [Fact]
    public void PredicatesReflectParserAndBinderContexts()
    {
        var flags = NodeFlags.Const | NodeFlags.Ambient | NodeFlags.ThisNodeOrAnySubNodesHasError;
        Assert.True(flags.IsBlockScoped());
        Assert.True(flags.IsConstant());
        Assert.True(flags.IsAmbient());
        Assert.True(flags.HasParseError());
        Assert.False(NodeFlags.Let.IsConstant());
        Assert.False((NodeFlags.OptionalChain | NodeFlags.NestedNamespace).IsBlockScoped());
    }
}
