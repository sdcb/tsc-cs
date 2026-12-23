using TypeScriptCS.Diagnostics;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Tests;

public sealed class SymbolFlagsAlignmentTests
{
    [Fact]
    public void PinnedSingleBitFlagsMatchUpstreamNumericValues()
    {
        var expected = new (SymbolFlags Flag, uint Value)[]
        {
            (SymbolFlags.None, 0u),
            (SymbolFlags.FunctionScopedVariable, 1u << 0),
            (SymbolFlags.BlockScopedVariable, 1u << 1),
            (SymbolFlags.Property, 1u << 2),
            (SymbolFlags.EnumMember, 1u << 3),
            (SymbolFlags.Function, 1u << 4),
            (SymbolFlags.Class, 1u << 5),
            (SymbolFlags.Interface, 1u << 6),
            (SymbolFlags.ConstEnum, 1u << 7),
            (SymbolFlags.RegularEnum, 1u << 8),
            (SymbolFlags.ValueModule, 1u << 9),
            (SymbolFlags.NamespaceModule, 1u << 10),
            (SymbolFlags.TypeLiteral, 1u << 11),
            (SymbolFlags.ObjectLiteral, 1u << 12),
            (SymbolFlags.Method, 1u << 13),
            (SymbolFlags.Constructor, 1u << 14),
            (SymbolFlags.GetAccessor, 1u << 15),
            (SymbolFlags.SetAccessor, 1u << 16),
            (SymbolFlags.Signature, 1u << 17),
            (SymbolFlags.TypeParameter, 1u << 18),
            (SymbolFlags.TypeAlias, 1u << 19),
            (SymbolFlags.ExportValue, 1u << 20),
            (SymbolFlags.Alias, 1u << 21),
            (SymbolFlags.Prototype, 1u << 22),
            (SymbolFlags.ExportStar, 1u << 23),
            (SymbolFlags.Optional, 1u << 24),
            (SymbolFlags.Transient, 1u << 25),
            (SymbolFlags.Assignment, 1u << 26),
            (SymbolFlags.ModuleExports, 1u << 27),
            (SymbolFlags.ConstEnumOnlyModule, 1u << 28),
            (SymbolFlags.ReplaceableByMethod, 1u << 29),
            (SymbolFlags.GlobalLookup, 1u << 30),
        };

        foreach (var (flag, value) in expected)
        {
            Assert.Equal(value, (uint)flag);
        }

        Assert.Equal(0x3FFFFFFFu, (uint)SymbolFlags.All);
        Assert.Equal((1u << 30) - 1, (uint)SymbolFlags.All);
        Assert.Equal(0u, (uint)(SymbolFlags.All & SymbolFlags.GlobalLookup));
        Assert.Equal(0x7FFFFFFFu, (uint)(SymbolFlags.All | SymbolFlags.GlobalLookup));
    }

