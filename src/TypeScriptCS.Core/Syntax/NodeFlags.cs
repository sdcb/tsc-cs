namespace TypeScriptCS.Syntax;

/// <summary>
/// Parser, binder, and subtree metadata flags matching pinned typescript-go.
/// </summary>
/// <remarks>
/// Provenance: all bit values, composites, reused-bit aliases, and comments are ported from
/// pinned typescript-go commit 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
/// <c>internal/ast/nodeflags.go</c>. Some bits intentionally have different meanings when
/// attached to specific node kinds; alias members preserve those upstream names.
/// </remarks>
[Flags]
public enum NodeFlags : uint
{
    None = 0u,

    Let = 1u << 0, // Variable declaration
    Const = 1u << 1, // Variable declaration
    Using = 1u << 2, // Variable declaration
    Reparsed = 1u << 3, // Self-reparsed/synthesized during parsing
    Synthesized = 1u << 4, // Synthesized during transformation
    OptionalChain = 1u << 5, // Chained MemberExpression rooted to a pseudo-OptionalExpression
    ExportContext = 1u << 6, // Export context (initialized by binding)
    ContainsThis = 1u << 7, // Interface contains references to "this"
    HasImplicitReturn = 1u << 8, // Function implicitly returns on one code path (binding)
    HasExplicitReturn = 1u << 9, // Function has explicit reachable return (binding)
    DisallowInContext = 1u << 10, // Parsed where in-expressions are disallowed
    YieldContext = 1u << 11, // Parsed in generator yield context
    DecoratorContext = 1u << 12, // Parsed as part of a decorator
    AwaitContext = 1u << 13, // Parsed in async await context
    DisallowConditionalTypesContext = 1u << 14, // Conditional types disallowed
    ThisNodeHasError = 1u << 15, // Parser encountered an error creating this node
    JavaScriptFile = 1u << 16, // Node parsed in JavaScript
    ThisNodeOrAnySubNodesHasError = 1u << 17, // Subtree contains an error
    HasAsyncFunctions = 1u << 18, // File has async functions (binding)
    PossiblyContainsDynamicImport = 1u << 19,
    PossiblyContainsImportMeta = 1u << 20,
    HasJSDoc = 1u << 21, // Node has preceding JSDoc comments
    JSDoc = 1u << 22, // Node parsed inside JSDoc
    Ambient = 1u << 23, // Declaration file or inside declare modifier
    InWithStatement = 1u << 24, // Ancestor is statement of a WithStatement
    JsonFile = 1u << 25, // Parsed in JSON
    PossiblyContainsDeprecatedTag = 1u << 26,
    Unreachable = 1u << 27, // Unreachable according to binder
    ReparserTransformedLiteral = 1u << 28,

    BlockScoped = Let | Const | Using,
    Constant = Const | Using,
    AwaitUsing = Const | Using,
    ReachabilityCheckFlags = HasImplicitReturn | HasExplicitReturn,
    ReachabilityAndEmitFlags = ReachabilityCheckFlags | HasAsyncFunctions,

    ContextFlags = DisallowInContext | DisallowConditionalTypesContext |
        YieldContext | DecoratorContext | AwaitContext | JavaScriptFile |
        InWithStatement | Ambient,
    TypeExcludesFlags = YieldContext | AwaitContext,
    PermanentlySetIncrementalFlags = PossiblyContainsDynamicImport | PossiblyContainsImportMeta,

    // Reused bit meanings for Identifier nodes.
    IdentifierHasExtendedUnicodeEscape = ContainsThis,
    IdentifierIsInJSDocNamespace = HasAsyncFunctions,

    // Reused bit meaning for ModuleDeclaration nodes.
    NestedNamespace = OptionalChain,
}

public static class NodeFlagsExtensions
{
    public static bool HasAny(this NodeFlags flags, NodeFlags mask) => (flags & mask) != 0;

    public static bool HasAll(this NodeFlags flags, NodeFlags mask) => (flags & mask) == mask;

    public static bool IsBlockScoped(this NodeFlags flags) => flags.HasAny(NodeFlags.BlockScoped);

    public static bool IsConstant(this NodeFlags flags) => flags.HasAny(NodeFlags.Constant);

    public static bool IsAmbient(this NodeFlags flags) => flags.HasAny(NodeFlags.Ambient);

    public static bool HasParseError(this NodeFlags flags) =>
        flags.HasAny(NodeFlags.ThisNodeHasError | NodeFlags.ThisNodeOrAnySubNodesHasError);
}
