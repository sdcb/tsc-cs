using TypeScriptCS.Syntax;

namespace TypeScriptCS.Semantic;

/// <summary>
/// Symbol meaning and declaration-merging flags.
/// Ported from pinned typescript-go <c>internal/ast/symbolflags.go</c>
/// (checkout commit 89d5d5b2849a0db0957065889ca58536fa6d2e4a).
/// </summary>
/// <remarks>
/// Upstream declares <c>type SymbolFlags uint32</c>. This enum preserves the exact
/// numeric bit assignments, composite masks, and exclusion masks from that file.
/// </remarks>
[Flags]
public enum SymbolFlags : uint
{
    None = 0,
    FunctionScopedVariable = 1u << 0, // Variable (var) or parameter
    BlockScopedVariable = 1u << 1, // A block-scoped variable (let or const)
    Property = 1u << 2, // Property or enum member
    EnumMember = 1u << 3, // Enum member
    Function = 1u << 4, // Function
    Class = 1u << 5, // Class
    Interface = 1u << 6, // Interface
    ConstEnum = 1u << 7, // Const enum
    RegularEnum = 1u << 8, // Enum
    ValueModule = 1u << 9, // Instantiated module
    NamespaceModule = 1u << 10, // Uninstantiated module
    TypeLiteral = 1u << 11, // Type Literal or mapped type
    ObjectLiteral = 1u << 12, // Object Literal
    Method = 1u << 13, // Method
    Constructor = 1u << 14, // Constructor
    GetAccessor = 1u << 15, // Get accessor
    SetAccessor = 1u << 16, // Set accessor
    Signature = 1u << 17, // Call, construct, or index signature
    TypeParameter = 1u << 18, // Type parameter
    TypeAlias = 1u << 19, // Type alias
    ExportValue = 1u << 20, // Exported value marker (see declareModuleMember in binder)
    Alias = 1u << 21, // An alias for another symbol (see isAliasSymbolDeclaration in checker)
    Prototype = 1u << 22, // Prototype property (no source representation)
    ExportStar = 1u << 23, // Export * declaration
    Optional = 1u << 24, // Optional property
    Transient = 1u << 25, // Transient symbol (created during type check)
    Assignment = 1u << 26, // Assignment to property on function acting as declaration (eg `func.prop = 1`)
    ModuleExports = 1u << 27, // Symbol for CommonJS `module` of `module.exports`
    ConstEnumOnlyModule = 1u << 28, // Module contains only const enums or other modules with only const enums
    ReplaceableByMethod = 1u << 29,
    GlobalLookup = 1u << 30, // Flag to signal this is a global lookup

    // upstream: SymbolFlagsAll = 1<<30 - 1 // All flags except SymbolFlagsGlobalLookup
    All = (1u << 30) - 1,

    // Composites (exact upstream expressions from internal/ast/symbolflags.go).

    // upstream: SymbolFlagsEnum = SymbolFlagsRegularEnum | SymbolFlagsConstEnum
    Enum = RegularEnum | ConstEnum,

    // upstream: SymbolFlagsVariable = SymbolFlagsFunctionScopedVariable | SymbolFlagsBlockScopedVariable
    Variable = FunctionScopedVariable | BlockScopedVariable,

    // upstream: SymbolFlagsValue = SymbolFlagsVariable | SymbolFlagsProperty | SymbolFlagsEnumMember | SymbolFlagsObjectLiteral | SymbolFlagsFunction | SymbolFlagsClass | SymbolFlagsEnum | SymbolFlagsValueModule | SymbolFlagsMethod | SymbolFlagsGetAccessor | SymbolFlagsSetAccessor
    Value = Variable | Property | EnumMember | ObjectLiteral | Function | Class | Enum | ValueModule | Method | GetAccessor | SetAccessor,

    // upstream: SymbolFlagsType = SymbolFlagsClass | SymbolFlagsInterface | SymbolFlagsEnum | SymbolFlagsEnumMember | SymbolFlagsTypeLiteral | SymbolFlagsTypeParameter | SymbolFlagsTypeAlias
    Type = Class | Interface | Enum | EnumMember | TypeLiteral | TypeParameter | TypeAlias,

    // upstream: SymbolFlagsNamespace = SymbolFlagsValueModule | SymbolFlagsNamespaceModule | SymbolFlagsEnum
    Namespace = ValueModule | NamespaceModule | Enum,