    [Fact]
    public void CompositeMasksMatchUpstreamExpressions()
    {
        Assert.Equal(SymbolFlags.RegularEnum | SymbolFlags.ConstEnum, SymbolFlags.Enum);
        Assert.Equal(0x00000180u, (uint)SymbolFlags.Enum);

        Assert.Equal(SymbolFlags.FunctionScopedVariable | SymbolFlags.BlockScopedVariable, SymbolFlags.Variable);
        Assert.Equal(0x00000003u, (uint)SymbolFlags.Variable);

        Assert.Equal(
            SymbolFlags.Variable | SymbolFlags.Property | SymbolFlags.EnumMember | SymbolFlags.ObjectLiteral |
            SymbolFlags.Function | SymbolFlags.Class | SymbolFlags.Enum | SymbolFlags.ValueModule |
            SymbolFlags.Method | SymbolFlags.GetAccessor | SymbolFlags.SetAccessor,
            SymbolFlags.Value);
        Assert.Equal(0x0001B3BFu, (uint)SymbolFlags.Value);

        Assert.Equal(
            SymbolFlags.Class | SymbolFlags.Interface | SymbolFlags.Enum | SymbolFlags.EnumMember |
            SymbolFlags.TypeLiteral | SymbolFlags.TypeParameter | SymbolFlags.TypeAlias,
            SymbolFlags.Type);
        Assert.Equal(0x000C09E8u, (uint)SymbolFlags.Type);

        Assert.Equal(SymbolFlags.ValueModule | SymbolFlags.NamespaceModule | SymbolFlags.Enum, SymbolFlags.Namespace);
        Assert.Equal(0x00000780u, (uint)SymbolFlags.Namespace);

        Assert.Equal(SymbolFlags.ValueModule | SymbolFlags.NamespaceModule, SymbolFlags.Module);
        Assert.Equal(0x00000600u, (uint)SymbolFlags.Module);

        Assert.Equal(SymbolFlags.GetAccessor | SymbolFlags.SetAccessor, SymbolFlags.Accessor);
        Assert.Equal(0x00018000u, (uint)SymbolFlags.Accessor);

        Assert.Equal(
            SymbolFlags.Variable | SymbolFlags.Function | SymbolFlags.Class | SymbolFlags.Interface |
            SymbolFlags.Enum | SymbolFlags.Module | SymbolFlags.TypeAlias | SymbolFlags.Alias,
            SymbolFlags.ModuleMember);
        Assert.Equal(0x002807F3u, (uint)SymbolFlags.ModuleMember);

        Assert.Equal(SymbolFlags.Function | SymbolFlags.Class | SymbolFlags.Enum | SymbolFlags.ValueModule, SymbolFlags.ExportHasLocal);
        Assert.Equal(0x000003B0u, (uint)SymbolFlags.ExportHasLocal);

        Assert.Equal(SymbolFlags.BlockScopedVariable | SymbolFlags.Class | SymbolFlags.Enum, SymbolFlags.BlockScoped);
        Assert.Equal(0x000001A2u, (uint)SymbolFlags.BlockScoped);

        Assert.Equal(SymbolFlags.Property | SymbolFlags.Accessor, SymbolFlags.PropertyOrAccessor);
        Assert.Equal(0x00018004u, (uint)SymbolFlags.PropertyOrAccessor);

        Assert.Equal(SymbolFlags.Method | SymbolFlags.Accessor | SymbolFlags.Property, SymbolFlags.ClassMember);
        Assert.Equal(0x0001A004u, (uint)SymbolFlags.ClassMember);

        Assert.Equal(SymbolFlags.Class | SymbolFlags.Function | SymbolFlags.Interface, SymbolFlags.ExportSupportsDefaultModifier);
        Assert.Equal(0x00000070u, (uint)SymbolFlags.ExportSupportsDefaultModifier);

        Assert.Equal(~SymbolFlags.ExportSupportsDefaultModifier, SymbolFlags.ExportDoesNotSupportDefaultModifier);
        Assert.Equal(0xFFFFFF8Fu, (uint)SymbolFlags.ExportDoesNotSupportDefaultModifier);

        Assert.Equal(
            SymbolFlags.Class | SymbolFlags.Interface | SymbolFlags.TypeLiteral | SymbolFlags.ObjectLiteral | SymbolFlags.Function,
            SymbolFlags.LateBindingContainer);
        Assert.Equal(0x00001870u, (uint)SymbolFlags.LateBindingContainer);
    }

