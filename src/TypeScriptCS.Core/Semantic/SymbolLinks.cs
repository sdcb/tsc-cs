namespace TypeScriptCS.Semantic;

/// <summary>
/// Checker-owned caches associated with a value symbol, separated from the binder's
/// persistent declaration metadata.
/// </summary>
/// <remarks>
/// Provenance: field structure follows <c>ValueSymbolLinks</c> in pinned typescript-go
/// commit 89d5d5b2849a0db0957065889ca58536fa6d2e4a,
/// <c>internal/checker/types.go</c>. The C# checker still consumes the convenience
/// properties on <see cref="ValueSymbol"/>; storing them here makes the ownership
/// boundary explicit and gives future per-program invalidation a single reset point.
/// </remarks>
public sealed class ValueSymbolLinks
{
    /// <summary>Cached type of the value symbol.</summary>
    public TsType ResolvedType { get; set; } = PrimitiveType.Any;

    /// <summary>Distinct write type of an accessor-backed or synthetic property.</summary>
    public TsType? WriteType { get; set; }

    /// <summary>Target of an instantiated/transient symbol.</summary>
    public TsSymbol? Target { get; set; }

    /// <summary>Mapper used to instantiate a transient symbol.</summary>
    public TypeMapper? Mapper { get; set; }

    /// <summary>Name type for late-bound computed properties.</summary>
    public TsType? NameType { get; set; }

    /// <summary>Containing union/intersection/mapped type for synthetic properties.</summary>
    public TsType? ContainingType { get; set; }

    /// <summary>Whether function/constructor declaration checking has completed.</summary>
    public bool FunctionOrConstructorChecked { get; set; }

    // C# compatibility state retained while Checker.cs migrates from eager Type
    // resolution to the upstream resolvedType-null cache model.
    internal bool IsTypeResolved { get; set; }

    internal Func<TsType>? DeferredTypeResolver { get; set; }

    internal bool IsEvolvingAny { get; set; }

    internal int ImplicitAnyDeclarationDepth { get; set; }

    internal bool ImplicitAnyDeclarationReported { get; set; }

    /// <summary>Clears checker-owned caches while preserving binder declaration metadata.</summary>
    public void ClearTypeCache()
    {
        ResolvedType = PrimitiveType.Any;
        WriteType = null;
        Target = null;
        Mapper = null;
        NameType = null;
        ContainingType = null;
        FunctionOrConstructorChecked = false;
        IsTypeResolved = false;
        DeferredTypeResolver = null;
    }
}

/// <summary>Additional links for mapped symbols (provenance: <c>MappedSymbolLinks</c> upstream).</summary>
public sealed class MappedSymbolLinks
{
    /// <summary>Key type for the mapped type member.</summary>
    public TsType? KeyType { get; set; }

    /// <summary>Original property symbol for a property on a mapped or spread type.</summary>
    public TsSymbol? SyntheticOrigin { get; set; }
}

/// <summary>Additional links for deferred synthetic property symbols (provenance: <c>DeferredSymbolLinks</c> upstream).</summary>
public sealed class DeferredSymbolLinks
{
    /// <summary>Source union or intersection of the deferred property.</summary>
    public TsType? Parent { get; set; }

    /// <summary>Constituent types of the deferred read type.</summary>
    public List<TsType> Constituents { get; } = [];

    /// <summary>Constituent types of the deferred write type, when distinct.</summary>
    public List<TsType> WriteConstituents { get; } = [];
}