    // upstream: SymbolFlagsModule = SymbolFlagsValueModule | SymbolFlagsNamespaceModule
    Module = ValueModule | NamespaceModule,

    // upstream: SymbolFlagsAccessor = SymbolFlagsGetAccessor | SymbolFlagsSetAccessor
    Accessor = GetAccessor | SetAccessor,

    // Exclusion masks (exact upstream expressions from internal/ast/symbolflags.go).

    // Variables can be redeclared, but can not redeclare a block-scoped declaration with the
    // same name, or any other value that is not a variable, e.g. ValueModule or Class.
    // upstream: SymbolFlagsFunctionScopedVariableExcludes = SymbolFlagsValue & ^SymbolFlagsFunctionScopedVariable
    FunctionScopedVariableExcludes = Value & ~FunctionScopedVariable,

    // Block-scoped declarations are not allowed to be re-declared;
    // they can not merge with anything in the value space.
    // upstream: SymbolFlagsBlockScopedVariableExcludes = SymbolFlagsValue
    BlockScopedVariableExcludes = Value,

    // upstream: SymbolFlagsParameterExcludes = SymbolFlagsValue
    ParameterExcludes = Value,

    // upstream: SymbolFlagsPropertyExcludes = SymbolFlagsValue & ^(SymbolFlagsProperty | SymbolFlagsAccessor)
    PropertyExcludes = Value & ~(Property | Accessor),

    // upstream: SymbolFlagsEnumMemberExcludes = SymbolFlagsValue | SymbolFlagsType
    EnumMemberExcludes = Value | Type,

    // upstream: SymbolFlagsFunctionExcludes = SymbolFlagsValue & ^(SymbolFlagsFunction | SymbolFlagsValueModule | SymbolFlagsClass)
    FunctionExcludes = Value & ~(Function | ValueModule | Class),

    // upstream: SymbolFlagsClassExcludes = (SymbolFlagsValue | SymbolFlagsType) & ^(SymbolFlagsValueModule | SymbolFlagsInterface | SymbolFlagsFunction) // class-interface mergability done in checker.ts
    ClassExcludes = (Value | Type) & ~(ValueModule | Interface | Function),

    // upstream: SymbolFlagsInterfaceExcludes = SymbolFlagsType & ^(SymbolFlagsInterface | SymbolFlagsClass)
    InterfaceExcludes = Type & ~(Interface | Class),

    // regular enums merge only with regular enums and modules
    // upstream: SymbolFlagsRegularEnumExcludes = (SymbolFlagsValue | SymbolFlagsType) & ^(SymbolFlagsRegularEnum | SymbolFlagsValueModule)
    RegularEnumExcludes = (Value | Type) & ~(RegularEnum | ValueModule),

    // const enums merge only with const enums
    // upstream: SymbolFlagsConstEnumExcludes = (SymbolFlagsValue | SymbolFlagsType) & ^SymbolFlagsConstEnum
    ConstEnumExcludes = (Value | Type) & ~ConstEnum,

    // upstream: SymbolFlagsValueModuleExcludes = SymbolFlagsValue & ^(SymbolFlagsFunction | SymbolFlagsClass | SymbolFlagsRegularEnum | SymbolFlagsValueModule)
    ValueModuleExcludes = Value & ~(Function | Class | RegularEnum | ValueModule),

    // upstream: SymbolFlagsNamespaceModuleExcludes = SymbolFlagsNone
    NamespaceModuleExcludes = None,

    // upstream: SymbolFlagsMethodExcludes = SymbolFlagsValue & ^SymbolFlagsMethod
    MethodExcludes = Value & ~Method,

    // upstream: SymbolFlagsGetAccessorExcludes = SymbolFlagsValue & ^(SymbolFlagsSetAccessor | SymbolFlagsProperty)
    GetAccessorExcludes = Value & ~(SetAccessor | Property),

    // upstream: SymbolFlagsSetAccessorExcludes = SymbolFlagsValue & ^(SymbolFlagsGetAccessor | SymbolFlagsProperty)
    SetAccessorExcludes = Value & ~(GetAccessor | Property),

    // upstream: SymbolFlagsAccessorExcludes = SymbolFlagsValue & ^SymbolFlagsProperty
    AccessorExcludes = Value & ~Property,