    [Fact]
    public void ExclusionMasksMatchUpstreamExpressions()
    {
        Assert.Equal(SymbolFlags.Value & ~SymbolFlags.FunctionScopedVariable, SymbolFlags.FunctionScopedVariableExcludes);
        Assert.Equal(0x0001B3BEu, (uint)SymbolFlags.FunctionScopedVariableExcludes);

        Assert.Equal(SymbolFlags.Value, SymbolFlags.BlockScopedVariableExcludes);
        Assert.Equal(0x0001B3BFu, (uint)SymbolFlags.BlockScopedVariableExcludes);

        Assert.Equal(SymbolFlags.Value, SymbolFlags.ParameterExcludes);
        Assert.Equal(0x0001B3BFu, (uint)SymbolFlags.ParameterExcludes);

        Assert.Equal(SymbolFlags.Value & ~(SymbolFlags.Property | SymbolFlags.Accessor), SymbolFlags.PropertyExcludes);
        Assert.Equal(0x000033BBu, (uint)SymbolFlags.PropertyExcludes);

        Assert.Equal(SymbolFlags.Value | SymbolFlags.Type, SymbolFlags.EnumMemberExcludes);
        Assert.Equal(0x000DBBFFu, (uint)SymbolFlags.EnumMemberExcludes);

        Assert.Equal(
            SymbolFlags.Value & ~(SymbolFlags.Function | SymbolFlags.ValueModule | SymbolFlags.Class),
            SymbolFlags.FunctionExcludes);
        Assert.Equal(0x0001B18Fu, (uint)SymbolFlags.FunctionExcludes);

        Assert.Equal(
            (SymbolFlags.Value | SymbolFlags.Type) & ~(SymbolFlags.ValueModule | SymbolFlags.Interface | SymbolFlags.Function),
            SymbolFlags.ClassExcludes);
        Assert.Equal(0x000DB9AFu, (uint)SymbolFlags.ClassExcludes);

        Assert.Equal(SymbolFlags.Type & ~(SymbolFlags.Interface | SymbolFlags.Class), SymbolFlags.InterfaceExcludes);
        Assert.Equal(0x000C0988u, (uint)SymbolFlags.InterfaceExcludes);

        Assert.Equal(
            (SymbolFlags.Value | SymbolFlags.Type) & ~(SymbolFlags.RegularEnum | SymbolFlags.ValueModule),
            SymbolFlags.RegularEnumExcludes);
        Assert.Equal(0x000DB8FFu, (uint)SymbolFlags.RegularEnumExcludes);

        Assert.Equal((SymbolFlags.Value | SymbolFlags.Type) & ~SymbolFlags.ConstEnum, SymbolFlags.ConstEnumExcludes);
        Assert.Equal(0x000DBB7Fu, (uint)SymbolFlags.ConstEnumExcludes);

        Assert.Equal(
            SymbolFlags.Value & ~(SymbolFlags.Function | SymbolFlags.Class | SymbolFlags.RegularEnum | SymbolFlags.ValueModule),
            SymbolFlags.ValueModuleExcludes);
        Assert.Equal(0x0001B08Fu, (uint)SymbolFlags.ValueModuleExcludes);

        Assert.Equal(SymbolFlags.None, SymbolFlags.NamespaceModuleExcludes);
        Assert.Equal(0x00000000u, (uint)SymbolFlags.NamespaceModuleExcludes);

        Assert.Equal(SymbolFlags.Value & ~SymbolFlags.Method, SymbolFlags.MethodExcludes);
        Assert.Equal(0x000193BFu, (uint)SymbolFlags.MethodExcludes);

        Assert.Equal(SymbolFlags.Value & ~(SymbolFlags.SetAccessor | SymbolFlags.Property), SymbolFlags.GetAccessorExcludes);
        Assert.Equal(0x0000B3BBu, (uint)SymbolFlags.GetAccessorExcludes);

        Assert.Equal(SymbolFlags.Value & ~(SymbolFlags.GetAccessor | SymbolFlags.Property), SymbolFlags.SetAccessorExcludes);
        Assert.Equal(0x000133BBu, (uint)SymbolFlags.SetAccessorExcludes);

        Assert.Equal(SymbolFlags.Value & ~SymbolFlags.Property, SymbolFlags.AccessorExcludes);
        Assert.Equal(0x0001B3BBu, (uint)SymbolFlags.AccessorExcludes);

        Assert.Equal(SymbolFlags.Type & ~SymbolFlags.TypeParameter, SymbolFlags.TypeParameterExcludes);
        Assert.Equal(0x000809E8u, (uint)SymbolFlags.TypeParameterExcludes);

        Assert.Equal(SymbolFlags.Type, SymbolFlags.TypeAliasExcludes);
        Assert.Equal(0x000C09E8u, (uint)SymbolFlags.TypeAliasExcludes);

        Assert.Equal(SymbolFlags.Alias, SymbolFlags.AliasExcludes);
        Assert.Equal(0x00200000u, (uint)SymbolFlags.AliasExcludes);

        // Representative semantics of the translated masks.
        Assert.NotEqual(0u, (uint)(SymbolFlags.Class & SymbolFlags.ClassExcludes));
        Assert.Equal(0u, (uint)(SymbolFlags.Interface & SymbolFlags.ClassExcludes));
        Assert.Equal(0u, (uint)(SymbolFlags.Class & SymbolFlags.InterfaceExcludes));
        Assert.Equal(0u, (uint)(SymbolFlags.RegularEnum & SymbolFlags.RegularEnumExcludes));
        Assert.NotEqual(0u, (uint)(SymbolFlags.ConstEnum & SymbolFlags.RegularEnumExcludes));
    }

    [Fact]
    public void MeaningPredicatesMatchCompositeMasks()
    {
        Assert.True(SymbolFlags.None.IsNone());
        Assert.False(SymbolFlags.None.IsValue());
        Assert.False(SymbolFlags.None.IsType());
        Assert.False(SymbolFlags.None.IsNamespace());
        Assert.False(SymbolFlags.None.IsModule());
        Assert.False(SymbolFlags.None.IsAccessor());

        Assert.True(SymbolFlags.Value.HasAny(SymbolFlags.Value));
        Assert.True(SymbolFlags.Type.HasAny(SymbolFlags.Type));
        Assert.Equal(SymbolFlags.Class | SymbolFlags.Enum | SymbolFlags.EnumMember, SymbolFlags.Value & SymbolFlags.Type);
        Assert.True(SymbolFlags.Function.IsValue());
        Assert.False(SymbolFlags.Function.IsType());
        Assert.True(SymbolFlags.TypeAlias.IsType());
        Assert.False(SymbolFlags.TypeAlias.IsValue());

        Assert.True(SymbolFlags.Namespace.IsNamespace());
        Assert.True(SymbolFlags.Namespace.IsModule());
        Assert.False(SymbolFlags.Enum.IsModule());
        Assert.True(SymbolFlags.Module.IsModule());
        Assert.True(SymbolFlags.Module.IsNamespace());
        Assert.True(SymbolFlags.Accessor.IsAccessor());
        Assert.True(SymbolFlags.Accessor.IsPropertyOrAccessor());

        Assert.True(SymbolFlags.Interface.IsType());
        Assert.True(SymbolFlags.Interface.IsInterface());
        Assert.False(SymbolFlags.Interface.IsValue());
        Assert.True(SymbolFlags.Interface.IsModuleMember());
        Assert.True(SymbolFlags.Interface.IsLateBindingContainer());

        Assert.True(SymbolFlags.Class.IsValue());
        Assert.True(SymbolFlags.Class.IsType());
        Assert.True(SymbolFlags.Class.IsClass());
        Assert.True(SymbolFlags.Class.IsBlockScoped());
        Assert.True(SymbolFlags.Class.HasLocalExport());
        Assert.True(SymbolFlags.Class.SupportsDefaultModifier());
        Assert.True(SymbolFlags.Class.IsLateBindingContainer());

        Assert.True(SymbolFlags.RegularEnum.IsValue());
        Assert.True(SymbolFlags.RegularEnum.IsType());
        Assert.True(SymbolFlags.RegularEnum.IsNamespace());
        Assert.False(SymbolFlags.RegularEnum.IsModule());
        Assert.True(SymbolFlags.RegularEnum.IsEnum());
        Assert.True(SymbolFlags.RegularEnum.IsBlockScoped());
        Assert.True(SymbolFlags.ConstEnum.IsEnum());
        Assert.True(SymbolFlags.ConstEnum.IsNamespace());

        Assert.True(SymbolFlags.ValueModule.IsValue());
        Assert.False(SymbolFlags.ValueModule.IsType());
        Assert.True(SymbolFlags.ValueModule.IsNamespace());
        Assert.True(SymbolFlags.ValueModule.IsModule());
        Assert.True(SymbolFlags.ValueModule.HasLocalExport());

        Assert.False(SymbolFlags.NamespaceModule.IsValue());
        Assert.True(SymbolFlags.NamespaceModule.IsNamespace());
        Assert.True(SymbolFlags.NamespaceModule.IsModule());

        Assert.True(SymbolFlags.Variable.IsVariable());
        Assert.True(SymbolFlags.FunctionScopedVariable.IsFunctionScopedVariable());
        Assert.False(SymbolFlags.FunctionScopedVariable.IsBlockScoped());
        Assert.True(SymbolFlags.BlockScopedVariable.IsBlockScopedVariable());
        Assert.True(SymbolFlags.BlockScopedVariable.IsBlockScoped());

        Assert.True(SymbolFlags.Property.IsPropertyOrAccessor());
        Assert.True(SymbolFlags.Property.IsClassMember());
        Assert.True(SymbolFlags.GetAccessor.IsAccessor());
        Assert.True(SymbolFlags.GetAccessor.IsPropertyOrAccessor());
        Assert.True(SymbolFlags.GetAccessor.IsClassMember());
        Assert.True(SymbolFlags.SetAccessor.IsAccessor());

        Assert.True(SymbolFlags.TypeAlias.IsType());
        Assert.False(SymbolFlags.TypeAlias.IsValue());
        Assert.True(SymbolFlags.TypeAlias.IsTypeAlias());
        Assert.True(SymbolFlags.TypeAlias.IsModuleMember());
        Assert.True(SymbolFlags.Alias.IsAlias());
        Assert.True(SymbolFlags.Alias.IsModuleMember());
        Assert.False(SymbolFlags.Alias.IsValue());
        Assert.False(SymbolFlags.Alias.IsType());

        var combined = SymbolFlags.Function | SymbolFlags.ValueModule;
        Assert.True(combined.HasAll(SymbolFlags.Function | SymbolFlags.ValueModule));
        Assert.True(combined.HasAny(SymbolFlags.Value));
        Assert.True(combined.IsValue());
        Assert.True(combined.IsNamespace());
    }