    // upstream: SymbolFlagsTypeParameterExcludes = SymbolFlagsType & ^SymbolFlagsTypeParameter
    TypeParameterExcludes = Type & ~TypeParameter,

    // upstream: SymbolFlagsTypeAliasExcludes = SymbolFlagsType
    TypeAliasExcludes = Type,

    // upstream: SymbolFlagsAliasExcludes = SymbolFlagsAlias
    AliasExcludes = Alias,

    // upstream: SymbolFlagsModuleMember = SymbolFlagsVariable | SymbolFlagsFunction | SymbolFlagsClass | SymbolFlagsInterface | SymbolFlagsEnum | SymbolFlagsModule | SymbolFlagsTypeAlias | SymbolFlagsAlias
    ModuleMember = Variable | Function | Class | Interface | Enum | Module | TypeAlias | Alias,

    // upstream: SymbolFlagsExportHasLocal = SymbolFlagsFunction | SymbolFlagsClass | SymbolFlagsEnum | SymbolFlagsValueModule
    ExportHasLocal = Function | Class | Enum | ValueModule,

    // upstream: SymbolFlagsBlockScoped = SymbolFlagsBlockScopedVariable | SymbolFlagsClass | SymbolFlagsEnum
    BlockScoped = BlockScopedVariable | Class | Enum,

    // upstream: SymbolFlagsPropertyOrAccessor = SymbolFlagsProperty | SymbolFlagsAccessor
    PropertyOrAccessor = Property | Accessor,

    // upstream: SymbolFlagsClassMember = SymbolFlagsMethod | SymbolFlagsAccessor | SymbolFlagsProperty
    ClassMember = Method | Accessor | Property,

    // upstream: SymbolFlagsExportSupportsDefaultModifier = SymbolFlagsClass | SymbolFlagsFunction | SymbolFlagsInterface
    ExportSupportsDefaultModifier = Class | Function | Interface,

    // upstream: SymbolFlagsExportDoesNotSupportDefaultModifier = ^SymbolFlagsExportSupportsDefaultModifier
    ExportDoesNotSupportDefaultModifier = ~ExportSupportsDefaultModifier,

    // upstream: SymbolFlagsLateBindingContainer = SymbolFlagsClass | SymbolFlagsInterface | SymbolFlagsTypeLiteral | SymbolFlagsObjectLiteral | SymbolFlagsFunction
    LateBindingContainer = Class | Interface | TypeLiteral | ObjectLiteral | Function,
}

/// <summary>
/// Meaning predicates over the upstream composite masks in <see cref="SymbolFlags"/>.
/// </summary>
public static class SymbolFlagsExtensions
{
    public static bool HasAny(this SymbolFlags flags, SymbolFlags mask) => (flags & mask) != 0;

    public static bool HasAll(this SymbolFlags flags, SymbolFlags mask) => (flags & mask) == mask;

    public static bool IsNone(this SymbolFlags flags) => flags == SymbolFlags.None;

    public static bool IsValue(this SymbolFlags flags) => flags.HasAny(SymbolFlags.Value);

    public static bool IsType(this SymbolFlags flags) => flags.HasAny(SymbolFlags.Type);

    public static bool IsNamespace(this SymbolFlags flags) => flags.HasAny(SymbolFlags.Namespace);

    public static bool IsModule(this SymbolFlags flags) => flags.HasAny(SymbolFlags.Module);

    public static bool IsAccessor(this SymbolFlags flags) => flags.HasAny(SymbolFlags.Accessor);

    public static bool IsEnum(this SymbolFlags flags) => flags.HasAny(SymbolFlags.Enum);

    public static bool IsVariable(this SymbolFlags flags) => flags.HasAny(SymbolFlags.Variable);

    public static bool IsFunctionScopedVariable(this SymbolFlags flags) => flags.HasAny(SymbolFlags.FunctionScopedVariable);

    public static bool IsBlockScopedVariable(this SymbolFlags flags) => flags.HasAny(SymbolFlags.BlockScopedVariable);

    public static bool IsFunction(this SymbolFlags flags) => flags.HasAny(SymbolFlags.Function);

    public static bool IsClass(this SymbolFlags flags) => flags.HasAny(SymbolFlags.Class);

    public static bool IsInterface(this SymbolFlags flags) => flags.HasAny(SymbolFlags.Interface);

    public static bool IsTypeAlias(this SymbolFlags flags) => flags.HasAny(SymbolFlags.TypeAlias);

    public static bool IsAlias(this SymbolFlags flags) => flags.HasAny(SymbolFlags.Alias);

    public static bool IsBlockScoped(this SymbolFlags flags) => flags.HasAny(SymbolFlags.BlockScoped);

    public static bool IsModuleMember(this SymbolFlags flags) => flags.HasAny(SymbolFlags.ModuleMember);

    public static bool HasLocalExport(this SymbolFlags flags) => flags.HasAny(SymbolFlags.ExportHasLocal);

    public static bool IsPropertyOrAccessor(this SymbolFlags flags) => flags.HasAny(SymbolFlags.PropertyOrAccessor);

    public static bool IsClassMember(this SymbolFlags flags) => flags.HasAny(SymbolFlags.ClassMember);

    public static bool SupportsDefaultModifier(this SymbolFlags flags) => flags.HasAny(SymbolFlags.ExportSupportsDefaultModifier);

    public static bool IsLateBindingContainer(this SymbolFlags flags) => flags.HasAny(SymbolFlags.LateBindingContainer);
}

/// <summary>
/// Classifies the existing C# <see cref="TsSymbol"/> hierarchy using upstream
/// <see cref="SymbolFlags"/> and evaluates binder-level declaration merge compatibility
/// against the upstream exclusion masks.
/// </summary>
/// <remarks>
/// The C# semantic model splits a TypeScript declaration's type and value meanings across
/// separate <see cref="TypeSymbol"/> and <see cref="ValueSymbol"/> objects (for example
/// <see cref="ClassSymbol"/> and a <see cref="ValueSymbol"/> carrying ClassDeclaration).
/// Both sides classify to the upstream declaration flag (<see cref="SymbolFlags.Class"/>),
/// which is already part of both <see cref="SymbolFlags.Value"/> and <see cref="SymbolFlags.Type"/>.
/// </remarks>
public static class SymbolFlagsAdapter
{
    /// <summary>
    /// Maps an existing C# symbol to its upstream declaration flags where the current model
    /// retains enough information to do so.
    /// </summary>
    public static SymbolFlags GetFlags(TsSymbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);