    [Fact]
    public void PublicTypeSymbolsClassifyAndMergeTogether()
    {
        var syntax = ParseSample();
        var resolver = new TypeResolver(
            syntax.File.Source,
            syntax.Diagnostics,
            new Dictionary<string, TypeSymbol>(),
            new Dictionary<string, ValueSymbol>());

        var interfaceSymbol = new InterfaceSymbol(Assert.IsType<InterfaceDeclarationSyntax>(syntax.File.Statements[0]), resolver);
        var aliasSymbol = new TypeAliasSymbol(Assert.IsType<TypeAliasDeclarationSyntax>(syntax.File.Statements[1]), resolver);
        var classDeclaration = Assert.IsType<ClassDeclarationSyntax>(syntax.File.Statements[2]);
        var classSymbol = new ClassSymbol(classDeclaration.Name?.Value ?? "default", classDeclaration, resolver);
        var enumSymbol = new EnumSymbol(Assert.IsType<EnumDeclarationSyntax>(syntax.File.Statements[3]));
        var constEnumSymbol = new EnumSymbol(Assert.IsType<EnumDeclarationSyntax>(syntax.File.Statements[4]));

        Assert.Equal(SymbolFlags.Interface, SymbolFlagsAdapter.GetFlags(interfaceSymbol));
        Assert.Equal(SymbolFlags.TypeAlias, SymbolFlagsAdapter.GetFlags(aliasSymbol));
        Assert.Equal(SymbolFlags.Class, SymbolFlagsAdapter.GetFlags(classSymbol));
        Assert.Equal(SymbolFlags.RegularEnum, SymbolFlagsAdapter.GetFlags(enumSymbol));
        Assert.Equal(SymbolFlags.ConstEnum, SymbolFlagsAdapter.GetFlags(constEnumSymbol));

        var interfaceFlags = SymbolFlagsAdapter.GetFlags(interfaceSymbol);
        Assert.True(interfaceFlags.IsType());
        Assert.False(interfaceFlags.IsValue());

        var classFlags = SymbolFlagsAdapter.GetFlags(classSymbol);
        Assert.True(classFlags.IsValue());
        Assert.True(classFlags.IsType());

        var enumFlags = SymbolFlagsAdapter.GetFlags(enumSymbol);
        Assert.True(enumFlags.IsValue());
        Assert.True(enumFlags.IsType());
        Assert.True(enumFlags.IsNamespace());
        Assert.True(enumFlags.IsEnum());
        Assert.Equal(SymbolFlags.RegularEnumExcludes, SymbolFlagsAdapter.GetExcludes(enumFlags));

        Assert.Equal(SymbolFlags.ClassExcludes, SymbolFlagsAdapter.GetExcludes(classFlags));
        Assert.Equal(SymbolFlags.InterfaceExcludes, SymbolFlagsAdapter.GetExcludes(interfaceFlags));
        Assert.Equal(SymbolFlags.TypeAliasExcludes, SymbolFlagsAdapter.GetExcludes(SymbolFlagsAdapter.GetFlags(aliasSymbol)));

        // Interfaces merge with interfaces and with classes; repeated classes conflict at binder level.
        Assert.True(SymbolFlagsAdapter.CanMerge(interfaceSymbol, interfaceSymbol));
        Assert.True(SymbolFlagsAdapter.CanMerge(classSymbol, interfaceSymbol));
        Assert.True(SymbolFlagsAdapter.CanMerge(interfaceSymbol, classSymbol));
        Assert.False(SymbolFlagsAdapter.CanMerge(classSymbol, classSymbol));

        // Regular enums merge only with regular enums; const enums merge only with const enums.
        Assert.True(SymbolFlagsAdapter.CanMerge(enumSymbol, enumSymbol));
        Assert.False(SymbolFlagsAdapter.CanMerge(enumSymbol, constEnumSymbol));
        Assert.False(SymbolFlagsAdapter.CanMerge(constEnumSymbol, enumSymbol));
        Assert.True(SymbolFlagsAdapter.CanMerge(constEnumSymbol, constEnumSymbol));

        // Enums do not merge with interfaces, and a type alias does not merge with type declarations.
        Assert.False(SymbolFlagsAdapter.CanMerge(enumSymbol, interfaceSymbol));
        Assert.False(SymbolFlagsAdapter.CanMerge(interfaceSymbol, enumSymbol));
        Assert.False(SymbolFlagsAdapter.CanMerge(aliasSymbol, aliasSymbol));
        Assert.False(SymbolFlagsAdapter.CanMerge(interfaceSymbol, aliasSymbol));
        Assert.False(SymbolFlagsAdapter.CanMerge(aliasSymbol, interfaceSymbol));
        Assert.False(SymbolFlagsAdapter.CanMerge(classSymbol, aliasSymbol));
        Assert.False(SymbolFlagsAdapter.CanMerge(aliasSymbol, classSymbol));
    }

    [Fact]
    public void PublicValueSymbolsClassifyAndMergeTogether()
    {
        var syntax = ParseSample();
        var functionDeclaration = Assert.IsType<FunctionDeclarationSyntax>(syntax.File.Statements[5]);
        var exportAssignment = Assert.IsType<ExportAssignmentSyntax>(syntax.File.Statements[6]);
        var classDeclaration = Assert.IsType<ClassDeclarationSyntax>(syntax.File.Statements[2]);
        var enumDeclaration = Assert.IsType<EnumDeclarationSyntax>(syntax.File.Statements[3]);
        var constEnumDeclaration = Assert.IsType<EnumDeclarationSyntax>(syntax.File.Statements[4]);

        var varSymbol = new ValueSymbol("v", default) { DeclarationKind = SyntaxKind.VarKeyword };
        var letSymbol = new ValueSymbol("l", default) { DeclarationKind = SyntaxKind.LetKeyword };
        var constSymbol = new ValueSymbol("c", default) { DeclarationKind = SyntaxKind.ConstKeyword, IsConst = true };
        var usingSymbol = new ValueSymbol("u", default) { DeclarationKind = SyntaxKind.UsingKeyword };
        var constFallback = new ValueSymbol("cf", default) { IsConst = true };
        var functionSymbol = new ValueSymbol("f", default)
        {
            IsFunction = true,
            FunctionDeclaration = functionDeclaration,
        };
        var classValue = new ValueSymbol("C", default) { ClassDeclaration = classDeclaration };
        var enumValue = new ValueSymbol("E", default) { EnumDeclaration = enumDeclaration };
        var constEnumValue = new ValueSymbol("CE", default) { EnumDeclaration = constEnumDeclaration };
        var namespaceValue = new ValueSymbol("N", default)
        {
            Type = new ObjectType("N", static () => Array.Empty<TsProperty>()),
            IsTypeResolved = true,
        };
        var defaultExportValue = new ValueSymbol("default", default)
        {
            ExportExpressionDeclaration = exportAssignment.Expression,
        };
        var plainValue = new ValueSymbol("plain", default);

        Assert.Equal(SymbolFlags.FunctionScopedVariable, SymbolFlagsAdapter.GetFlags(varSymbol));
        Assert.True(SymbolFlagsAdapter.GetFlags(varSymbol).IsValue());
        Assert.True(SymbolFlagsAdapter.GetFlags(varSymbol).IsVariable());
        Assert.True(SymbolFlagsAdapter.GetFlags(varSymbol).IsFunctionScopedVariable());
        Assert.False(SymbolFlagsAdapter.GetFlags(varSymbol).IsBlockScoped());

        foreach (var blockScoped in new[] { letSymbol, constSymbol, usingSymbol, constFallback })
        {
            var flags = SymbolFlagsAdapter.GetFlags(blockScoped);
            Assert.Equal(SymbolFlags.BlockScopedVariable, flags);
            Assert.True(flags.IsValue());
            Assert.True(flags.IsBlockScopedVariable());
            Assert.True(flags.IsBlockScoped());
            Assert.Equal(SymbolFlags.BlockScopedVariableExcludes, SymbolFlagsAdapter.GetExcludes(flags));
        }

        Assert.Equal(SymbolFlags.Function, SymbolFlagsAdapter.GetFlags(functionSymbol));
        Assert.True(SymbolFlagsAdapter.GetFlags(functionSymbol).IsValue());
        Assert.False(SymbolFlagsAdapter.GetFlags(functionSymbol).IsType());
        Assert.True(SymbolFlagsAdapter.GetFlags(functionSymbol).IsFunction());
        Assert.True(SymbolFlagsAdapter.GetFlags(functionSymbol).IsLateBindingContainer());

        Assert.Equal(SymbolFlags.Class, SymbolFlagsAdapter.GetFlags(classValue));
        Assert.True(SymbolFlagsAdapter.GetFlags(classValue).IsValue());
        Assert.True(SymbolFlagsAdapter.GetFlags(classValue).IsType());

        Assert.Equal(SymbolFlags.RegularEnum, SymbolFlagsAdapter.GetFlags(enumValue));
        Assert.Equal(SymbolFlags.ConstEnum, SymbolFlagsAdapter.GetFlags(constEnumValue));
        Assert.True(SymbolFlagsAdapter.GetFlags(enumValue).IsNamespace());
        Assert.True(SymbolFlagsAdapter.GetFlags(constEnumValue).IsEnum());

        Assert.Equal(SymbolFlags.ValueModule, SymbolFlagsAdapter.GetFlags(namespaceValue));
        Assert.True(SymbolFlagsAdapter.GetFlags(namespaceValue).IsValue());
        Assert.False(SymbolFlagsAdapter.GetFlags(namespaceValue).IsType());
        Assert.True(SymbolFlagsAdapter.GetFlags(namespaceValue).IsNamespace());
        Assert.True(SymbolFlagsAdapter.GetFlags(namespaceValue).IsModule());

        Assert.Equal(SymbolFlags.Property, SymbolFlagsAdapter.GetFlags(defaultExportValue));
        Assert.True(SymbolFlagsAdapter.GetFlags(defaultExportValue).IsValue());
        Assert.True(SymbolFlagsAdapter.GetFlags(defaultExportValue).IsPropertyOrAccessor());

        Assert.Equal(SymbolFlags.None, SymbolFlagsAdapter.GetFlags(plainValue));
        Assert.True(SymbolFlagsAdapter.GetFlags(plainValue).IsNone());

        // Same-kind declarations merge only where the upstream exclusion masks allow it.
        Assert.True(SymbolFlagsAdapter.CanMerge(varSymbol, varSymbol));
        Assert.False(SymbolFlagsAdapter.CanMerge(varSymbol, letSymbol));
        Assert.False(SymbolFlagsAdapter.CanMerge(letSymbol, varSymbol));
        Assert.False(SymbolFlagsAdapter.CanMerge(letSymbol, letSymbol));
        Assert.True(SymbolFlagsAdapter.CanMerge(functionSymbol, functionSymbol));
        Assert.False(SymbolFlagsAdapter.CanMerge(varSymbol, functionSymbol));
        Assert.False(SymbolFlagsAdapter.CanMerge(functionSymbol, varSymbol));
        Assert.False(SymbolFlagsAdapter.CanMerge(varSymbol, classValue));

        // Namespaces merge with function, class, enum, and namespace values, but never with variables.
        Assert.True(SymbolFlagsAdapter.CanMerge(classValue, namespaceValue));
        Assert.True(SymbolFlagsAdapter.CanMerge(namespaceValue, classValue));
        Assert.True(SymbolFlagsAdapter.CanMerge(functionSymbol, namespaceValue));
        Assert.True(SymbolFlagsAdapter.CanMerge(namespaceValue, functionSymbol));
        Assert.True(SymbolFlagsAdapter.CanMerge(enumValue, namespaceValue));
        Assert.True(SymbolFlagsAdapter.CanMerge(namespaceValue, enumValue));
        Assert.False(SymbolFlagsAdapter.CanMerge(varSymbol, namespaceValue));
        Assert.False(SymbolFlagsAdapter.CanMerge(namespaceValue, varSymbol));

        // Const and regular enum values do not merge with each other.
        Assert.False(SymbolFlagsAdapter.CanMerge(enumValue, constEnumValue));
        Assert.False(SymbolFlagsAdapter.CanMerge(constEnumValue, enumValue));
    }