        return symbol switch
        {
            InterfaceSymbol => SymbolFlags.Interface,
            TypeAliasSymbol => SymbolFlags.TypeAlias,
            ClassSymbol => SymbolFlags.Class,
            EnumSymbol enumSymbol => ClassifyEnumDeclarations(enumSymbol.AllDeclarations),
            ImportedTypeSymbol => SymbolFlags.Alias,
            ImportedValueSymbol => SymbolFlags.Alias,
            NamespaceValueSymbol => SymbolFlags.Alias,
            ErrorTypeSymbol or AnyTypeSymbol => SymbolFlags.None,
            ValueSymbol valueSymbol => GetValueFlags(valueSymbol),
            _ => SymbolFlags.None,
        };
    }

    /// <summary>
    /// Returns the upstream exclusion mask used when declaring a symbol with the given
    /// declaration-kind flags. <see cref="SymbolFlags.Optional"/> and
    /// <see cref="SymbolFlags.Assignment"/> are ignored because they modify a declaration
    /// without changing the binder's exclusion choice.
    /// </summary>
    public static SymbolFlags GetExcludes(SymbolFlags declaredFlags)
    {
        var kind = declaredFlags & ~(SymbolFlags.Optional | SymbolFlags.Assignment);

        return kind switch
        {
            SymbolFlags.None => SymbolFlags.None,
            SymbolFlags.FunctionScopedVariable => SymbolFlags.FunctionScopedVariableExcludes,
            SymbolFlags.BlockScopedVariable => SymbolFlags.BlockScopedVariableExcludes,
            SymbolFlags.Property => SymbolFlags.PropertyExcludes,
            SymbolFlags.EnumMember => SymbolFlags.EnumMemberExcludes,
            SymbolFlags.Function => SymbolFlags.FunctionExcludes,
            SymbolFlags.Class => SymbolFlags.ClassExcludes,
            SymbolFlags.Interface => SymbolFlags.InterfaceExcludes,
            SymbolFlags.RegularEnum => SymbolFlags.RegularEnumExcludes,
            SymbolFlags.ConstEnum => SymbolFlags.ConstEnumExcludes,
            SymbolFlags.ValueModule => SymbolFlags.ValueModuleExcludes,
            SymbolFlags.NamespaceModule => SymbolFlags.NamespaceModuleExcludes,
            SymbolFlags.Method => SymbolFlags.MethodExcludes,
            SymbolFlags.GetAccessor => SymbolFlags.GetAccessorExcludes,
            SymbolFlags.SetAccessor => SymbolFlags.SetAccessorExcludes,
            SymbolFlags.Accessor => SymbolFlags.AccessorExcludes,
            SymbolFlags.TypeParameter => SymbolFlags.TypeParameterExcludes,
            SymbolFlags.TypeAlias => SymbolFlags.TypeAliasExcludes,
            SymbolFlags.Alias => SymbolFlags.AliasExcludes,
            _ => throw new ArgumentOutOfRangeException(
                nameof(declaredFlags),
                declaredFlags,
                "Expected a single upstream declaration-kind flag (optionally combined with Optional, or the Accessor composite)."),
        };
    }

    /// <summary>
    /// Evaluates binder-level merge compatibility: an incoming declaration conflicts when its
    /// exclusion mask intersects the existing symbol's flags, mirroring declareSymbolEx in the
    /// pinned typescript-go binder. This does not perform checker-level class/interface
    /// member compatibility checks.
    /// </summary>
    public static bool CanMerge(SymbolFlags existingFlags, SymbolFlags incomingDeclaredFlags)
    {
        var excludes = GetExcludes(incomingDeclaredFlags);
        if ((existingFlags & excludes) == 0)
        {
            return true;
        }

        // Mirrors declareSymbolEx: assignment declarations may merge with variables
        // regardless of any other value flags on either symbol.
        var existingHasVariable = existingFlags.HasAny(SymbolFlags.Variable);
        var existingHasAssignment = existingFlags.HasAny(SymbolFlags.Assignment);
        var incomingHasVariable = incomingDeclaredFlags.HasAny(SymbolFlags.Variable);
        var incomingHasAssignment = incomingDeclaredFlags.HasAny(SymbolFlags.Assignment);
        if ((incomingHasVariable && existingHasAssignment) ||
            (incomingHasAssignment && existingHasVariable))
        {
            return true;
        }

        // Mirrors the binder's JS constructor-declared ReplaceableByMethod handling,
        // which replaces or skips the declaration instead of reporting a duplicate.
        return existingFlags.HasAny(SymbolFlags.ReplaceableByMethod) ||
               incomingDeclaredFlags.HasAny(SymbolFlags.ReplaceableByMethod);
    }

    /// <summary>
    /// Evaluates merge compatibility for two C# symbols classified with <see cref="GetFlags"/>.
    /// Compare symbols from the same namespace (both from Types or both from Values).
    /// </summary>
    public static bool CanMerge(TsSymbol existingSymbol, TsSymbol incomingSymbol)
    {
        ArgumentNullException.ThrowIfNull(existingSymbol);
        ArgumentNullException.ThrowIfNull(incomingSymbol);
        return CanMerge(GetFlags(existingSymbol), GetFlags(incomingSymbol));
    }

    private static SymbolFlags GetValueFlags(ValueSymbol symbol)
    {
        var flags = GetDirectValueFlags(symbol);
        if (!symbol.HasMergedNamespaces)
        {
            return flags;
        }

        var active = new HashSet<ValueSymbol>(ReferenceEqualityComparer.Instance) { symbol };
        foreach (var merged in symbol.MergedNamespaceValues)
        {
            flags |= GetValueFlags(merged, active);
        }

        return flags;
    }

    private static SymbolFlags GetValueFlags(ValueSymbol symbol, HashSet<ValueSymbol> active)
    {
        if (!active.Add(symbol))
        {
            return SymbolFlags.None;
        }

        try
        {
            var flags = GetDirectValueFlags(symbol);
            foreach (var merged in symbol.MergedNamespaceValues)
            {
                flags |= GetValueFlags(merged, active);
            }

            return flags;
        }
        finally
        {
            active.Remove(symbol);
        }
    }

    private static SymbolFlags GetDirectValueFlags(ValueSymbol symbol)
    {
        var flags = SymbolFlags.None;
        if (symbol.ClassDeclaration is not null || symbol.DeclarationTypeSymbol is ClassSymbol)
        {
            flags |= SymbolFlags.Class;
        }

        if (symbol.EnumDeclaration is not null ||
            symbol.DeclarationTypeSymbol is EnumSymbol ||
            symbol.EnumDeclarations.Count > 0)
        {
            flags |= symbol.DeclarationTypeSymbol is EnumSymbol enumTypeSymbol
                ? ClassifyEnumDeclarations(enumTypeSymbol.AllDeclarations)
                : ClassifyEnumDeclarations(symbol.EnumDeclarations);
        }

        if (symbol.IsFunction ||
            symbol.FunctionDeclaration is not null ||
            symbol.FunctionDeclarations.Count > 0)
        {
            flags |= SymbolFlags.Function;
        }

        if (flags != SymbolFlags.None)
        {
            return flags;
        }

        if (symbol.Type is ModuleNamespaceType namespaceType)
        {
            flags = IsInstantiatedNamespace(namespaceType.Target.Module.Syntax.Statements)
                ? SymbolFlags.ValueModule
                : SymbolFlags.NamespaceModule;
        }
        else if (ValueSymbol.IsNamespaceValueSymbol(symbol))
        {
            // Single-file Checker namespaces carry an ObjectType named after the symbol and
            // are registered as values, so they represent instantiated module values here.
            flags = SymbolFlags.ValueModule;
        }
        else if (symbol.ExportExpressionDeclaration is not null)
        {
            // Mirrors the binder's non-alias `export default <expression>` export symbol.
            flags = SymbolFlags.Property;
        }
        else if (symbol.DeclarationKind is { } declarationKind)
        {
            flags = declarationKind switch
            {
                SyntaxKind.VarKeyword => SymbolFlags.FunctionScopedVariable,
                SyntaxKind.LetKeyword or SyntaxKind.ConstKeyword or SyntaxKind.UsingKeyword => SymbolFlags.BlockScopedVariable,
                _ => SymbolFlags.None,
            };
        }
        else if (symbol.IsConst)
        {
            flags = SymbolFlags.BlockScopedVariable;
        }
        else
        {
            // Synthetic values such as export= property projections, catch bindings, `this`,
            // and `arguments` have no declaration-kind discriminator on ValueSymbol.
            flags = SymbolFlags.None;
        }

        return flags;
    }

    private static SymbolFlags ClassifyEnumDeclarations(IReadOnlyList<EnumDeclarationSyntax> declarations)
    {
        if (declarations.Count == 0)
        {
            return SymbolFlags.RegularEnum;
        }

        foreach (var declaration in declarations)
        {
            if ((declaration.Modifiers & SyntaxModifiers.Const) == 0)
            {
                return SymbolFlags.RegularEnum;
            }
        }

        return SymbolFlags.ConstEnum;
    }

    internal static bool IsInstantiatedNamespace(
        IReadOnlyList<StatementSyntax> statements,
        bool preserveConstEnums = false)
    {
        // Approximates ast.GetModuleInstanceState over the nested namespace binder's syntax:
        // type-only declarations (interfaces, type aliases, non-exported imports) do not
        // instantiate the namespace, while value declarations and instantiated nested
        // namespaces do.
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case VariableStatementSyntax:
                case FunctionDeclarationSyntax:
                case ClassDeclarationSyntax:
                    return true;
                case EnumDeclarationSyntax @enum:
                    if ((@enum.Modifiers & SyntaxModifiers.Const) == 0 || preserveConstEnums)
                    {
                        return true;
                    }

                    break;
                case ImportEqualsDeclarationSyntax importEquals
                    when (importEquals.Modifiers & SyntaxModifiers.Export) != 0:
                    return true;
                case ExportDeclarationSyntax exportDeclaration
                    when exportDeclaration.ModuleSpecifier is not null:
                    return true;
                case ModuleDeclarationSyntax { Keyword: not SyntaxKind.GlobalKeyword, ModuleBlock: { } nested }:
                    if (IsInstantiatedNamespace(nested.Statements, preserveConstEnums))
                    {
                        return true;
                    }

                    break;
            }
        }

        return false;
    }
}