    [Fact]
    public void MergeHelpersApplyUpstreamExclusionAndSpecialCaseRules()
    {
        var expectations = new (SymbolFlags Declared, SymbolFlags Excludes)[]
        {
            (SymbolFlags.None, SymbolFlags.None),
            (SymbolFlags.FunctionScopedVariable, SymbolFlags.FunctionScopedVariableExcludes),
            (SymbolFlags.BlockScopedVariable, SymbolFlags.BlockScopedVariableExcludes),
            (SymbolFlags.Property, SymbolFlags.PropertyExcludes),
            (SymbolFlags.EnumMember, SymbolFlags.EnumMemberExcludes),
            (SymbolFlags.Function, SymbolFlags.FunctionExcludes),
            (SymbolFlags.Class, SymbolFlags.ClassExcludes),
            (SymbolFlags.Interface, SymbolFlags.InterfaceExcludes),
            (SymbolFlags.RegularEnum, SymbolFlags.RegularEnumExcludes),
            (SymbolFlags.ConstEnum, SymbolFlags.ConstEnumExcludes),
            (SymbolFlags.ValueModule, SymbolFlags.ValueModuleExcludes),
            (SymbolFlags.NamespaceModule, SymbolFlags.NamespaceModuleExcludes),
            (SymbolFlags.Method, SymbolFlags.MethodExcludes),
            (SymbolFlags.GetAccessor, SymbolFlags.GetAccessorExcludes),
            (SymbolFlags.SetAccessor, SymbolFlags.SetAccessorExcludes),
            (SymbolFlags.Accessor, SymbolFlags.AccessorExcludes),
            (SymbolFlags.TypeParameter, SymbolFlags.TypeParameterExcludes),
            (SymbolFlags.TypeAlias, SymbolFlags.TypeAliasExcludes),
            (SymbolFlags.Alias, SymbolFlags.AliasExcludes),
            (SymbolFlags.Method | SymbolFlags.Optional, SymbolFlags.MethodExcludes),
        };

        foreach (var (declared, excludes) in expectations)
        {
            Assert.Equal(excludes, SymbolFlagsAdapter.GetExcludes(declared));
        }

        // Property, get accessor, and set accessor combinations are governed by their masks.
        Assert.True(SymbolFlagsAdapter.CanMerge(SymbolFlags.Property, SymbolFlags.GetAccessor));
        Assert.True(SymbolFlagsAdapter.CanMerge(SymbolFlags.GetAccessor, SymbolFlags.SetAccessor));
        Assert.True(SymbolFlagsAdapter.CanMerge(SymbolFlags.GetAccessor, SymbolFlags.Property));
        Assert.False(SymbolFlagsAdapter.CanMerge(SymbolFlags.GetAccessor, SymbolFlags.Method));
        Assert.True(SymbolFlagsAdapter.CanMerge(SymbolFlags.Method, SymbolFlags.Method));
        Assert.False(SymbolFlagsAdapter.CanMerge(SymbolFlags.Method, SymbolFlags.GetAccessor));

        // Assignment declarations merge with variables regardless of other value flags.
        Assert.False(SymbolFlagsAdapter.CanMerge(SymbolFlags.Property, SymbolFlags.BlockScopedVariable));
        Assert.True(SymbolFlagsAdapter.CanMerge(SymbolFlags.Property | SymbolFlags.Assignment, SymbolFlags.BlockScopedVariable));
        Assert.True(SymbolFlagsAdapter.CanMerge(SymbolFlags.BlockScopedVariable, SymbolFlags.Property | SymbolFlags.Assignment));

        // Replaceable-by-method properties are replaced rather than reported as duplicates.
        Assert.False(SymbolFlagsAdapter.CanMerge(SymbolFlags.Property, SymbolFlags.Class));
        Assert.True(SymbolFlagsAdapter.CanMerge(SymbolFlags.Property | SymbolFlags.ReplaceableByMethod, SymbolFlags.Class));

        Assert.Throws<ArgumentOutOfRangeException>(() => SymbolFlagsAdapter.GetExcludes(SymbolFlags.Class | SymbolFlags.Interface));
    }

    private static (SourceFileSyntax File, DiagnosticBag Diagnostics) ParseSample()
    {
        const string source = """
            interface I { a: number; }
            type T = string;
            class C { m(): void {} }
            enum E { A }
            const enum CE { B }
            function f(): void {}
            export default 1 + 2;
            """;

        var diagnostics = new DiagnosticBag();
        var file = Parser.ParseSourceFile(SourceText.FromString(source, "symbol-flags-sample.ts"), diagnostics);
        Assert.Empty(diagnostics.Diagnostics);
        return (file, diagnostics);
    }
}

