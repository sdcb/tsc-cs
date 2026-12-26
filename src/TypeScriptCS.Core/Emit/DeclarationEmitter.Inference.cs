using System.Globalization;
using System.Text.Json;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;
using TypeScriptCS.StringUtil;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class DeclarationEmitter
{
    private Dictionary<MethodDeclarationSyntax, DeclaredType>? _methodReturnCacheStorage;
    private Dictionary<(ClassDeclarationSyntax Class, string Name, bool IsStatic), DeclaredType>? _classMemberTypeCacheStorage;
    private HashSet<(ClassDeclarationSyntax Class, string Name, bool IsStatic)>? _inferringClassMembersStorage;
    private Dictionary<string, JsonModuleShape?>? _jsonModuleShapeCacheStorage;
    private HashSet<(SourceFileSyntax File, string Name)>? _convertingTypeQueriesStorage;
    private Dictionary<MethodDeclarationSyntax, DeclaredType> _methodReturnCache => _methodReturnCacheStorage ??= [];
    private Dictionary<(ClassDeclarationSyntax Class, string Name, bool IsStatic), DeclaredType> _classMemberTypeCache =>
        _classMemberTypeCacheStorage ??= [];
    private HashSet<(ClassDeclarationSyntax Class, string Name, bool IsStatic)> _inferringClassMembers =>
        _inferringClassMembersStorage ??= [];
    private Dictionary<string, JsonModuleShape?> _jsonModuleShapeCache =>
        _jsonModuleShapeCacheStorage ??= new(StringComparer.OrdinalIgnoreCase);
    private HashSet<(SourceFileSyntax File, string Name)> _convertingTypeQueries =>
        _convertingTypeQueriesStorage ??= [];

    private readonly record struct MappedKeyName(string Name, bool IsUniqueSymbol = false, bool IsNumeric = false);

    private sealed class InferenceScope
    {
        public InferenceScope? Parent { get; init; }

        public Dictionary<string, DeclaredType> Locals { get; } = new(StringComparer.Ordinal);

        public ClassDeclarationSyntax? ClassDeclaration { get; init; }

        public SourceFileSyntax? SourceFile { get; init; }

        public bool TryGetLocal(string name, out DeclaredType type)
        {
            for (var scope = this; scope is not null; scope = scope.Parent)
            {
                if (scope.Locals.TryGetValue(name, out type!))
                {
                    return true;
                }
            }

            type = null!;
            return false;
        }
    }

    private sealed class FileDeclarationIndex
    {
        public Dictionary<string, List<IndexedDeclaration>> DeclarationsByName { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, ImportBinding> ImportsByName { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<ResolvedDeclaration>> ExportedDeclarationsByName { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> LocalExportAliases { get; } = new(StringComparer.Ordinal);
        public List<ReexportBinding> Reexports { get; } = [];
    }

    private sealed record ResolvedDeclaration(IndexedDeclaration Declaration, SourceFileSyntax File);

    private sealed record ReexportBinding(string ModuleSpecifier, string ImportedName, string ExportedName);

    private sealed record JsonModuleShape(DeclaredType RootType, IReadOnlyList<DeclaredProperty> Properties);

    private DeclaredType InferVariableDeclarationType(VariableDeclarationSyntax declaration, InferenceScope? scope)
    {
        if (declaration.Type is not null)
        {
            var owner = SourceFileForNode(declaration) ?? CurrentFile(scope) ?? _sourceFile;
            return owner is not null && _sourceFile is not null && !IsSameSourceFile(owner, _sourceFile)
                ? ConvertExternalDeclarationType(declaration.Type, owner)
                : new SyntaxDeclaredType(declaration.Type);
        }

        if (declaration.Name is ArrayBindingPatternSyntax arrayBindingPattern)
        {
            if (declaration.Initializer is ArrayLiteralExpressionSyntax arrayLiteral)
            {
                if (arrayBindingPattern.Elements.Count == 1 && arrayBindingPattern.Elements[0].IsRest)
                {
                    return InferArrayLiteralType(arrayLiteral, scope);
                }

                return InferArrayBindingLiteralType(arrayLiteral, scope);
            }

            return declaration.Initializer is not null
                ? InferExpressionType(declaration.Initializer, scope)
                : new KeywordDeclaredType("any");
        }

        if (declaration.Name is ObjectBindingPatternSyntax)
        {
            return declaration.Initializer is ObjectLiteralExpressionSyntax objectLiteral
                ? InferObjectLiteralType(objectLiteral, scope, (ObjectBindingPatternSyntax)declaration.Name)
                : declaration.Initializer is not null
                    ? InferExpressionType(declaration.Initializer, scope)
                    : new KeywordDeclaredType("any");
        }

        if (declaration.Name is not IdentifierNameSyntax)
        {
            return new KeywordDeclaredType("any");
        }

        if (declaration.Initializer is not null)
        {
            return InferExpressionType(declaration.Initializer, scope);
        }

        return new KeywordDeclaredType("any");
    }

    private DeclaredType InferExpressionTypeForBindingPattern(
        ExpressionSyntax expression,
        NameSyntax bindingName,
        InferenceScope? scope)
    {
        if (bindingName is ArrayBindingPatternSyntax arrayBindingPattern &&
            expression is ArrayLiteralExpressionSyntax arrayLiteral)
        {
            if (arrayBindingPattern.Elements.Count == 1 && arrayBindingPattern.Elements[0].IsRest)
            {
                return InferArrayLiteralType(arrayLiteral, scope);
            }

            return InferArrayBindingLiteralType(arrayLiteral, scope);
        }

        if (bindingName is ObjectBindingPatternSyntax objectPattern &&
            expression is ObjectLiteralExpressionSyntax objectLiteral)
        {
            return InferObjectLiteralType(objectLiteral, scope, objectPattern);
        }

        return InferExpressionType(expression, scope);
    }

    private DeclaredType ConvertExternalDeclarationType(
        TypeSyntax syntax,
        SourceFileSyntax owner,
        IReadOnlyDictionary<string, DeclaredType>? substitutions = null)
    {
        if (substitutions is not null &&
            syntax is TypeReferenceSyntax { TypeArguments.Count: 0, TypeName: IdentifierNameSyntax mappedIdentifier } &&
            substitutions.TryGetValue(mappedIdentifier.Value, out var substitution))
        {
            return substitution;
        }

        switch (syntax)
        {
            case ParenthesizedTypeSyntax parenthesized:
                return ConvertExternalDeclarationType(parenthesized.Type, owner, substitutions);
            case TypeReferenceSyntax reference:
                return ConvertExternalTypeReference(reference, owner);
            case FunctionTypeSyntax function:
                var inheritedLiteralRenames = new Dictionary<string, string>(StringComparer.Ordinal);
                if (substitutions is not null)
                {
                    foreach (var pair in substitutions)
                    {
                        if (pair.Value is LiteralDeclaredType literal)
                        {
                            inheritedLiteralRenames[pair.Key] = literal.Text;
                        }
                    }
                }

                var functionSubstitutions = substitutions is null
                    ? new Dictionary<string, DeclaredType>(StringComparer.Ordinal)
                    : new Dictionary<string, DeclaredType>(substitutions, StringComparer.Ordinal);
                var reservedNames = new HashSet<string>(functionSubstitutions.Keys, StringComparer.Ordinal);
                foreach (var typeParameter in function.TypeParameters)
                {
                    var name = typeParameter.Name.Value;
                    functionSubstitutions[name] = new NamedDeclaredType(name);
                    reservedNames.Add(name);
                    inheritedLiteralRenames.Remove(name);
                }

                var typeParameterRenames = new Dictionary<string, string>(inheritedLiteralRenames, StringComparer.Ordinal);
                foreach (var typeParameter in function.TypeParameters)
                {
                    foreach (var constraintOrDefault in new[] { typeParameter.Constraint, typeParameter.Default })
                    {
                        if (constraintOrDefault is null)
                        {
                            continue;
                        }

                        var nestedRenames = new Dictionary<string, string>(StringComparer.Ordinal);
                        CollectExternalSyntaxRenames(constraintOrDefault, owner, nestedRenames);
                        foreach (var pair in nestedRenames)
                        {
                            if (!reservedNames.Contains(pair.Key))
                            {
                                typeParameterRenames[pair.Key] = pair.Value;
                            }
                        }
                    }
                }

                var convertedParameterTypes = function.Parameters
                    .Select(parameter => parameter.Type is null
                        ? null
                        : parameter.Type)
                    .Select(type => type is null ? null : (DeclaredType?)ConvertExternalDeclarationType(type, owner, functionSubstitutions))
                    .ToArray();
                return new FunctionDeclaredType(
                    function.TypeParameters,
                    function.Parameters,
                    function.ReturnType is null
                        ? new KeywordDeclaredType("void")
                        : ConvertExternalDeclarationType(function.ReturnType, owner, functionSubstitutions),
                    function.IsConstructor,
                    function.IsAbstract,
                    convertedParameterTypes,
                    typeParameterRenames.Count == 0 ? null : typeParameterRenames);
            case ArrayTypeSyntax array:
                return new ArrayDeclaredType(
                    ConvertExternalDeclarationType(array.ElementType, owner, substitutions),
                    array.IsReadonly);
            case TupleTypeSyntax tuple:
                return new TupleDeclaredType(tuple.Elements
                    .Select(element => ConvertExternalDeclarationType(element, owner, substitutions))
                    .ToArray());
            case UnionTypeSyntax union:
                return new UnionDeclaredType(union.Types
                    .Select(type => ConvertExternalDeclarationType(type, owner, substitutions))
                    .ToArray());
            case IntersectionTypeSyntax intersection:
                return new IntersectionDeclaredType(intersection.Types
                    .Select(type => ConvertExternalDeclarationType(type, owner, substitutions))
                    .ToArray());
            case ObjectTypeSyntax objectType:
                return ConvertExternalObjectType(objectType, owner, substitutions);
            case MappedTypeSyntax mapped:
                return ConvertExternalMappedType(mapped, owner, substitutions);
            case TypeQuerySyntax query:
                return ConvertExternalTypeQuery(query, owner);
            case TypeOperatorSyntax
                {
                    OperatorToken: SyntaxKind.ReadonlyKeyword,
                    Type: ArrayTypeSyntax readonlyArray,
                }:
                return new ArrayDeclaredType(
                    ConvertExternalDeclarationType(readonlyArray.ElementType, owner, substitutions),
                    IsReadonly: true);
            default:
                return CreateExternalSyntaxDeclaredType(syntax, owner);
        }
    }

    private DeclaredType CreateExternalSyntaxDeclaredType(TypeSyntax syntax, SourceFileSyntax owner)
    {
        var renames = new Dictionary<string, string>(StringComparer.Ordinal);
        CollectExternalSyntaxRenames(syntax, owner, renames);
        return new SyntaxDeclaredType(
            syntax,
            MapSource: false,
            Renames: renames.Count == 0 ? null : renames);
    }

    private void CollectExternalSyntaxRenames(
        TypeSyntax syntax,
        SourceFileSyntax owner,
        Dictionary<string, string> renames)
    {
        switch (syntax)
        {
            case TypeReferenceSyntax reference:
                if (reference.TypeName is IdentifierNameSyntax identifier &&
                    !renames.ContainsKey(identifier.Value) &&
                    ResolveNameDeclaration(owner, identifier.Value) is { } resolved &&
                    CreateResolvedDeclaredType(resolved, []) is NamedDeclaredType named)
                {
                    renames[identifier.Value] = ResolveDeclaredTypeName(named);
                }

                foreach (var argument in reference.TypeArguments)
                {
                    CollectExternalSyntaxRenames(argument, owner, renames);
                }

                break;
            case ParenthesizedTypeSyntax parenthesized:
                CollectExternalSyntaxRenames(parenthesized.Type, owner, renames);
                break;
            case ArrayTypeSyntax array:
                CollectExternalSyntaxRenames(array.ElementType, owner, renames);
                break;
            case TupleTypeSyntax tuple:
                foreach (var element in tuple.Elements)
                {
                    CollectExternalSyntaxRenames(element, owner, renames);
                }

                break;
            case UnionTypeSyntax union:
                foreach (var member in union.Types)
                {
                    CollectExternalSyntaxRenames(member, owner, renames);
                }

                break;
            case IntersectionTypeSyntax intersection:
                foreach (var member in intersection.Types)
                {
                    CollectExternalSyntaxRenames(member, owner, renames);
                }

                break;
            case ConditionalTypeSyntax conditional:
                CollectExternalSyntaxRenames(conditional.CheckType, owner, renames);
                CollectExternalSyntaxRenames(conditional.ExtendsType, owner, renames);
                CollectExternalSyntaxRenames(conditional.TrueType, owner, renames);
                CollectExternalSyntaxRenames(conditional.FalseType, owner, renames);
                break;
            case InferTypeSyntax { Constraint: { } constraint }:
                CollectExternalSyntaxRenames(constraint, owner, renames);
                break;
            case MappedTypeSyntax mapped:
                CollectExternalSyntaxRenames(mapped.Constraint, owner, renames);
                if (mapped.NameType is not null)
                {
                    CollectExternalSyntaxRenames(mapped.NameType, owner, renames);
                }

                if (mapped.Type is not null)
                {
                    CollectExternalSyntaxRenames(mapped.Type, owner, renames);
                }

                break;
            case IndexedAccessTypeSyntax indexed:
                CollectExternalSyntaxRenames(indexed.ObjectType, owner, renames);
                CollectExternalSyntaxRenames(indexed.IndexType, owner, renames);
                break;
            case KeyOfTypeSyntax keyOf:
                CollectExternalSyntaxRenames(keyOf.Type, owner, renames);
                break;
            case TypeOperatorSyntax typeOperator:
                CollectExternalSyntaxRenames(typeOperator.Type, owner, renames);
                break;
            case RestTypeSyntax rest:
                CollectExternalSyntaxRenames(rest.Type, owner, renames);
                break;
            case OptionalTypeSyntax optional:
                CollectExternalSyntaxRenames(optional.Type, owner, renames);
                break;
            case NamedTupleMemberSyntax namedTupleMember:
                CollectExternalSyntaxRenames(namedTupleMember.Type, owner, renames);
                break;
            case ObjectTypeSyntax objectType:
                foreach (var member in objectType.Members)
                {
                    if (member is PropertySignatureSyntax { Type: { } propertyType })
                    {
                        CollectExternalSyntaxRenames(propertyType, owner, renames);
                    }
                }

                break;
            case FunctionTypeSyntax functionType:
                foreach (var typeParameter in functionType.TypeParameters)
                {
                    if (typeParameter.Constraint is not null)
                    {
                        CollectExternalSyntaxRenames(typeParameter.Constraint, owner, renames);
                    }

                    if (typeParameter.Default is not null)
                    {
                        CollectExternalSyntaxRenames(typeParameter.Default, owner, renames);
                    }
                }

                foreach (var parameter in functionType.Parameters)
                {
                    if (parameter.Type is not null)
                    {
                        CollectExternalSyntaxRenames(parameter.Type, owner, renames);
                    }
                }

                if (functionType.ReturnType is not null)
                {
                    CollectExternalSyntaxRenames(functionType.ReturnType, owner, renames);
                }

                break;
        }
    }

    private DeclaredType ConvertExternalObjectType(
        ObjectTypeSyntax objectType,
        SourceFileSyntax owner,
        IReadOnlyDictionary<string, DeclaredType>? substitutions = null) =>
        ConvertObjectMembersToDeclaredType(objectType.Members, owner, substitutions);

    private DeclaredType ConvertObjectMembersToDeclaredType(
        IReadOnlyList<TypeElementSyntax> members,
        SourceFileSyntax owner,
        IReadOnlyDictionary<string, DeclaredType>? substitutions = null)
    {
        var properties = new List<DeclaredProperty>();
        var mapNameNode = _sourceFile is not null && IsSameSourceFile(owner, _sourceFile);
        foreach (var member in members)
        {
            if (member is not PropertySignatureSyntax property)
            {
                continue;
            }

            var name = GetPropertyNameText(property.Name);

            var propertyType = property.Type is not null
                ? ConvertExternalDeclarationType(property.Type, owner, substitutions)
                : new KeywordDeclaredType("any");
            // Property annotations are reused by declaration emit rather than expanded. Preserve
            // annotations whose display form changed with unique-symbol mapped-type expansion.
            TypeSyntax? annotationSyntax = property.Type switch
            {
                TypeQuerySyntax query => query,
                MappedTypeSyntax mapped when HasDirectNonSerializableProperty(propertyType) => mapped,
                _ => null,
            };
            properties.Add(new DeclaredProperty(
                name,
                property.IsOptional,
                propertyType,
                NameNode: property.Name,
                ReuseTypeAnnotation: property.Type is not null,
                AnnotationSyntax: annotationSyntax,
                MapNameNode: mapNameNode));
        }

        return new ObjectDeclaredType(properties);
    }

    private DeclaredType ConvertExternalMappedType(
        MappedTypeSyntax mapped,
        SourceFileSyntax owner,
        IReadOnlyDictionary<string, DeclaredType>? substitutions = null)
    {
        var constraintKeys = ExpandMappedKeyNames(
            ConvertExternalDeclarationType(mapped.Constraint, owner, substitutions),
            0);
        if (constraintKeys.Count == 0)
        {
            return new SyntaxDeclaredType(mapped, MapSource: false);
        }

        var keys = mapped.NameType is not null
            ? ExpandMappedKeyNames(ConvertExternalDeclarationType(mapped.NameType, owner, substitutions), 0)
            : constraintKeys;
        if (keys.Count == 0)
        {
            return new SyntaxDeclaredType(mapped, MapSource: false);
        }

        keys = MergeMappedKeyNames(keys)
            .OrderBy(static key => key.Name, StringComparer.Ordinal)
            .ToArray();

        var optional = mapped.QuestionToken is not null &&
                       mapped.QuestionModifierToken != SyntaxKind.MinusToken;
        var isReadonly = mapped.ReadonlyModifierToken is SyntaxKind.ReadonlyKeyword or SyntaxKind.PlusToken;
        var properties = new List<DeclaredProperty>(keys.Count);
        foreach (var key in keys)
        {
            var valueType = mapped.Type is not null
                ? ConvertExternalMappedValueType(mapped.Type, owner, mapped.TypeParameterName.Value, key, substitutions)
                : new KeywordDeclaredType("any");
            if (optional && !ContainsUndefined(valueType))
            {
                valueType = new UnionDeclaredType([valueType, new KeywordDeclaredType("undefined")]);
            }

            var formattedKey = "[" + key.Name + "]";
            var name = key.IsUniqueSymbol
                ? formattedKey
                : FormatMappedKeyPropertyName(key);
            properties.Add(new DeclaredProperty(
                name,
                optional,
                valueType,
                NonSerializablePropertyName: key.IsUniqueSymbol ? formattedKey : null,
                IsReadonly: isReadonly));
        }

        return new ObjectDeclaredType(properties);
    }

    private DeclaredType ConvertExternalMappedValueType(
        TypeSyntax syntax,
        SourceFileSyntax owner,
        string parameterName,
        MappedKeyName key,
        IReadOnlyDictionary<string, DeclaredType>? outerSubstitutions = null)
    {
        while (syntax is ParenthesizedTypeSyntax parenthesized)
        {
            syntax = parenthesized.Type;
        }

        var keyLiteral = CreateMappedKeyLiteralType(key);
        if (syntax is TypeReferenceSyntax
            {
                TypeArguments.Count: 0,
                TypeName: IdentifierNameSyntax identifier,
            } &&
            identifier.Value == parameterName)
        {
            return keyLiteral;
        }

        if (syntax is IndexedAccessTypeSyntax indexed &&
            indexed.IndexType is TypeReferenceSyntax
            {
                TypeArguments.Count: 0,
                TypeName: IdentifierNameSyntax indexIdentifier,
            } &&
            indexIdentifier.Value == parameterName)
        {
            var objectType = ConvertExternalDeclarationType(indexed.ObjectType, owner, outerSubstitutions);
            if (objectType is ObjectDeclaredType objectDeclared)
            {
                var propertyName = FormatMappedKeyPropertyName(key);
                var property = objectDeclared.Properties.FirstOrDefault(candidate =>
                    candidate.Name == propertyName ||
                    candidate.Name == key.Name ||
                    candidate.Name == JsStringCodec.Quote(key.Name));
                if (property is not null)
                {
                    return property.Type;
                }
            }
        }

        var substitutions = outerSubstitutions is null
            ? new Dictionary<string, DeclaredType>(StringComparer.Ordinal)
            : new Dictionary<string, DeclaredType>(outerSubstitutions, StringComparer.Ordinal);
        substitutions[parameterName] = keyLiteral;
        return ConvertExternalDeclarationType(syntax, owner, substitutions);
    }

    private static IReadOnlyList<MappedKeyName> MergeMappedKeyNames(IEnumerable<MappedKeyName> keys)
    {
        var byName = new Dictionary<(string Name, bool IsUniqueSymbol), MappedKeyName>();
        foreach (var key in keys)
        {
            var id = (key.Name, key.IsUniqueSymbol);
            if (!byName.TryGetValue(id, out var existing) ||
                key.IsNumeric && !existing.IsNumeric)
            {
                byName[id] = key;
            }
        }

        return byName.Values.ToArray();
    }

    private static DeclaredType CreateMappedKeyLiteralType(MappedKeyName key) =>
        key.IsUniqueSymbol
            ? new KeywordDeclaredType("symbol")
            : new LiteralDeclaredType(
                key.IsNumeric ? key.Name : JsStringCodec.Quote(key.Name),
                KeyName: key.Name,
                IsNumeric: key.IsNumeric);

    private static string FormatMappedKeyPropertyName(MappedKeyName key) =>
        key.IsUniqueSymbol
            ? "[" + key.Name + "]"
            : key.IsNumeric
                ? key.Name
                : IsSimpleDeclaredPropertyName(key.Name) ? key.Name : JsStringCodec.Quote(key.Name);

    private static bool ContainsUndefined(DeclaredType type) => type switch
    {
        KeywordDeclaredType { Keyword: "undefined" } => true,
        SyntaxDeclaredType
        {
            Syntax: KeywordTypeSyntax
            {
                Keyword: SyntaxKind.UndefinedKeyword,
            },
        } => true,
        UnionDeclaredType union => union.Types.Any(ContainsUndefined),
        _ => false,
    };

    private IReadOnlyList<MappedKeyName> ExpandMappedKeyNames(DeclaredType type, int depth)
    {
        if (depth > 8)
        {
            return [];
        }

        switch (type)
        {
            case NamedDeclaredType { TypeAlias: { } alias, SourceFile: { } owner }:
                return ExpandMappedKeyNames(ConvertExternalDeclarationType(alias.Type, owner), depth + 1);
            case UnionDeclaredType union:
                var names = new List<MappedKeyName>();
                foreach (var member in union.Types)
                {
                    foreach (var name in ExpandMappedKeyNames(member, depth + 1))
                    {
                        if (!names.Contains(name))
                        {
                            names.Add(name);
                        }
                    }
                }

                return names;
            case UniqueSymbolDeclaredType unique:
                return [new MappedKeyName(unique.SymbolName, IsUniqueSymbol: true)];
            case LiteralDeclaredType { KeyName: { } literalKeyName } literal:
                return [new MappedKeyName(literalKeyName, IsNumeric: literal.IsNumeric)];
            case SyntaxDeclaredType { Syntax: ParenthesizedTypeSyntax parenthesized }:
                return ExpandMappedKeyNames(new SyntaxDeclaredType(parenthesized.Type, MapSource: false), depth + 1);
            case SyntaxDeclaredType { Syntax: LiteralTypeSyntax literal }:
                if (literal.Literal is LiteralExpressionSyntax expression)
                {
                    return expression.Kind == SyntaxKind.NumericLiteralExpression
                        ? [new MappedKeyName(
                            TemplateLiteralFormatting.FormatNumberLiteral(expression.Text),
                            IsNumeric: true)]
                        : [new MappedKeyName(expression.CookedValue)];
                }

                return [new MappedKeyName(
                    literal.Literal.Text,
                    IsNumeric: literal.Literal.Kind == SyntaxKind.NumericLiteral)];
            default:
                return [];
        }
    }

    private DeclaredType ConvertExternalTypeQuery(TypeQuerySyntax query, SourceFileSyntax owner)
    {
        if (query.TypeArguments.Count > 0)
        {
            return new SyntaxDeclaredType(query, MapSource: false);
        }

        ResolvedDeclaration? resolved = query.ExpressionName switch
        {
            IdentifierNameSyntax identifier => ResolveNameDeclaration(owner, identifier.Value),
            QualifiedNameSyntax qualified => TryResolveQualifiedTypeDeclaration(owner, qualified),
            _ => null,
        };
        if (resolved is null)
        {
            return new SyntaxDeclaredType(query, MapSource: false);
        }

        var name = resolved.Declaration.Name;
        if (resolved.Declaration.Statement is VariableStatementSyntax &&
            resolved.Declaration.VariableDeclaration is { } variable)
        {
            if (IsUniqueSymbolTypeSyntax(variable.Type))
            {
                return new UniqueSymbolDeclaredType(name, resolved.File);
            }

            if (!_convertingTypeQueries.Add((resolved.File, name)))
            {
                return new SyntaxDeclaredType(query, MapSource: false);
            }

            try
            {
                if (variable.Type is not null)
                {
                    return ConvertExternalDeclarationType(variable.Type, resolved.File);
                }

                if (variable.Initializer is not null)
                {
                    var variableScope = new InferenceScope { SourceFile = resolved.File };
                    return InferExpressionType(variable.Initializer, variableScope);
                }

                return new KeywordDeclaredType("any");
            }
            finally
            {
                _convertingTypeQueries.Remove((resolved.File, name));
            }
        }

        return resolved.Declaration.Statement switch
        {
            FunctionDeclarationSyntax => new NamedDeclaredType(
                name,
                SourceFile: resolved.File,
                IsClassReference: true),
            ClassDeclarationSyntax classDeclaration => new NamedDeclaredType(
                name,
                classDeclaration,
                resolved.File,
                IsClassReference: true),
            EnumDeclarationSyntax or ModuleDeclarationSyntax => new NamedDeclaredType(
                name,
                SourceFile: resolved.File,
                IsClassReference: true),
            _ => new SyntaxDeclaredType(query, MapSource: false),
        };
    }

    private static bool IsUniqueSymbolTypeSyntax(TypeSyntax? type) =>
        type is TypeOperatorSyntax
        {
            OperatorToken: SyntaxKind.UniqueKeyword,
            Type: KeywordTypeSyntax { Keyword: SyntaxKind.SymbolKeyword },
        };

    private static bool HasDirectNonSerializableProperty(DeclaredType type) =>
        type is ObjectDeclaredType objectType &&
        objectType.Properties.Any(static property => property.NonSerializablePropertyName is not null);

    private static bool IsSimpleDeclaredPropertyName(string name)
    {
        if (string.IsNullOrEmpty(name) || !(char.IsLetter(name[0]) || name[0] is '_' or '$'))
        {
            return false;
        }

        for (var i = 1; i < name.Length; i++)
        {
            if (!(char.IsLetterOrDigit(name[i]) || name[i] is '_' or '$'))
            {
                return false;
            }
        }

        return true;
    }

    private bool ShouldExpandDefaultExport(ExpressionSyntax expression, out DeclaredType type)
    {
        type = new KeywordDeclaredType("any");
        if (expression is IdentifierExpressionSyntax)
        {
            return false;
        }

        type = InferExpressionType(expression, scope: null);
        if (expression is PropertyAccessExpressionSyntax)
        {
            return type is ObjectDeclaredType or IntersectionDeclaredType or ArrayDeclaredType or TupleDeclaredType or FunctionDeclaredType;
        }

        return true;
    }

    private DeclaredType ConvertExternalTypeReference(TypeReferenceSyntax reference, SourceFileSyntax owner)
    {
        if (reference.TypeName is QualifiedNameSyntax qualifiedName)
        {
            if (TryResolveQualifiedTypeDeclaration(owner, qualifiedName) is { } qualifiedResolved)
            {
                return CreateResolvedDeclaredType(qualifiedResolved, reference.TypeArguments);
            }

            return new SyntaxDeclaredType(reference, MapSource: false);
        }

        if (reference.TypeName is not IdentifierNameSyntax identifier)
        {
            return new SyntaxDeclaredType(reference, MapSource: false);
        }

        var resolved = ResolveNameDeclaration(owner, identifier.Value);
        if (resolved is null)
        {
            return reference.TypeArguments.Count == 0
                ? new NamedDeclaredType(identifier.Value, SourceFile: owner)
                : new SyntaxDeclaredType(reference, MapSource: false);
        }

        return CreateResolvedDeclaredType(resolved, reference.TypeArguments);
    }

    private static DeclaredType CreateResolvedDeclaredType(
        ResolvedDeclaration resolved,
        IReadOnlyList<TypeSyntax> typeArguments)
    {
        var name = resolved.Declaration.Name;
        var arguments = typeArguments.Count == 0 ? null : typeArguments;
        return resolved.Declaration.Statement switch
        {
            ClassDeclarationSyntax classDeclaration => new NamedDeclaredType(
                name,
                classDeclaration,
                resolved.File,
                IsClassReference: false,
                TypeArguments: arguments),
            InterfaceDeclarationSyntax interfaceDeclaration => new NamedDeclaredType(
                name,
                SourceFile: resolved.File,
                Interface: interfaceDeclaration,
                TypeArguments: arguments),
            TypeAliasDeclarationSyntax typeAlias => new NamedDeclaredType(
                name,
                SourceFile: resolved.File,
                TypeAlias: typeAlias,
                TypeArguments: arguments),
            ModuleDeclarationSyntax moduleDeclaration => new NamedDeclaredType(
                name,
                SourceFile: resolved.File,
                Module: moduleDeclaration,
                TypeArguments: arguments),
            _ => new NamedDeclaredType(name, SourceFile: resolved.File, TypeArguments: arguments),
        };
    }

    private ResolvedDeclaration? TryResolveQualifiedTypeDeclaration(SourceFileSyntax owner, QualifiedNameSyntax qualifiedName)
    {
        if (qualifiedName.Left is not IdentifierNameSyntax root || qualifiedName.Right is not IdentifierNameSyntax member)
        {
            return null;
        }

        var index = GetFileDeclarationIndex(owner);
        if (index.ImportsByName.TryGetValue(root.Value, out var binding) &&
            binding.Import.NamespaceImport?.Value == root.Value)
        {
            var targetFile = ResolveImportedFile(owner, binding.Import.ModuleSpecifier);
            return targetFile is null ? null : ResolveExportedDeclaration(targetFile, member.Value, []);
        }

        return ResolveNamespaceMemberDeclaration(owner, root.Value, member.Value);
    }

    private DeclaredType InferFunctionReturnType(FunctionDeclarationSyntax function, InferenceScope? parent = null)
    {
        if (function.ReturnType is not null)
        {
            var owner = SourceFileForNode(function) ?? parent?.SourceFile ?? CurrentFile(parent);
            return owner is not null && _sourceFile is not null && !IsSameSourceFile(owner, _sourceFile)
                ? ConvertExternalDeclarationType(function.ReturnType, owner)
                : new SyntaxDeclaredType(function.ReturnType);
        }

        if (function.Body is null)
        {
            return new KeywordDeclaredType("any");
        }

        if (_functionReturnCache.TryGetValue(function, out var cached))
        {
            return cached;
        }

        _functionReturnCache[function] = new KeywordDeclaredType("any");
        var scope = CreateFunctionScope(function, parent);
        var returnTypes = new List<DeclaredType>();
        CollectReturnTypes(function.Body.Statements, scope, returnTypes);
        var inferred = returnTypes.Count == 0 ? new KeywordDeclaredType("void") : CombineTypes(returnTypes);
        if ((function.Modifiers & SyntaxModifiers.Async) != 0)
        {
            inferred = WrapPromiseForAsync(inferred);
        }

        _functionReturnCache[function] = inferred;
        return inferred;
    }

    private InferenceScope CreateFunctionScope(FunctionDeclarationSyntax function, InferenceScope? parent)
    {
        var scope = new InferenceScope
        {
            Parent = parent,
            ClassDeclaration = parent?.ClassDeclaration,
            SourceFile = parent?.SourceFile ?? SourceFileForNode(function) ?? _sourceFile,
        };

        foreach (var parameter in function.Parameters)
        {
            if (parameter.Name is not IdentifierNameSyntax identifier)
            {
                continue;
            }

            var type = parameter.Type is not null
                ? new SyntaxDeclaredType(parameter.Type)
                : parameter.Initializer is not null
                    ? InferExpressionType(parameter.Initializer, scope)
                    : parameter.IsRest
                        ? new ArrayDeclaredType(new KeywordDeclaredType("any"))
                        : new KeywordDeclaredType("any");
            if (parameter.IsOptional && _strictNullChecks)
            {
                type = AddUndefinedToDeclaredType(type);
            }

            scope.Locals[identifier.Value] = type;
        }

        if (function.Body is not null)
        {
            var locals = new List<VariableDeclarationSyntax>();
            CollectLocalVariableDeclarations(function.Body.Statements, locals);
            foreach (var local in locals)
            {
                if (local.Name is IdentifierNameSyntax identifier)
                {
                    scope.Locals.TryAdd(identifier.Value, new KeywordDeclaredType("any"));
                }
            }

            foreach (var local in locals)
            {
                if (local.Name is IdentifierNameSyntax identifier)
                {
                    scope.Locals[identifier.Value] = InferVariableDeclarationType(local, scope);
                }
            }
        }

        return scope;
    }

    private static void CollectLocalVariableDeclarations(IReadOnlyList<StatementSyntax> statements, List<VariableDeclarationSyntax> locals)
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case VariableStatementSyntax variable:
                    locals.AddRange(variable.DeclarationList.Declarations);
                    break;
                case BlockSyntax block:
                    CollectLocalVariableDeclarations(block.Statements, locals);
                    break;
                case IfStatementSyntax ifStatement:
                    CollectLocalVariableDeclarations([ifStatement.ThenStatement], locals);
                    if (ifStatement.ElseStatement is not null)
                    {
                        CollectLocalVariableDeclarations([ifStatement.ElseStatement], locals);
                    }

                    break;
                case WhileStatementSyntax whileStatement:
                    CollectLocalVariableDeclarations([whileStatement.Statement], locals);
                    break;
                case DoStatementSyntax doStatement:
                    CollectLocalVariableDeclarations([doStatement.Statement], locals);
                    break;
                case ForStatementSyntax forStatement:
                    if (forStatement.InitializerDeclaration is not null)
                    {
                        locals.AddRange(forStatement.InitializerDeclaration.Declarations);
                    }

                    CollectLocalVariableDeclarations([forStatement.Statement], locals);
                    break;
                case ForInStatementSyntax forIn:
                    if (forIn.InitializerDeclaration is not null)
                    {
                        locals.AddRange(forIn.InitializerDeclaration.Declarations);
                    }

                    CollectLocalVariableDeclarations([forIn.Statement], locals);
                    break;
                case ForOfStatementSyntax forOf:
                    if (forOf.InitializerDeclaration is not null)
                    {
                        locals.AddRange(forOf.InitializerDeclaration.Declarations);
                    }

                    CollectLocalVariableDeclarations([forOf.Statement], locals);
                    break;
                case LabeledStatementSyntax labeled:
                    CollectLocalVariableDeclarations([labeled.Statement], locals);
                    break;
                case WithStatementSyntax withStatement:
                    CollectLocalVariableDeclarations([withStatement.Statement], locals);
                    break;
                case SwitchStatementSyntax switchStatement:
                    foreach (var clause in switchStatement.Clauses)
                    {
                        CollectLocalVariableDeclarations(clause.Statements, locals);
                    }

                    break;
                case TryStatementSyntax tryStatement:
                    CollectLocalVariableDeclarations(tryStatement.TryBlock.Statements, locals);
                    if (tryStatement.CatchClause is not null)
                    {
                        if (tryStatement.CatchClause.VariableDeclaration is not null)
                        {
                            locals.Add(tryStatement.CatchClause.VariableDeclaration);
                        }

                        CollectLocalVariableDeclarations(tryStatement.CatchClause.Block.Statements, locals);
                    }

                    if (tryStatement.FinallyBlock is not null)
                    {
                        CollectLocalVariableDeclarations(tryStatement.FinallyBlock.Statements, locals);
                    }

                    break;
            }
        }
    }

    private void CollectReturnTypes(IReadOnlyList<StatementSyntax> statements, InferenceScope scope, List<DeclaredType> returnTypes)
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case ReturnStatementSyntax returnStatement:
                    returnTypes.Add(returnStatement.Expression is null
                        ? new KeywordDeclaredType("void")
                        : InferExpressionType(returnStatement.Expression, scope));
                    break;
                case BlockSyntax block:
                    CollectReturnTypes(block.Statements, scope, returnTypes);
                    break;
                case IfStatementSyntax ifStatement:
                    CollectReturnTypes([ifStatement.ThenStatement], scope, returnTypes);
                    if (ifStatement.ElseStatement is not null)
                    {
                        CollectReturnTypes([ifStatement.ElseStatement], scope, returnTypes);
                    }

                    break;
                case WhileStatementSyntax whileStatement:
                    CollectReturnTypes([whileStatement.Statement], scope, returnTypes);
                    break;
                case DoStatementSyntax doStatement:
                    CollectReturnTypes([doStatement.Statement], scope, returnTypes);
                    break;
                case ForStatementSyntax forStatement:
                    CollectReturnTypes([forStatement.Statement], scope, returnTypes);
                    break;
                case ForInStatementSyntax forIn:
                    CollectReturnTypes([forIn.Statement], scope, returnTypes);
                    break;
                case ForOfStatementSyntax forOf:
                    CollectReturnTypes([forOf.Statement], scope, returnTypes);
                    break;
                case LabeledStatementSyntax labeled:
                    CollectReturnTypes([labeled.Statement], scope, returnTypes);
                    break;
                case WithStatementSyntax withStatement:
                    CollectReturnTypes([withStatement.Statement], scope, returnTypes);
                    break;
                case SwitchStatementSyntax switchStatement:
                    foreach (var clause in switchStatement.Clauses)
                    {
                        CollectReturnTypes(clause.Statements, scope, returnTypes);
                    }

                    break;
                case TryStatementSyntax tryStatement:
                    CollectReturnTypes(tryStatement.TryBlock.Statements, scope, returnTypes);
                    if (tryStatement.CatchClause is not null)
                    {
                        CollectReturnTypes(tryStatement.CatchClause.Block.Statements, scope, returnTypes);
                    }

                    if (tryStatement.FinallyBlock is not null)
                    {
                        CollectReturnTypes(tryStatement.FinallyBlock.Statements, scope, returnTypes);
                    }

                    break;
            }
        }
    }

    private DeclaredType InferExpressionType(ExpressionSyntax expression, InferenceScope? scope)
    {
        switch (expression)
        {
            case LiteralExpressionSyntax literal:
                return literal.Kind switch
                {
                    SyntaxKind.NumericLiteralExpression => new KeywordDeclaredType("number"),
                    SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral => new KeywordDeclaredType("string"),
                    SyntaxKind.TrueLiteralExpression or SyntaxKind.FalseLiteralExpression => new KeywordDeclaredType("boolean"),
                    SyntaxKind.BigIntLiteralExpression => new KeywordDeclaredType("bigint"),
                    SyntaxKind.NullLiteralExpression => new KeywordDeclaredType(_strictNullChecks ? "null" : "any"),
                    _ => new KeywordDeclaredType("any"),
                };
            case RegularExpressionLiteralSyntax:
                return new NamedDeclaredType("RegExp");
            case IdentifierExpressionSyntax identifier:
                if (identifier.Value == "undefined")
                {
                    return new KeywordDeclaredType("undefined");
                }

                if (scope?.TryGetLocal(identifier.Value, out var localType) == true)
                {
                    return localType;
                }

                return ResolveTopLevelType(identifier.Value, CurrentFile(scope), scope);
            case ObjectLiteralExpressionSyntax objectLiteral:
                return InferObjectLiteralType(objectLiteral, scope);
            case ArrayLiteralExpressionSyntax arrayLiteral:
                return InferArrayLiteralType(arrayLiteral, scope);
            case ParenthesizedExpressionSyntax parenthesized:
                return InferExpressionType(parenthesized.Expression, scope);
            case PrefixUnaryExpressionSyntax prefix:
                return prefix.OperatorToken switch
                {
                    SyntaxKind.AwaitKeyword => InferAwaitedExpressionType(prefix.Operand, scope),
                    SyntaxKind.TypeOfKeyword => new KeywordDeclaredType("string"),
                    SyntaxKind.VoidKeyword => new KeywordDeclaredType("undefined"),
                    SyntaxKind.DeleteKeyword or SyntaxKind.ExclamationToken => new KeywordDeclaredType("boolean"),
                    SyntaxKind.PlusToken => new KeywordDeclaredType("number"),
                    SyntaxKind.MinusToken or SyntaxKind.TildeToken or SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken =>
                        InferUnaryNumericResultType(InferExpressionType(prefix.Operand, scope)),
                    _ => new KeywordDeclaredType("any"),
                };
            case PostfixUnaryExpressionSyntax postfix:
                return InferUnaryNumericResultType(InferExpressionType(postfix.Operand, scope));
            case BinaryExpressionSyntax binary:
                return InferBinaryExpressionType(binary, scope);
            case ConditionalExpressionSyntax conditional:
                return CombineTypes(
                [
                    InferExpressionType(conditional.WhenTrue, scope),
                    InferExpressionType(conditional.WhenFalse, scope),
                ]);
            case CallExpressionSyntax call:
                return InferCallExpressionType(call, scope);
            case TaggedTemplateExpressionSyntax taggedTemplate:
                return InferTaggedTemplateType(taggedTemplate, scope);
            case NewExpressionSyntax newExpression:
                return InferNewExpressionType(newExpression, scope);
            case PropertyAccessExpressionSyntax access:
                if (access.Expression is ThisExpressionSyntax && scope?.ClassDeclaration is not null)
                {
                    if (TryGetClassMemberType(
                            scope.ClassDeclaration,
                            CurrentFile(scope),
                            access.Name.Value,
                            isStatic: false,
                            out var propertyType))
                    {
                        return propertyType;
                    }
                }

                var receiverType = InferExpressionType(access.Expression, scope);
                var receiverHadNullish = TryStripNullishDeclaredType(
                    receiverType,
                    out var nonNullReceiverType);
                if (receiverHadNullish)
                {
                    receiverType = nonNullReceiverType;
                }

                if (TryGetMemberType(receiverType, access.Name.Value, scope) is { } memberType)
                {
                    return receiverHadNullish && _strictNullChecks
                        ? CombineTypes(
                        [
                            memberType,
                            new KeywordDeclaredType("undefined"),
                        ])
                        : memberType;
                }

                return new KeywordDeclaredType("any");
            case ElementAccessExpressionSyntax elementAccess:
            {
                var elementReceiverType = InferExpressionType(elementAccess.Expression, scope);
                var elementReceiverHadNullish = TryStripNullishDeclaredType(
                    elementReceiverType,
                    out var elementNonNullReceiverType);
                if (elementReceiverHadNullish)
                {
                    elementReceiverType = elementNonNullReceiverType;
                }

                if (InferElementAccessType(
                        elementReceiverType,
                        elementAccess.ArgumentExpression,
                        scope) is { } elementMemberType)
                {
                    return elementReceiverHadNullish && _strictNullChecks
                        ? CombineTypes(
                        [
                            elementMemberType,
                            new KeywordDeclaredType("undefined"),
                        ])
                        : elementMemberType;
                }

                return new KeywordDeclaredType("any");
            }
            case AsExpressionSyntax asExpression:
                if (asExpression.Kind == SyntaxKind.SatisfiesExpression)
                {
                    return InferExpressionType(asExpression.Expression, scope);
                }

                if (string.Equals(
                        asExpression.Type.Source.ToString(asExpression.Type.Span).Trim(),
                        "const",
                        StringComparison.Ordinal))
                {
                    if (asExpression.Expression is ArrayLiteralExpressionSyntax constArray)
                    {
                        return InferConstArrayLiteralType(constArray, scope);
                    }

                    if (asExpression.Expression is ObjectLiteralExpressionSyntax constObject)
                    {
                        return InferObjectLiteralType(constObject, scope);
                    }
                }

                return new SyntaxDeclaredType(asExpression.Type);
            case TypeAssertionExpressionSyntax assertion:
                return new SyntaxDeclaredType(assertion.Type);
            case NonNullExpressionSyntax nonNull:
                return InferExpressionType(nonNull.Expression, scope);
            case TemplateExpressionSyntax:
                return new KeywordDeclaredType("string");
            case ArrowFunctionSyntax arrow:
                return new FunctionDeclaredType(
                    arrow.TypeParameters,
                    arrow.Parameters,
                    InferArrowReturnType(arrow, scope),
                    ParameterTypes: InferFunctionLikeParameterTypes(arrow.Parameters, scope, arrow));
            case FunctionExpressionSyntax functionExpression:
                return new FunctionDeclaredType(
                    functionExpression.Declaration.TypeParameters,
                    functionExpression.Declaration.Parameters,
                    InferFunctionReturnType(functionExpression.Declaration, scope),
                    ParameterTypes: InferFunctionLikeParameterTypes(
                        functionExpression.Declaration.Parameters,
                        scope,
                        functionExpression));
            default:
                return new KeywordDeclaredType("any");
        }
    }

    private IReadOnlyList<DeclaredType?> InferFunctionLikeParameterTypes(
        IReadOnlyList<ParameterSyntax> parameters,
        InferenceScope? parent,
        SyntaxNode owner)
    {
        var parameterScope = new InferenceScope
        {
            Parent = parent,
            ClassDeclaration = parent?.ClassDeclaration,
            SourceFile = SourceFileForNode(owner) ?? parent?.SourceFile ?? _sourceFile,
        };
        var types = new DeclaredType?[parameters.Count];
        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            DeclaredType? type = null;
            if (parameter.Type is not null)
            {
                parameterScope.Locals[parameter.Name.Value] = new SyntaxDeclaredType(parameter.Type);
                continue;
            }

            if (parameter.Initializer is not null)
            {
                type = InferExpressionType(parameter.Initializer, parameterScope);
            }
            else if (parameter.IsRest)
            {
                type = new ArrayDeclaredType(new KeywordDeclaredType("any"));
            }

            types[i] = type;
            parameterScope.Locals[parameter.Name.Value] = type ?? new KeywordDeclaredType("any");
        }

        return types;
    }

    private DeclaredType InferAwaitedExpressionType(ExpressionSyntax expression, InferenceScope? scope)
    {
        var operandType = InferExpressionType(expression, scope);
        while (true)
        {
            if (operandType is PromiseDeclaredType promise)
            {
                operandType = promise.ElementType;
                continue;
            }

            if (operandType is SyntaxDeclaredType { Syntax: TypeReferenceSyntax reference } &&
                reference.TypeName is IdentifierNameSyntax { Value: "Promise" } &&
                reference.TypeArguments.Count == 1)
            {
                operandType = new SyntaxDeclaredType(reference.TypeArguments[0]);
                continue;
            }

            return operandType;
        }
    }

    private DeclaredType InferArrowReturnType(ArrowFunctionSyntax arrow, InferenceScope? parent = null)
    {
        if (arrow.ReturnType is not null)
        {
            return new SyntaxDeclaredType(arrow.ReturnType);
        }

        var owner = SourceFileForNode(arrow) ?? parent?.SourceFile ?? _sourceFile;
        var scope = new InferenceScope
        {
            Parent = parent,
            SourceFile = owner,
        };
        foreach (var parameter in arrow.Parameters)
        {
            if (parameter.Name is IdentifierNameSyntax identifier)
            {
                var parameterType = parameter.Type is not null
                    ? owner is not null && TryConvertTypeReference(parameter.Type, owner) is { } converted
                        ? converted
                        : new SyntaxDeclaredType(parameter.Type)
                    : new KeywordDeclaredType("any");
                if (parameter.IsOptional && _strictNullChecks)
                {
                    parameterType = AddUndefinedToDeclaredType(parameterType);
                }

                scope.Locals[identifier.Value] = parameterType;
            }
        }

        if (arrow.Body is ExpressionSyntax expression)
        {
            var expressionType = InferExpressionType(expression, scope);
            return (arrow.Modifiers & SyntaxModifiers.Async) != 0
                ? WrapPromiseForAsync(expressionType)
                : expressionType;
        }

        if (arrow.Body is BlockSyntax block)
        {
            var returnTypes = new List<DeclaredType>();
            CollectReturnTypes(block.Statements, scope, returnTypes);
            var inferredBlockType = returnTypes.Count == 0 ? new KeywordDeclaredType("void") : CombineTypes(returnTypes);
            return (arrow.Modifiers & SyntaxModifiers.Async) != 0
                ? WrapPromiseForAsync(inferredBlockType)
                : inferredBlockType;
        }

        return new KeywordDeclaredType("any");
    }

    private DeclaredType WrapPromiseForAsync(DeclaredType type)
    {
        if (type is PromiseDeclaredType)
        {
            return type;
        }

        if (type is UnionDeclaredType union &&
            union.Types.Any(static member => member is PromiseDeclaredType))
        {
            var awaitedMembers = union.Types
                .Select(static member => member is PromiseDeclaredType promise ? promise.ElementType : member)
                .ToArray();
            type = awaitedMembers.Length == 1 ? awaitedMembers[0] : new UnionDeclaredType(awaitedMembers);
        }

        return new PromiseDeclaredType(type);
    }

    private ObjectDeclaredType InferObjectLiteralType(
        ObjectLiteralExpressionSyntax literal,
        InferenceScope? scope,
        ObjectBindingPatternSyntax? bindingPattern = null)
    {
        var properties = new List<DeclaredProperty>();
        Dictionary<string, List<DeclaredType>>? dynamicIndexValues = null;
        Dictionary<string, NameSyntax>? bindingNamesByProperty = null;
        if (bindingPattern is not null)
        {
            bindingNamesByProperty = new Dictionary<string, NameSyntax>(StringComparer.Ordinal);
            foreach (var bindingElement in bindingPattern.Elements)
            {
                if (bindingElement.IsRest)
                {
                    continue;
                }

                bindingNamesByProperty[GetBindingElementPropertyName(bindingElement, scope)] = bindingElement.Name;
            }
        }

        foreach (var element in literal.Properties)
        {
            switch (element)
            {
                case PropertyAssignmentSyntax property:
                    if (property.Name is ComputedPropertyNameSyntax computedPropertyName &&
                        TryResolveStaticComputedPropertyName(computedPropertyName, scope, out var staticPropertyName))
                    {
                        properties.Add(new DeclaredProperty(
                            staticPropertyName,
                            Optional: false,
                            bindingNamesByProperty is not null &&
                            bindingNamesByProperty.TryGetValue(staticPropertyName, out var staticBindingName)
                                ? InferExpressionTypeForBindingPattern(property.Initializer, staticBindingName, scope)
                                : InferExpressionType(property.Initializer, scope)));
                        break;
                    }

                    if (property.Name is ComputedPropertyNameSyntax dynamicPropertyName &&
                        !IsSerializableComputedPropertyName(dynamicPropertyName.Expression, scope))
                    {
                        RecordDynamicComputedIndexValue(
                            ref dynamicIndexValues,
                            dynamicPropertyName,
                            InferExpressionType(property.Initializer, scope),
                            scope);
                        break;
                    }

                    var propertyName = property.Name.Source.ToString(property.Name.Span);
                    properties.Add(new DeclaredProperty(
                        propertyName,
                        Optional: false,
                        bindingNamesByProperty is not null &&
                        bindingNamesByProperty.TryGetValue(propertyName, out var propertyBindingName)
                            ? InferExpressionTypeForBindingPattern(property.Initializer, propertyBindingName, scope)
                            : InferExpressionType(property.Initializer, scope),
                        property.Name));
                    break;
                case ShorthandPropertyAssignmentSyntax shorthand:
                    properties.Add(new DeclaredProperty(
                        shorthand.Name.Value,
                        Optional: false,
                        scope?.TryGetLocal(shorthand.Name.Value, out var localType) == true
                            ? localType
                            : ResolveTopLevelType(shorthand.Name.Value, CurrentFile(scope), scope),
                        shorthand.Name));
                    break;
                case MethodDeclarationSyntax method:
                    if (method.Name is ComputedPropertyNameSyntax computedMethodName &&
                        TryResolveStaticComputedPropertyName(computedMethodName, scope, out var staticMethodName))
                    {
                        UpsertObjectLiteralProperty(
                            properties,
                            new DeclaredProperty(
                                staticMethodName,
                                method.IsOptional,
                                CreateObjectLiteralMethodType(method, scope),
                                IsMethod: true));
                        break;
                    }

                    if (method.Name is ComputedPropertyNameSyntax dynamicMethodName &&
                        !IsSerializableComputedPropertyName(dynamicMethodName.Expression, scope))
                    {
                        RecordDynamicComputedIndexValue(
                            ref dynamicIndexValues,
                            dynamicMethodName,
                            CreateObjectLiteralMethodType(method, scope),
                            scope);
                        break;
                    }

                    UpsertObjectLiteralProperty(
                        properties,
                        new DeclaredProperty(
                            method.Name.Source.ToString(method.Name.Span),
                            method.IsOptional,
                            CreateObjectLiteralMethodType(method, scope),
                            method.Name,
                            IsMethod: true));
                    break;
                case GetAccessorDeclarationSyntax getter:
                {
                    var getterType = getter.ReturnType is not null
                        ? new SyntaxDeclaredType(getter.ReturnType)
                        : getter.Body is not null
                            ? InferAccessorReturnType(
                                getter.Body,
                                scope ?? new InferenceScope { SourceFile = SourceFileForNode(getter) ?? _sourceFile })
                            : new KeywordDeclaredType("any");
                    if (getter.Name is ComputedPropertyNameSyntax computedGetterName &&
                        !TryResolveStaticComputedPropertyName(computedGetterName, scope, out _) &&
                        !IsSerializableComputedPropertyName(computedGetterName.Expression, scope))
                    {
                        RecordDynamicComputedIndexValue(
                            ref dynamicIndexValues,
                            computedGetterName,
                            getterType,
                            scope);
                        break;
                    }

                    var (getterName, getterNameNode) = GetObjectLiteralMemberName(getter.Name, scope);
                    UpsertObjectLiteralAccessor(
                        properties,
                        getterName,
                        getterNameNode,
                        getterType,
                        isGetter: true,
                        optional: false);
                    break;
                }
                case SetAccessorDeclarationSyntax setter:
                {
                    var setterType = CreateObjectLiteralSetterType(setter, scope);
                    if (setter.Name is ComputedPropertyNameSyntax computedSetterName &&
                        !TryResolveStaticComputedPropertyName(computedSetterName, scope, out _) &&
                        !IsSerializableComputedPropertyName(computedSetterName.Expression, scope))
                    {
                        RecordDynamicComputedIndexValue(
                            ref dynamicIndexValues,
                            computedSetterName,
                            setterType,
                            scope);
                        break;
                    }

                    var (setterName, setterNameNode) = GetObjectLiteralMemberName(setter.Name, scope);
                    UpsertObjectLiteralAccessor(
                        properties,
                        setterName,
                        setterNameNode,
                        setterType,
                        isGetter: false,
                        optional: setter.Parameters.Count > 0 && setter.Parameters[0].IsOptional);
                    break;
                }
                case SpreadAssignmentSyntax spread:
                    if (TryExpandObjectSpreadType(spread.Expression, scope) is { } spreadType)
                    {
                        foreach (var property in spreadType.Properties)
                        {
                            properties.RemoveAll(existing => existing.Name == property.Name);
                            properties.Add(property);
                        }
                    }

                    break;
            }
        }

        if (dynamicIndexValues is not null)
        {
            var indexProperties = new List<DeclaredProperty>();
            var allDynamicValues = dynamicIndexValues.Values.SelectMany(static values => values).ToArray();
            foreach (var pair in dynamicIndexValues.OrderBy(static pair => pair.Key == "number" ? 1 : 0))
            {
                var valueTypes = new List<DeclaredType>(pair.Value);
                if (pair.Key == "string")
                {
                    valueTypes.AddRange(allDynamicValues);
                    valueTypes.AddRange(properties.Select(static property => property.Type));
                }
                else
                {
                    valueTypes.AddRange(properties
                        .Where(static property => IsNumericDeclaredPropertyName(property.Name))
                        .Select(static property => property.Type));
                }

                var indexValueType = CombineTypes(valueTypes);
                var indexName = pair.Key == "number" ? "[x: number]" : "[x: string]";
                indexProperties.Add(new DeclaredProperty(indexName, Optional: false, indexValueType));
            }

            properties.InsertRange(0, indexProperties);
        }

        return new ObjectDeclaredType(properties);
    }

    private void RecordDynamicComputedIndexValue(
        ref Dictionary<string, List<DeclaredType>>? dynamicIndexValues,
        ComputedPropertyNameSyntax computed,
        DeclaredType valueType,
        InferenceScope? scope)
    {
        var keyType = InferExpressionType(computed.Expression, scope);
        var kind = IsNumericComputedIndexType(keyType) ? "number" : "string";
        dynamicIndexValues ??= new Dictionary<string, List<DeclaredType>>(StringComparer.Ordinal);
        if (!dynamicIndexValues.TryGetValue(kind, out var values))
        {
            values = [];
            dynamicIndexValues[kind] = values;
        }

        values.Add(valueType);
    }

    private bool IsSerializableComputedPropertyName(
        ExpressionSyntax expression,
        InferenceScope? scope)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression switch
        {
            LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression } => true,
            PrefixUnaryExpressionSyntax
            {
                OperatorToken: SyntaxKind.MinusToken,
                Operand: LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression },
            } => true,
            IdentifierExpressionSyntax identifier =>
                CurrentFile(scope) is { } file && ResolveNameDeclaration(file, identifier.Value) is not null,
            PropertyAccessExpressionSyntax { IsOptional: false } access =>
                IsSerializableComputedPropertyName(access.Expression, scope),
            _ => false,
        };
    }

    private static bool IsNumericComputedIndexType(DeclaredType type) => type switch
    {
        _ when IsNumberType(type) => true,
        UnionDeclaredType union when union.Types.Count > 0 && union.Types.All(IsNumberType) => true,
        SyntaxDeclaredType { Syntax: ParenthesizedTypeSyntax parenthesized } =>
            IsNumericComputedIndexType(new SyntaxDeclaredType(parenthesized.Type, MapSource: false)),
        _ => false,
    };

    private static bool IsNumericDeclaredPropertyName(string name)
    {
        if (string.IsNullOrEmpty(name) || name[0] is '[' or '\'' or '"' or '`')
        {
            return false;
        }

        return double.TryParse(name, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    }

    private (string Name, NameSyntax? NameNode) GetObjectLiteralMemberName(
        NameSyntax name,
        InferenceScope? scope)
    {
        if (name is ComputedPropertyNameSyntax computed &&
            TryResolveStaticComputedPropertyName(computed, scope, out var staticName))
        {
            return (staticName, null);
        }

        return (name.Source.ToString(name.Span), name);
    }

    private FunctionDeclaredType CreateObjectLiteralMethodType(
        MethodDeclarationSyntax method,
        InferenceScope? scope)
    {
        var methodScope = scope ?? new InferenceScope
        {
            SourceFile = SourceFileForNode(method) ?? _sourceFile,
        };
        var returnType = method.ReturnType is not null
            ? new SyntaxDeclaredType(method.ReturnType)
            : method.Body is not null
                ? InferMethodReturnType(method, methodScope)
                : new KeywordDeclaredType("any");
        return new FunctionDeclaredType(method.TypeParameters, method.Parameters, returnType);
    }

    private DeclaredType CreateObjectLiteralSetterType(
        SetAccessorDeclarationSyntax setter,
        InferenceScope? scope)
    {
        if (setter.Parameters.Count == 0)
        {
            return new KeywordDeclaredType("any");
        }

        var parameter = setter.Parameters[0];
        if (parameter.Type is not null)
        {
            return new SyntaxDeclaredType(parameter.Type);
        }

        return parameter.Initializer is not null
            ? InferExpressionType(parameter.Initializer, scope)
            : new KeywordDeclaredType("any");
    }

    private static void UpsertObjectLiteralProperty(
        List<DeclaredProperty> properties,
        DeclaredProperty member)
    {
        for (var i = 0; i < properties.Count; i++)
        {
            if (properties[i].Name == member.Name)
            {
                properties[i] = member;
                return;
            }
        }

        properties.Add(member);
    }

    private static void UpsertObjectLiteralAccessor(
        List<DeclaredProperty> properties,
        string name,
        NameSyntax? nameNode,
        DeclaredType type,
        bool isGetter,
        bool optional)
    {
        for (var i = properties.Count - 1; i >= 0; i--)
        {
            var existing = properties[i];
            if (existing.Name != name)
            {
                continue;
            }

            if (existing.IsMethod)
            {
                properties[i] = new DeclaredProperty(
                    name,
                    optional,
                    type,
                    nameNode,
                    IsReadonly: isGetter);
                return;
            }

            if (isGetter)
            {
                properties[i] = existing with
                {
                    Optional = existing.Optional || optional,
                    Type = type,
                    IsReadonly = true,
                    NameNode = existing.NameNode ?? nameNode,
                };
                return;
            }

            if (existing.IsReadonly)
            {
                properties[i] = existing with
                {
                    Optional = existing.Optional || optional,
                    IsReadonly = false,
                };
                return;
            }

            properties[i] = existing with
            {
                Optional = existing.Optional || optional,
                Type = type,
                NameNode = existing.NameNode ?? nameNode,
            };
            return;
        }

        properties.Add(new DeclaredProperty(
            name,
            optional,
            type,
            nameNode,
            IsReadonly: isGetter));
    }

    private bool TryResolveStaticComputedPropertyName(
        ComputedPropertyNameSyntax computed,
        InferenceScope? scope,
        out string propertyName)
    {
        propertyName = string.Empty;
        if (computed.Expression is LiteralExpressionSyntax
            {
                Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
            } stringLiteral)
        {
            propertyName = FormatStringPropertyName(stringLiteral.CookedValue);
            return true;
        }

        if (computed.Expression is not IdentifierExpressionSyntax identifier ||
            scope?.TryGetLocal(identifier.Value, out _) == true)
        {
            return false;
        }

        var resolved = ResolveNameDeclaration(CurrentFile(scope), identifier.Value);
        if (resolved?.Declaration.Statement is not VariableStatementSyntax
            {
                DeclarationList.DeclarationKind: SyntaxKind.ConstKeyword,
            } ||
            resolved.Declaration.VariableDeclaration is not
            {
                Type: null,
                Initializer: LiteralExpressionSyntax initializer,
            })
        {
            return false;
        }

        switch (initializer.Kind)
        {
            case SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral:
                propertyName = FormatStringPropertyName(initializer.CookedValue);
                return true;
            case SyntaxKind.NumericLiteralExpression:
                propertyName = initializer.Text;
                return true;
            default:
                return false;
        }
    }

    private static string FormatStringPropertyName(string value) =>
        IsSimpleDeclaredPropertyName(value) ? value : JsStringCodec.Quote(value);

    private ObjectDeclaredType? TryExpandObjectSpreadType(ExpressionSyntax expression, InferenceScope? scope)
    {
        var type = InferExpressionType(expression, scope);
        return ExpandObjectType(type, scope, depth: 0);
    }

    private ObjectDeclaredType? ExpandObjectType(DeclaredType type, InferenceScope? scope, int depth)
    {
        if (depth > 8)
        {
            return null;
        }

        switch (type)
        {
            case ObjectDeclaredType objectType:
                return objectType;
            case NamedDeclaredType { TypeAlias: { Type: { } aliasType }, SourceFile: { } aliasFile }:
                return ExpandObjectSyntaxType(aliasType, aliasFile, scope, depth + 1);
            case NamedDeclaredType { Interface: { } interfaceDeclaration, SourceFile: { } interfaceFile }:
                return (ObjectDeclaredType)ConvertObjectMembersToDeclaredType(interfaceDeclaration.Members, interfaceFile);
            case SyntaxDeclaredType syntax:
                var owner = SourceFileForNode(syntax.Syntax) ?? CurrentFile(scope) ?? _sourceFile;
                return owner is null
                    ? null
                    : ExpandObjectSyntaxType(syntax.Syntax, owner, scope, depth + 1);
            default:
                return null;
        }
    }

    private ObjectDeclaredType? ExpandObjectSyntaxType(
        TypeSyntax syntax,
        SourceFileSyntax owner,
        InferenceScope? scope,
        int depth)
    {
        if (depth > 8)
        {
            return null;
        }

        switch (syntax)
        {
            case ParenthesizedTypeSyntax parenthesized:
                return ExpandObjectSyntaxType(parenthesized.Type, owner, scope, depth + 1);
            case ObjectTypeSyntax objectType:
                return (ObjectDeclaredType)ConvertObjectMembersToDeclaredType(objectType.Members, owner);
            case TypeReferenceSyntax { TypeArguments.Count: 0 } reference:
                var resolved = reference.TypeName switch
                {
                    IdentifierNameSyntax identifier => ResolveNameDeclaration(owner, identifier.Value),
                    QualifiedNameSyntax qualified => TryResolveQualifiedTypeDeclaration(owner, qualified),
                    _ => null,
                };
                if (resolved is null)
                {
                    return null;
                }

                return resolved.Declaration.Statement switch
                {
                    TypeAliasDeclarationSyntax alias => ExpandObjectSyntaxType(alias.Type, resolved.File, scope, depth + 1),
                    InterfaceDeclarationSyntax interfaceDeclaration =>
                        (ObjectDeclaredType)ConvertObjectMembersToDeclaredType(interfaceDeclaration.Members, resolved.File),
                    _ => null,
                };
            default:
                return null;
        }
    }

    private ArrayDeclaredType InferArrayLiteralType(ArrayLiteralExpressionSyntax literal, InferenceScope? scope)
    {
        var elementTypes = new List<DeclaredType>();
        foreach (var element in literal.Elements)
        {
            if (element is OmittedExpressionSyntax)
            {
                if (_strictNullChecks)
                {
                    elementTypes.Add(new KeywordDeclaredType("undefined"));
                }

                continue;
            }

            if (element is SpreadElementSyntax spread)
            {
                elementTypes.AddRange(ExpandSpreadElementTypes(
                    InferExpressionType(spread.Expression, scope),
                    scope,
                    new HashSet<DeclaredType>(ReferenceEqualityComparer.Instance),
                    depth: 0));

                continue;
            }

            elementTypes.Add(InferExpressionType(element, scope));
        }

        if (elementTypes.Count == 0)
        {
            return new ArrayDeclaredType(new KeywordDeclaredType(_strictNullChecks ? "never" : "any"));
        }

        return new ArrayDeclaredType(CombineTypes(elementTypes));
    }

    private IReadOnlyList<DeclaredType> ExpandSpreadElementTypes(
        DeclaredType type,
        InferenceScope? scope,
        HashSet<DeclaredType> visited,
        int depth)
    {
        if (depth > 24 || !visited.Add(type))
        {
            return [new KeywordDeclaredType("any")];
        }

        switch (type)
        {
            case ArrayDeclaredType array:
                return [array.ElementType];
            case TupleDeclaredType tuple:
                return tuple.Types;
            case NamedDeclaredType { TypeAlias: { } alias }:
                return ExpandSpreadElementTypes(
                    new SyntaxDeclaredType(alias.Type, MapSource: false),
                    scope,
                    visited,
                    depth + 1);
            case SyntaxDeclaredType { Syntax: ParenthesizedTypeSyntax parenthesized } syntax:
                return ExpandSpreadElementTypes(
                    new SyntaxDeclaredType(parenthesized.Type, syntax.MapSource, syntax.Renames),
                    scope,
                    visited,
                    depth + 1);
            case SyntaxDeclaredType
            {
                Syntax: TypeOperatorSyntax { OperatorToken: SyntaxKind.ReadonlyKeyword, Type: var operand },
            } syntax:
                return ExpandSpreadElementTypes(
                    new SyntaxDeclaredType(operand, syntax.MapSource, syntax.Renames),
                    scope,
                    visited,
                    depth + 1);
            case SyntaxDeclaredType { Syntax: ArrayTypeSyntax array } syntax:
                return [new SyntaxDeclaredType(array.ElementType, syntax.MapSource, syntax.Renames)];
            case SyntaxDeclaredType { Syntax: TupleTypeSyntax tuple } syntax:
                return ExpandTupleSyntaxElementTypes(tuple, syntax, scope, visited, depth + 1);
            case SyntaxDeclaredType { Syntax: TypeReferenceSyntax reference } syntax:
            {
                var owner = SourceFileForNode(syntax.Syntax) ?? CurrentFile(scope);
                if (owner is not null && reference.TypeName is IdentifierNameSyntax identifier)
                {
                    var resolved = ResolveNameDeclaration(owner, identifier.Value);
                    if (resolved is not null)
                    {
                        var resolvedType = CreateResolvedDeclaredType(resolved, reference.TypeArguments);
                        if (resolvedType is not SyntaxDeclaredType same)
                        {
                            return ExpandSpreadElementTypes(resolvedType, scope, visited, depth + 1);
                        }
                    }
                }

                break;
            }
        }

        return [new KeywordDeclaredType("any")];
    }

    private IReadOnlyList<DeclaredType> ExpandTupleSyntaxElementTypes(
        TupleTypeSyntax tuple,
        SyntaxDeclaredType ownerSyntax,
        InferenceScope? scope,
        HashSet<DeclaredType> visited,
        int depth)
    {
        var elements = new List<DeclaredType>(tuple.Elements.Count);
        foreach (var rawElement in tuple.Elements)
        {
            var element = rawElement;
            var isRest = false;
            var isOptional = false;
            if (element is NamedTupleMemberSyntax named)
            {
                isRest = named.IsRest;
                isOptional = named.IsOptional;
                element = named.Type;
            }

            if (element is RestTypeSyntax rest)
            {
                isRest = true;
                element = rest.Type;
            }

            if (element is OptionalTypeSyntax optional)
            {
                isOptional = true;
                element = optional.Type;
            }

            if (isRest)
            {
                var restMemberType = new SyntaxDeclaredType(element, ownerSyntax.MapSource, ownerSyntax.Renames);
                elements.AddRange(ExpandSpreadElementTypes(restMemberType, scope, visited, depth + 1));
                continue;
            }

            DeclaredType elementType = new SyntaxDeclaredType(
                element,
                ownerSyntax.MapSource,
                ownerSyntax.Renames);
            if (isOptional && _strictNullChecks)
            {
                elementType = CombineTypes(
                [
                    elementType,
                    new KeywordDeclaredType("undefined"),
                ]);
            }

            elements.Add(elementType);
        }

        return elements;
    }

    private DeclaredType InferConstArrayLiteralType(ArrayLiteralExpressionSyntax literal, InferenceScope? scope)
    {
        var types = new List<DeclaredType>();
        foreach (var element in literal.Elements)
        {
            if (element is OmittedExpressionSyntax)
            {
                types.Add(new KeywordDeclaredType("undefined"));
                continue;
            }

            if (element is SpreadElementSyntax spread)
            {
                types.Add(InferExpressionType(spread.Expression, scope) is ArrayDeclaredType array
                    ? array.ElementType
                    : new KeywordDeclaredType("any"));
                continue;
            }

            if (element is LiteralExpressionSyntax literalElement &&
                literalElement.Kind is SyntaxKind.NumericLiteralExpression or
                    SyntaxKind.StringLiteralExpression or
                    SyntaxKind.NoSubstitutionTemplateLiteral or
                    SyntaxKind.TrueLiteralExpression or
                    SyntaxKind.FalseLiteralExpression or
                    SyntaxKind.BigIntLiteralExpression or
                    SyntaxKind.NullLiteralExpression)
            {
                types.Add(new SyntaxDeclaredType(
                    new LiteralTypeSyntax(literalElement.Source, literalElement.Span, literalElement),
                    MapSource: false));
                continue;
            }

            types.Add(InferExpressionType(element, scope));
        }

        return new TupleDeclaredType(types);
    }

    private DeclaredType InferArrayBindingLiteralType(ArrayLiteralExpressionSyntax literal, InferenceScope? scope)
    {
        var types = new List<DeclaredType>();
        foreach (var element in literal.Elements)
        {
            if (element is OmittedExpressionSyntax)
            {
                types.Add(new KeywordDeclaredType("undefined"));
                continue;
            }

            if (element is SpreadElementSyntax)
            {
                return InferArrayLiteralType(literal, scope);
            }

            types.Add(InferExpressionType(element, scope));
        }

        return new TupleDeclaredType(types);
    }

    private DeclaredType InferBinaryExpressionType(BinaryExpressionSyntax binary, InferenceScope? scope)
    {
        switch (binary.OperatorToken)
        {
            case SyntaxKind.CommaToken:
                return InferExpressionType(binary.Right, scope);
            case SyntaxKind.PlusToken:
            {
                var left = InferExpressionType(binary.Left, scope);
                var right = InferExpressionType(binary.Right, scope);
                var leftKind = ClassifyPlusOperand(binary.Left, left, scope);
                var rightKind = ClassifyPlusOperand(binary.Right, right, scope);
                if (leftKind == "number" && rightKind == "number")
                {
                    return new KeywordDeclaredType("number");
                }

                if (leftKind == "bigint" && rightKind == "bigint")
                {
                    return new KeywordDeclaredType("bigint");
                }

                if (leftKind == "string" || rightKind == "string")
                {
                    return new KeywordDeclaredType("string");
                }

                return new KeywordDeclaredType("any");
            }
            case SyntaxKind.MinusToken or SyntaxKind.AsteriskToken or SyntaxKind.SlashToken or SyntaxKind.PercentToken or
                SyntaxKind.AsteriskAsteriskToken or SyntaxKind.AmpersandToken or SyntaxKind.BarToken or SyntaxKind.CaretToken or
                SyntaxKind.LessThanLessThanToken or SyntaxKind.GreaterThanGreaterThanToken or SyntaxKind.GreaterThanGreaterThanGreaterThanToken:
                return IsBigIntType(InferExpressionType(binary.Left, scope)) &&
                       IsBigIntType(InferExpressionType(binary.Right, scope))
                    ? new KeywordDeclaredType("bigint")
                    : new KeywordDeclaredType("number");
            case SyntaxKind.EqualsEqualsToken or SyntaxKind.ExclamationEqualsToken or SyntaxKind.EqualsEqualsEqualsToken or
                SyntaxKind.ExclamationEqualsEqualsToken or SyntaxKind.LessThanToken or SyntaxKind.LessThanEqualsToken or
                SyntaxKind.GreaterThanToken or SyntaxKind.GreaterThanEqualsToken or SyntaxKind.InKeyword or SyntaxKind.InstanceOfKeyword:
                return new KeywordDeclaredType("boolean");
            case SyntaxKind.AmpersandAmpersandToken or SyntaxKind.BarBarToken or SyntaxKind.QuestionQuestionToken:
            {
                var left = InferExpressionType(binary.Left, scope);
                var right = InferExpressionType(binary.Right, scope);
                if (binary.OperatorToken == SyntaxKind.QuestionQuestionToken &&
                    _strictNullChecks &&
                    TryStripNullishDeclaredType(left, out var nonNullLeft))
                {
                    return CombineTypes([nonNullLeft, right]);
                }

                return CombineTypes([left, right]);
            }
            default:
                return new KeywordDeclaredType("any");
        }
    }

    private static bool IsStringType(DeclaredType type) => type switch
    {
        KeywordDeclaredType { Keyword: "string" } => true,
        SyntaxDeclaredType { Syntax: KeywordTypeSyntax { Kind: SyntaxKind.StringType } } => true,
        _ => false,
    };

    private static bool IsNumberType(DeclaredType type) => type switch
    {
        KeywordDeclaredType { Keyword: "number" } => true,
        SyntaxDeclaredType { Syntax: KeywordTypeSyntax { Kind: SyntaxKind.NumberType } } => true,
        _ => false,
    };

    private static bool IsBigIntType(DeclaredType type) => type switch
    {
        KeywordDeclaredType { Keyword: "bigint" } => true,
        SyntaxDeclaredType { Syntax: KeywordTypeSyntax { Kind: SyntaxKind.BigIntType } } => true,
        _ => false,
    };

    private string? ClassifyPlusOperand(ExpressionSyntax expression, DeclaredType inferredType, InferenceScope? scope)
    {
        if (IsStringType(inferredType))
        {
            return "string";
        }

        if (IsNumberType(inferredType))
        {
            return "number";
        }

        if (IsBigIntType(inferredType))
        {
            return "bigint";
        }

        return TryGetEnumPlusOperandKind(expression, inferredType, scope);
    }

    private string? TryGetEnumPlusOperandKind(
        ExpressionSyntax expression,
        DeclaredType inferredType,
        InferenceScope? scope)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is IdentifierExpressionSyntax)
        {
            return TryGetEnumKindFromDeclaredType(inferredType, scope, out var declaredKind)
                ? declaredKind
                : null;
        }

        string? enumName = null;
        string? memberName = null;
        if (expression is PropertyAccessExpressionSyntax
            {
                Expression: IdentifierExpressionSyntax accessEnum,
                Name: IdentifierNameSyntax memberNameSyntax,
            })
        {
            enumName = accessEnum.Value;
            memberName = memberNameSyntax.Value;
        }
        else if (expression is ElementAccessExpressionSyntax
        {
            Expression: IdentifierExpressionSyntax elementEnum,
            ArgumentExpression: LiteralExpressionSyntax
            {
                Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
            } literal,
        })
        {
            enumName = elementEnum.Value;
            memberName = literal.CookedValue;
        }

        if (enumName is null ||
            memberName is null ||
            ResolveEnumDeclaration(enumName, CurrentFile(scope), scope) is not { } declaration)
        {
            return null;
        }

        var member = declaration.Members.FirstOrDefault(candidate =>
            candidate.Name is IdentifierNameSyntax && candidate.Name.Value == memberName);
        if (member?.Initializer is TemplateExpressionSyntax ||
            member?.Initializer is LiteralExpressionSyntax
            {
                Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
            })
        {
            return "string";
        }

        if (member?.Initializer is LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression } ||
            member?.Initializer is null && declaration.Members.All(static candidate =>
                candidate.Initializer is null or LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression }))
        {
            return "number";
        }

        return declaration.Members.Any(static candidate =>
            candidate.Initializer is TemplateExpressionSyntax ||
            candidate.Initializer is LiteralExpressionSyntax
            {
                Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
            })
            ? "string"
            : "number";
    }

    private bool TryGetEnumKindFromDeclaredType(
        DeclaredType type,
        InferenceScope? scope,
        out string kind)
    {
        switch (type)
        {
            case SyntaxDeclaredType { Syntax: ParenthesizedTypeSyntax parenthesized } syntax:
                return TryGetEnumKindFromDeclaredType(
                    new SyntaxDeclaredType(parenthesized.Type, syntax.MapSource, syntax.Renames),
                    scope,
                    out kind);
            case SyntaxDeclaredType
            {
                Syntax: TypeReferenceSyntax { TypeName: IdentifierNameSyntax identifier },
            }:
                return TryGetEnumKindFromDeclaration(
                    ResolveEnumDeclaration(identifier.Value, CurrentFile(scope), scope),
                    out kind);
            case NamedDeclaredType named:
                return TryGetEnumKindFromDeclaration(
                    ResolveEnumDeclaration(named.Name, named.SourceFile ?? CurrentFile(scope), scope),
                    out kind);
            default:
                kind = string.Empty;
                return false;
        }
    }

    private static bool TryGetEnumKindFromDeclaration(EnumDeclarationSyntax? declaration, out string kind)
    {
        if (declaration is null)
        {
            kind = string.Empty;
            return false;
        }

        kind = declaration.Members.Any(static member =>
            member.Initializer is TemplateExpressionSyntax ||
            member.Initializer is LiteralExpressionSyntax
            {
                Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
            })
            ? "string"
            : "number";
        return true;
    }

    private EnumDeclarationSyntax? ResolveEnumDeclaration(
        string name,
        SourceFileSyntax? sourceFile,
        InferenceScope? scope)
    {
        var file = sourceFile ?? CurrentFile(scope);
        var resolved = file is null ? null : ResolveNameDeclaration(file, name);
        return resolved?.Declaration.Statement as EnumDeclarationSyntax;
    }

    private static string? TryGetElementAccessPropertyName(ExpressionSyntax expression)
    {
        expression = expression is ParenthesizedExpressionSyntax parenthesized
            ? parenthesized.Expression
            : expression;
        return expression switch
        {
            LiteralExpressionSyntax { Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral } literal =>
                literal.CookedValue,
            LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression } literal => literal.Text,
            _ => null,
        };
    }

    private DeclaredType? InferElementAccessType(
        DeclaredType receiverType,
        ExpressionSyntax keyExpression,
        InferenceScope? scope)
    {
        var keyType = InferExpressionType(keyExpression, scope);
        var propertyName = TryGetElementAccessPropertyName(keyExpression);
        int? literalIndex = propertyName is not null &&
            int.TryParse(propertyName, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedIndex)
                ? parsedIndex
                : null;

        switch (receiverType)
        {
            case UnionDeclaredType unionReceiver:
            {
                var results = new List<DeclaredType>(unionReceiver.Types.Count);
                foreach (var member in unionReceiver.Types)
                {
                    var memberResult = InferElementAccessType(member, keyExpression, scope);
                    if (memberResult is null)
                    {
                        return null;
                    }

                    if (memberResult is KeywordDeclaredType { Keyword: "any" })
                    {
                        return memberResult;
                    }

                    if (!IsNullishDeclaredType(memberResult))
                    {
                        results.Add(memberResult);
                    }
                }

                return results.Count == 0 ? null : CombineTypes(results);
            }
            case SyntaxDeclaredType { Syntax: UnionTypeSyntax unionSyntax } unionType:
            {
                var results = new List<DeclaredType>(unionSyntax.Types.Count);
                foreach (var memberSyntax in unionSyntax.Types)
                {
                    var memberType = new SyntaxDeclaredType(memberSyntax, unionType.MapSource, unionType.Renames);
                    if (IsNullishDeclaredType(memberType))
                    {
                        continue;
                    }

                    var memberResult = InferElementAccessType(memberType, keyExpression, scope);
                    if (memberResult is null)
                    {
                        return null;
                    }

                    if (memberResult is KeywordDeclaredType { Keyword: "any" })
                    {
                        return memberResult;
                    }

                    results.Add(memberResult);
                }

                return results.Count == 0 ? null : CombineTypes(results);
            }
            case ArrayDeclaredType array:
                return array.ElementType;
            case TupleDeclaredType tuple:
                if (literalIndex is { } tupleIndex)
                {
                    return tupleIndex >= 0 && tupleIndex < tuple.Types.Count
                        ? tuple.Types[tupleIndex]
                        : new KeywordDeclaredType("undefined");
                }

                return IsNumericIndexExpressionType(keyType)
                    ? CombineTypes(tuple.Types)
                    : TryGetReceiverIndexSignatureType(receiverType, keyType, propertyName, scope);
            case SyntaxDeclaredType { Syntax: ParenthesizedTypeSyntax parenthesized } syntax:
                return InferElementAccessType(
                    new SyntaxDeclaredType(parenthesized.Type, syntax.MapSource, syntax.Renames),
                    keyExpression,
                    scope);
            case SyntaxDeclaredType
            {
                Syntax: TypeOperatorSyntax { OperatorToken: SyntaxKind.ReadonlyKeyword, Type: var operand },
            } syntax:
                return InferElementAccessType(
                    new SyntaxDeclaredType(operand, syntax.MapSource, syntax.Renames),
                    keyExpression,
                    scope);
            case SyntaxDeclaredType { Syntax: ArrayTypeSyntax array } syntax:
                return new SyntaxDeclaredType(array.ElementType, syntax.MapSource, syntax.Renames);
            case SyntaxDeclaredType { Syntax: TupleTypeSyntax tuple } syntax:
            {
                var elements = ExpandTupleSyntaxElementTypes(
                    tuple,
                    syntax,
                    scope,
                    new HashSet<DeclaredType>(ReferenceEqualityComparer.Instance),
                    depth: 0);
                if (literalIndex is { } elementIndex)
                {
                    return elementIndex >= 0 && elementIndex < elements.Count
                        ? elements[elementIndex]
                        : new KeywordDeclaredType("undefined");
                }

                return IsNumericIndexExpressionType(keyType) && elements.Count > 0
                    ? CombineTypes(elements)
                    : TryGetReceiverIndexSignatureType(receiverType, keyType, propertyName, scope);
            }
            case SyntaxDeclaredType { Syntax: KeywordTypeSyntax { Kind: SyntaxKind.StringType } }:
                return IsNumericIndexExpressionType(keyType)
                    ? new KeywordDeclaredType("string")
                    : TryGetReceiverIndexSignatureType(receiverType, keyType, propertyName, scope);
        }

        if (propertyName is not null &&
            TryGetMemberType(receiverType, propertyName, scope) is { } namedMember)
        {
            return namedMember;
        }

        return TryGetReceiverIndexSignatureType(receiverType, keyType, propertyName, scope);
    }

    private static bool IsNumericIndexExpressionType(DeclaredType type) => type switch
    {
        _ when IsNumberType(type) => true,
        UnionDeclaredType union when union.Types.Count > 0 && union.Types.All(IsNumberType) => true,
        _ => false,
    };

    private DeclaredType? TryGetReceiverIndexSignatureType(
        DeclaredType receiverType,
        DeclaredType keyType,
        string? propertyName,
        InferenceScope? scope,
        IReadOnlyDictionary<string, DeclaredType>? substitutions = null,
        int depth = 0)
    {
        if (depth > 16)
        {
            return null;
        }

        var wantsNumber = propertyName is not null
            ? IsNumericDeclaredPropertyName(propertyName)
            : IsNumberType(keyType);
        receiverType = SubstituteDeclaredType(receiverType, substitutions);
        switch (receiverType)
        {
            case ObjectDeclaredType objectType:
                return objectType.Properties.FirstOrDefault(property =>
                    property.Name == (wantsNumber ? "[x: number]" : "[x: string]"))?.Type;
            case NamedDeclaredType { TypeAlias: { } alias }:
                var aliasMap = BuildTypeArgumentMap(
                    alias.TypeParameters,
                    receiverType is NamedDeclaredType namedAlias ? namedAlias.TypeArguments : null,
                    receiverType is NamedDeclaredType aliasOwner ? aliasOwner.SourceFile : null,
                    substitutions);
                return TryGetReceiverIndexSignatureType(
                    new SyntaxDeclaredType(alias.Type, MapSource: false),
                    keyType,
                    propertyName,
                    scope,
                    aliasMap,
                    depth + 1);
            case SyntaxDeclaredType { Syntax: ParenthesizedTypeSyntax parenthesized } syntax:
                return TryGetReceiverIndexSignatureType(
                    new SyntaxDeclaredType(parenthesized.Type, syntax.MapSource, syntax.Renames),
                    keyType,
                    propertyName,
                    scope,
                    substitutions,
                    depth + 1);
            case SyntaxDeclaredType { Syntax: ObjectTypeSyntax objectSyntax }:
                return FindSyntaxIndexSignature(objectSyntax.Members, wantsNumber);
            case SyntaxDeclaredType
            {
                Syntax: TypeReferenceSyntax reference,
            } when reference.TypeName is IdentifierNameSyntax identifier:
            {
                var resolved = ResolveNameDeclaration(CurrentFile(scope), identifier.Value);
                if (resolved?.Declaration.Statement is InterfaceDeclarationSyntax interfaceDeclaration)
                {
                    var map = BuildTypeArgumentMap(
                        interfaceDeclaration.TypeParameters,
                        reference.TypeArguments,
                        resolved.File,
                        substitutions);
                    var indexType = FindSyntaxIndexSignature(interfaceDeclaration.Members, wantsNumber);
                    return indexType is null ? null : SubstituteDeclaredType(indexType, map);
                }

                if (resolved?.Declaration.Statement is TypeAliasDeclarationSyntax alias)
                {
                    var map = BuildTypeArgumentMap(
                        alias.TypeParameters,
                        reference.TypeArguments,
                        resolved.File,
                        substitutions);
                    return TryGetReceiverIndexSignatureType(
                        new SyntaxDeclaredType(alias.Type, MapSource: false),
                        keyType,
                        propertyName,
                        new InferenceScope { SourceFile = resolved.File },
                        map,
                        depth + 1);
                }

                return null;
            }
            case NamedDeclaredType { Interface: { } declaration }:
            {
                var interfaceMap = BuildTypeArgumentMap(
                    declaration.TypeParameters,
                    (receiverType as NamedDeclaredType)?.TypeArguments,
                    (receiverType as NamedDeclaredType)?.SourceFile,
                    substitutions);
                var indexType = FindSyntaxIndexSignature(declaration.Members, wantsNumber);
                return indexType is null ? null : SubstituteDeclaredType(indexType, interfaceMap);
            }
            case UnionDeclaredType union:
            {
                var members = new List<DeclaredType>();
                foreach (var member in union.Types)
                {
                    if (TryGetReceiverIndexSignatureType(member, keyType, propertyName, scope, substitutions, depth + 1) is { } indexed)
                    {
                        members.Add(indexed);
                    }
                    else
                    {
                        return null;
                    }
                }

                return members.Count == 0 ? null : CombineTypes(members);
            }
        }

        return null;

        static DeclaredType? FindSyntaxIndexSignature(IReadOnlyList<TypeElementSyntax> members, bool wantsNumber)
        {
            SyntaxDeclaredType? stringIndex = null;
            SyntaxDeclaredType? numberIndex = null;
            foreach (var member in members)
            {
                if (member is not IndexSignatureSyntax index)
                {
                    continue;
                }

                var value = new SyntaxDeclaredType(index.ValueType, MapSource: false);
                if (index.KeyType is KeywordTypeSyntax { Kind: SyntaxKind.NumberType })
                {
                    numberIndex ??= value;
                }
                else if (index.KeyType is KeywordTypeSyntax { Kind: SyntaxKind.StringType })
                {
                    stringIndex ??= value;
                }
            }

            return wantsNumber ? numberIndex ?? stringIndex : stringIndex;
        }
    }

    private static bool IsNullishDeclaredType(DeclaredType type) => type switch
    {
        KeywordDeclaredType { Keyword: "null" or "undefined" } => true,
        SyntaxDeclaredType { Syntax: KeywordTypeSyntax { Kind: SyntaxKind.NullType or SyntaxKind.UndefinedType } } => true,
        SyntaxDeclaredType { Syntax: ParenthesizedTypeSyntax parenthesized } =>
            IsNullishDeclaredType(new SyntaxDeclaredType(parenthesized.Type, MapSource: false)),
        _ => false,
    };

    private static bool TryStripNullishDeclaredType(DeclaredType type, out DeclaredType nonNullType)
    {
        var members = new List<DeclaredType>();
        var sawNullish = false;
        Collect(type);
        if (!sawNullish || members.Count == 0)
        {
            nonNullType = type;
            return false;
        }

        nonNullType = members.Count == 1 ? members[0] : new UnionDeclaredType(members);
        return true;

        void Collect(DeclaredType current)
        {
            switch (current)
            {
                case UnionDeclaredType union:
                    foreach (var member in union.Types)
                    {
                        Collect(member);
                    }

                    return;
                case SyntaxDeclaredType { Syntax: UnionTypeSyntax syntaxUnion } syntax:
                    foreach (var syntaxMember in syntaxUnion.Types)
                    {
                        Collect(new SyntaxDeclaredType(syntaxMember, syntax.MapSource, syntax.Renames));
                    }

                    return;
                case SyntaxDeclaredType { Syntax: ParenthesizedTypeSyntax parenthesized } syntax:
                    Collect(new SyntaxDeclaredType(parenthesized.Type, syntax.MapSource, syntax.Renames));
                    return;
                default:
                    if (IsNullishDeclaredType(current))
                    {
                        sawNullish = true;
                    }
                    else
                    {
                        members.Add(current);
                    }

                    return;
            }
        }
    }

    private DeclaredType InferUnaryNumericResultType(DeclaredType operandType)
    {
        if (IsBigIntType(operandType))
        {
            return new KeywordDeclaredType("bigint");
        }

        if (operandType is UnionDeclaredType union && union.Types.Any(IsBigIntType))
        {
            return CombineTypes(
            [
                new KeywordDeclaredType("number"),
                new KeywordDeclaredType("bigint"),
            ]);
        }

        return new KeywordDeclaredType("number");
    }

    private DeclaredType CombineTypes(IReadOnlyList<DeclaredType> types)
    {
        if (types.Count == 0)
        {
            return new KeywordDeclaredType("any");
        }

        var unique = new List<DeclaredType>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<DeclaredType>();
        foreach (var type in types)
        {
            pending.Enqueue(type);
        }

        while (pending.Count > 0)
        {
            var type = pending.Dequeue();
            if (type is UnionDeclaredType nestedUnion)
            {
                foreach (var member in nestedUnion.Types)
                {
                    pending.Enqueue(member);
                }

                continue;
            }

            if (type is KeywordDeclaredType { Keyword: "any" })
            {
                return type;
            }

            var key = TypeFingerprint(type);
            if (seen.Add(key))
            {
                unique.Add(type);
            }
        }

        var ordered = unique
            .OrderBy(static type => GetUnionRank(type))
            .ThenBy(TypeFingerprint, StringComparer.Ordinal)
            .ToList();
        return ordered.Count == 1 ? ordered[0] : new UnionDeclaredType(ordered);
    }

    private static double GetUnionRank(DeclaredType type) => type switch
    {
        SyntaxDeclaredType
        {
            Syntax: LiteralTypeSyntax
            {
                Literal.Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
            },
        } => 0,
        SyntaxDeclaredType { Syntax: LiteralTypeSyntax { Literal.Kind: SyntaxKind.NumericLiteralExpression } } => 1,
        SyntaxDeclaredType { Syntax: LiteralTypeSyntax { Literal.Kind: SyntaxKind.BigIntLiteralExpression } } => 2,
        SyntaxDeclaredType
        {
            Syntax: LiteralTypeSyntax
            {
                Literal.Kind: SyntaxKind.TrueLiteralExpression or SyntaxKind.FalseLiteralExpression,
            },
        } => 3,
        SyntaxDeclaredType { Syntax: KeywordTypeSyntax keyword } => keyword.Keyword switch
        {
            SyntaxKind.StringKeyword => 0,
            SyntaxKind.NumberKeyword => 1,
            SyntaxKind.BigIntKeyword => 2,
            SyntaxKind.BooleanKeyword => 3,
            SyntaxKind.SymbolKeyword => 4,
            SyntaxKind.ObjectKeyword => 6,
            SyntaxKind.NullKeyword => 30,
            SyntaxKind.UndefinedKeyword => 31,
            _ => 14,
        },
        KeywordDeclaredType { Keyword: "any" or "unknown" } => -2,
        KeywordDeclaredType { Keyword: "void" } => -1,
        KeywordDeclaredType { Keyword: "string" } => 0,
        KeywordDeclaredType { Keyword: "number" } => 1,
        KeywordDeclaredType { Keyword: "bigint" } => 2,
        KeywordDeclaredType { Keyword: "boolean" } => 3,
        KeywordDeclaredType { Keyword: "symbol" } => 4,
        KeywordDeclaredType { Keyword: "object" } => 6,
        NamedDeclaredType => 8,
        PromiseDeclaredType => 8,
        ObjectDeclaredType => 9,
        ArrayDeclaredType => 10,
        TupleDeclaredType => 11,
        FunctionDeclaredType => 12,
        OverloadedFunctionDeclaredType => 12,
        IntersectionDeclaredType => 13,
        KeywordDeclaredType { Keyword: "null" } => 30,
        KeywordDeclaredType { Keyword: "undefined" } => 31,
        _ => 14,
    };

    private string TypeFingerprint(DeclaredType type) => type switch
    {
        SyntaxDeclaredType { Syntax: KeywordTypeSyntax keyword } => "k:" + keyword.Text,
        SyntaxDeclaredType syntax => "s:" + syntax.Syntax.Text,
        NamedDeclaredType named => "n:" + named.Name,
        ModuleNamespaceDeclaredType module => "m:" + NormalizeProjectPath(module.File.Source.FilePath),
        PromiseDeclaredType promise => "p:" + TypeFingerprint(promise.ElementType),
        UniqueSymbolDeclaredType unique => "q:" + (unique.SourceFile is null
            ? unique.SymbolName
            : NormalizeProjectPath(unique.SourceFile.Source.FilePath) + ":" + unique.SymbolName),
        KeywordDeclaredType keyword => "k:" + keyword.Keyword,
        ArrayDeclaredType array => (array.IsReadonly ? "ra:" : "a:") + TypeFingerprint(array.ElementType),
        TupleDeclaredType tuple => "t:" + string.Join(";", tuple.Types.Select((type, index) =>
            TypeFingerprint(type) + (tuple.OptionalElements is { } optional && index < optional.Count && optional[index] ? "?" : string.Empty))),
        ObjectDeclaredType objectType => "o:" + string.Join(";", objectType.Properties.Select(property => property.Name + ":" + TypeFingerprint(property.Type))),
        UnionDeclaredType union => "u:" + string.Join("|", union.Types.Select(TypeFingerprint)),
        IntersectionDeclaredType intersection => "i:" + string.Join("&", intersection.Types.Select(TypeFingerprint)),
        FunctionDeclaredType function => "f:" +
            function.Parameters.Count.ToString(CultureInfo.InvariantCulture) +
            (function.ParameterTypes is null
                ? string.Empty
                : ":" + string.Join(",", function.ParameterTypes.Select(type =>
                    type is null ? "?" : TypeFingerprint(type)))),
        OverloadedFunctionDeclaredType overloaded => "of:" + string.Join(";", overloaded.Signatures.Select(TypeFingerprint)),
        _ => type.ToString() ?? string.Empty,
    };

    private static string NormalizeProjectPath(string path)
    {
        try
        {
            return PathUtilities.GetFullPath(path).Replace('\\', '/');
        }
        catch
        {
            return path.Replace('\\', '/');
        }
    }

    private static IdentifierExpressionSyntax? GetRootIdentifierExpression(ExpressionSyntax expression) =>
        expression switch
        {
            IdentifierExpressionSyntax identifier => identifier,
            PropertyAccessExpressionSyntax access => GetRootIdentifierExpression(access.Expression),
            ElementAccessExpressionSyntax element => GetRootIdentifierExpression(element.Expression),
            ParenthesizedExpressionSyntax parenthesized => GetRootIdentifierExpression(parenthesized.Expression),
            NonNullExpressionSyntax nonNull => GetRootIdentifierExpression(nonNull.Expression),
            _ => null,
        };

    private bool TryResolveExternalComputedKeyReference(
        SourceFileSyntax owner,
        ExpressionSyntax expression,
        out string rootName,
        out ResolvedDeclaration? symbol,
        out string? accessibleLocalName)
    {
        rootName = string.Empty;
        symbol = null;
        accessibleLocalName = null;
        var root = GetRootIdentifierExpression(expression);
        if (root is null)
        {
            return false;
        }

        rootName = root.Value;
        var external = ResolveNameDeclaration(owner, rootName);
        if (external is null)
        {
            return false;
        }

        symbol = external;
        if (_sourceFile is null ||
            IsSameSourceFile(owner, _sourceFile) ||
            !external.File.IsExternalModule ||
            IsSameSourceFile(external.File, _sourceFile))
        {
            accessibleLocalName = rootName;
            return false;
        }

        var current = ResolveNameDeclaration(_sourceFile, rootName);
        if (current is not null && IsSameResolvedDeclaration(current, external))
        {
            accessibleLocalName = rootName;
        }

        return true;
    }

    private static bool IsSameResolvedDeclaration(ResolvedDeclaration? left, ResolvedDeclaration? right)
    {
        if (left is null || right is null)
        {
            return false;
        }

        return IsSameSourceFile(left.File, right.File) &&
               ReferenceEquals(left.Declaration.Statement, right.Declaration.Statement) &&
               (left.Declaration.VariableDeclaration is null
                   ? right.Declaration.VariableDeclaration is null
                   : ReferenceEquals(left.Declaration.VariableDeclaration, right.Declaration.VariableDeclaration));
    }

    private static string GetExternalModuleDiagnosticName(SourceFileSyntax file)
    {
        var path = NormalizeProjectPath(file.Source.FilePath);
        if (path.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase))
        {
            return path[..^5];
        }

        if (path.EndsWith(".d.mts", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".d.cts", StringComparison.OrdinalIgnoreCase))
        {
            return path[..^6];
        }

        var extension = Path.GetExtension(path);
        return extension.Length == 0 ? path : path[..^extension.Length];
    }

    private static bool IsSameSourceFile(SourceFileSyntax left, SourceFileSyntax right) =>
        ReferenceEquals(left, right) ||
        string.Equals(
            NormalizeProjectPath(left.Source.FilePath),
            NormalizeProjectPath(right.Source.FilePath),
            StringComparison.OrdinalIgnoreCase);

    private string ResolveDeclaredTypeName(NamedDeclaredType named)
    {
        var current = _sourceFile;
        if (current is null ||
            named.SourceFile is null ||
            IsSameSourceFile(current, named.SourceFile))
        {
            return named.Name;
        }

        if (TryResolveLocalTypeReference(named, current, out _, out var displayName))
        {
            return displayName;
        }

        var specifier = GetPreferredModuleSpecifier(current, named.SourceFile) ?? GetRelativeModuleSpecifier(current, named.SourceFile);
        if (specifier is not null &&
            _diagnostics is not null &&
            _diagnosticContext is { } diagnosticContext)
        {
            var unquoted = UnquoteModuleSpecifier(specifier);
            if (unquoted.Contains("/node_modules/", StringComparison.Ordinal))
            {
                _diagnostics.ReportError(
                    _sourceFile.Source,
                    diagnosticContext.Span,
                    2883,
                    DiagnosticMessages.Format(2883, diagnosticContext.Name, unquoted, named.Name));
            }
        }

        return specifier is null
            ? named.Name
            : $"import({specifier}).{named.Name}";
    }

    private string ResolveModuleNamespaceType(ModuleNamespaceDeclaredType moduleNamespace)
    {
        var current = _sourceFile;
        if (current is not null &&
            TryResolveModuleNamespaceAlias(current, moduleNamespace.File, out var localName))
        {
            return "typeof " + localName;
        }

        var specifier = current is null
            ? null
            : GetPreferredModuleSpecifier(current, moduleNamespace.File) ??
              GetRelativeModuleSpecifier(current, moduleNamespace.File);
        return specifier is null
            ? $"typeof import({QuoteModuleSpecifier(moduleNamespace.File.Source.FilePath.Replace('\\', '/'))})"
            : $"typeof import({specifier})";
    }

    private bool TryResolveModuleNamespaceAlias(
        SourceFileSyntax file,
        SourceFileSyntax targetFile,
        out string localName)
    {
        foreach (var import in file.Statements.OfType<ImportDeclarationSyntax>())
        {
            if (import.NamespaceImport is not { } namespaceImport)
            {
                continue;
            }

            var importedFile = ResolveImportedFile(file, import.ModuleSpecifier);
            if (importedFile is not null && IsSameSourceFile(importedFile, targetFile))
            {
                localName = namespaceImport.Value;
                return true;
            }
        }

        localName = string.Empty;
        return false;
    }

    private static string QuoteModuleSpecifier(string specifier) =>
        "\"" + specifier.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private bool TryResolveLocalTypeReference(
        NamedDeclaredType named,
        SourceFileSyntax file,
        out string referenceName,
        out string displayName)
    {
        referenceName = string.Empty;
        displayName = string.Empty;
        if (named.SourceFile is null)
        {
            return false;
        }

        foreach (var import in file.Statements.OfType<ImportDeclarationSyntax>())
        {
            var targetFile = ResolveImportedFile(file, import.ModuleSpecifier);
            if (targetFile is null)
            {
                continue;
            }

            if (import.NamespaceImport is not null)
            {
                var localName = import.NamespaceImport.Value;
                if (IsSameSourceFile(targetFile, named.SourceFile))
                {
                    var memberPath = named.Name;
                    var separator = memberPath.IndexOf('.');
                    if (separator > 0)
                    {
                        var tail = memberPath[(separator + 1)..];
                        if (IsSameDeclaredSymbol(
                                ResolveExportedDeclaration(targetFile, tail, []),
                                named))
                        {
                            memberPath = tail;
                        }
                    }

                    if (IsSameDeclaredSymbol(
                            ResolveExportedDeclaration(targetFile, memberPath, []),
                            named))
                    {
                        referenceName = localName;
                        displayName = localName + "." + memberPath;
                        return true;
                    }
                }
            }

            if (import.DefaultImport is not null &&
                IsSameDeclaredSymbol(ResolveExportedDeclaration(targetFile, "default", []), named))
            {
                var localName = import.DefaultImport.Value;
                referenceName = localName;
                displayName = localName;
                return true;
            }

            foreach (var specifier in import.NamedImports)
            {
                if (IsSameDeclaredSymbol(ResolveExportedDeclaration(targetFile, specifier.ImportedName.Value, []), named))
                {
                    var localName = specifier.LocalName.Value;
                    referenceName = localName;
                    displayName = localName;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsSameDeclaredSymbol(ResolvedDeclaration? resolved, NamedDeclaredType named)
    {
        if (resolved is null)
        {
            return false;
        }

        if (named.ClassDeclaration is not null)
        {
            return ReferenceEquals(resolved.Declaration.Statement, named.ClassDeclaration);
        }

        if (named.TypeAlias is not null)
        {
            return ReferenceEquals(resolved.Declaration.Statement, named.TypeAlias);
        }

        if (named.Interface is not null)
        {
            return ReferenceEquals(resolved.Declaration.Statement, named.Interface);
        }

        if (named.Module is not null)
        {
            return ReferenceEquals(resolved.Declaration.Statement, named.Module);
        }

        if (named.SourceFile is not null && !IsSameSourceFile(resolved.File, named.SourceFile))
        {
            return false;
        }

        return string.Equals(resolved.Declaration.Name, named.Name, StringComparison.Ordinal);
    }

    private string? GetRelativeModuleSpecifier(SourceFileSyntax fromFile, SourceFileSyntax targetFile)
    {
        var fromPath = fromFile.Source.FilePath;
        var targetPath = targetFile.Source.FilePath;
        if (string.IsNullOrEmpty(fromPath) || string.IsNullOrEmpty(targetPath))
        {
            return null;
        }

        try
        {
            var baseDirectory = Path.GetDirectoryName(Path.GetFullPath(fromPath));
            if (string.IsNullOrEmpty(baseDirectory))
            {
                baseDirectory = ".";
            }

            var relative = Path.GetRelativePath(baseDirectory, Path.GetFullPath(targetPath)).Replace('\\', '/');
            relative = _moduleResolver.GetFileModuleFormat(fromFile.Source.FilePath) == ModuleFormat.EsModule
                ? MapEmittedModuleExtension(relative)
                : StripTypeScriptModuleExtension(relative);
            if (!relative.StartsWith("./", StringComparison.Ordinal) &&
                !relative.StartsWith("../", StringComparison.Ordinal))
            {
                relative = "./" + relative;
            }

            return "\"" + relative + "\"";
        }
        catch
        {
            return null;
        }
    }

    private string? GetPreferredModuleSpecifier(SourceFileSyntax fromFile, SourceFileSyntax targetFile)
    {
        var resolvedTargetPath = NormalizeProjectPathCached(targetFile.Source.FilePath);
        foreach (var import in fromFile.Statements.OfType<ImportDeclarationSyntax>())
        {
            var importedFile = ResolveImportedFile(fromFile, import.ModuleSpecifier);
            if (importedFile is not null && IsSameSourceFile(importedFile, targetFile))
            {
                return QuoteModuleSpecifier(UnquoteModuleSpecifier(import.ModuleSpecifier));
            }
        }

        var relative = GetRelativeModuleSpecifier(fromFile, targetFile);
        if (relative is null)
        {
            return null;
        }

        var unquoted = UnquoteModuleSpecifier(relative);
        const string nodeModulesSegment = "node_modules/";
        var nodeModulesIndex = unquoted.IndexOf(nodeModulesSegment, StringComparison.Ordinal);
        if (nodeModulesIndex < 0)
        {
            if (_moduleKind == "commonjs" &&
                targetFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) &&
                unquoted.EndsWith(".js", StringComparison.Ordinal))
            {
                var extensionlessRelative = unquoted[..^3];
                var resolved = _moduleResolver.Resolve(fromFile.Source.FilePath, extensionlessRelative);
                if (resolved is not null &&
                    string.Equals(NormalizeProjectPathCached(resolved.FilePath), NormalizeProjectPathCached(targetFile.Source.FilePath), StringComparison.OrdinalIgnoreCase))
                {
                    return "\"" + extensionlessRelative + "\"";
                }
            }

            return relative;
        }

        var suffix = unquoted[(nodeModulesIndex + nodeModulesSegment.Length)..];
        var candidates = new List<string>(3);
        if (suffix.EndsWith("/index.js", StringComparison.Ordinal))
        {
            candidates.Add(suffix[..^"/index.js".Length]);
        }

        if (suffix.EndsWith(".js", StringComparison.Ordinal))
        {
            var withoutExtension = suffix[..^3];
            candidates.Add(withoutExtension);
            if (withoutExtension.EndsWith("/index", StringComparison.Ordinal))
            {
                candidates.Add(withoutExtension[..^"/index".Length]);
            }
        }

        if (candidates.Count == 0)
        {
            if (suffix.EndsWith("/index", StringComparison.Ordinal))
            {
                candidates.Add(suffix[..^"/index".Length]);
            }

            candidates.Add(suffix);
        }

        var targetPath = resolvedTargetPath;
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrEmpty(candidate) || candidate.Contains("..", StringComparison.Ordinal))
            {
                continue;
            }

            var resolved = _moduleResolver.Resolve(fromFile.Source.FilePath, candidate);
            if (resolved is not null &&
                string.Equals(NormalizeProjectPathCached(resolved.FilePath), targetPath, StringComparison.OrdinalIgnoreCase))
            {
                return "\"" + candidate + "\"";
            }
        }

        if (unquoted.EndsWith(".js", StringComparison.Ordinal))
        {
            var extensionlessRelative = unquoted[..^3];
            var resolved = _moduleResolver.Resolve(fromFile.Source.FilePath, extensionlessRelative);
            if (resolved is not null &&
                string.Equals(NormalizeProjectPathCached(resolved.FilePath), targetPath, StringComparison.OrdinalIgnoreCase))
            {
                return "\"" + extensionlessRelative + "\"";
            }
        }

        return relative;
    }

    private static string StripTypeScriptModuleExtension(string path)
    {
        if (path.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".d.mts", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".d.cts", StringComparison.OrdinalIgnoreCase))
        {
            return path[..path.LastIndexOf(".d.", StringComparison.OrdinalIgnoreCase)];
        }

        if (path.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase))
        {
            return path[..path.LastIndexOf('.')];
        }

        return path;
    }

    private DeclaredType? TryConvertTypeReference(TypeSyntax syntax, SourceFileSyntax owner)
    {
        if (syntax is not TypeReferenceSyntax { TypeName: IdentifierNameSyntax identifier, TypeArguments.Count: 0 })
        {
            return null;
        }

        var resolved = ResolveNameDeclaration(owner, identifier.Value);
        for (var depth = 0; resolved is not null && depth < 8; depth++)
        {
            if (resolved.Declaration.Statement is not TypeAliasDeclarationSyntax { Type: ImportTypeSyntax importType } alias)
            {
                break;
            }

            var targetFile = ResolveImportTypeTarget(resolved.File, importType);
            if (targetFile is null)
            {
                break;
            }

            var targetName = importType.Qualifier is IdentifierNameSyntax qualifier
                ? qualifier.Value
                : alias.Name.Value;
            var next = ResolveExportedDeclaration(targetFile, targetName, []);
            if (next is null)
            {
                break;
            }

            resolved = next;
        }

        if (resolved is null)
        {
            return null;
        }

        var name = resolved.Declaration.Name;
        return resolved.Declaration.Statement switch
        {
            ClassDeclarationSyntax classDeclaration => new NamedDeclaredType(name, classDeclaration, resolved.File, IsClassReference: false),
            TypeAliasDeclarationSyntax typeAlias => new NamedDeclaredType(name, SourceFile: resolved.File, TypeAlias: typeAlias),
            _ => new NamedDeclaredType(name, SourceFile: resolved.File),
        };
    }

    private SourceFileSyntax? ResolveImportTypeTarget(SourceFileSyntax owner, ImportTypeSyntax importType)
    {
        var specifier = importType.Argument switch
        {
            LiteralTypeSyntax { Literal: LiteralExpressionSyntax literal } => literal.CookedValue,
            _ => null,
        };
        return specifier is null ? null : ResolveImportedFile(owner, specifier);
    }

    private string MapEmittedModuleExtension(string path)
    {
        var lower = path.ToLowerInvariant();
        var normalizedPath = path.Replace('\\', '/');
        if (string.Equals(_moduleKind, "commonjs", StringComparison.Ordinal) &&
            (normalizedPath.Contains("/node_modules/", StringComparison.OrdinalIgnoreCase) ||
             normalizedPath.StartsWith("node_modules/", StringComparison.OrdinalIgnoreCase)))
        {
            if (lower.EndsWith(".d.ts", StringComparison.Ordinal))
            {
                return path[..^5];
            }

            if (lower.EndsWith(".d.mts", StringComparison.Ordinal) || lower.EndsWith(".d.cts", StringComparison.Ordinal))
            {
                return path[..^6];
            }

            var rawExtension = Path.GetExtension(path);
            return rawExtension.ToLowerInvariant() switch
            {
                ".ts" or ".tsx" or ".mts" or ".cts" => path[..^rawExtension.Length],
                _ => path,
            };
        }

        if (lower.EndsWith(".d.ts", StringComparison.Ordinal))
        {
            return path[..^5] + ".js";
        }

        if (lower.EndsWith(".d.mts", StringComparison.Ordinal))
        {
            return path[..^6] + ".mjs";
        }

        if (lower.EndsWith(".d.cts", StringComparison.Ordinal))
        {
            return path[..^6] + ".cjs";
        }

        var extension = Path.GetExtension(path);
        if (extension.Length == 0)
        {
            return path;
        }

        return extension.ToLowerInvariant() switch
        {
            ".ts" or ".tsx" => path[..^extension.Length] + ".js",
            ".mts" => path[..^extension.Length] + ".mjs",
            ".cts" => path[..^extension.Length] + ".cjs",
            _ => path,
        };
    }

    private SourceFileSyntax? SourceFileForNode(SyntaxNode node)
    {
        if (_sourceFile is not null && ReferenceEquals(node.Source, _sourceFile.Source))
        {
            return _sourceFile;
        }

        return _projectFilesByPath.TryGetValue(NormalizeProjectPathCached(node.Source.FilePath), out var file) ? file : null;
    }

    private SourceFileSyntax CurrentFile(InferenceScope? scope) => scope?.SourceFile ?? _sourceFile;

    private DeclaredType ResolveTopLevelType(string name, SourceFileSyntax? file = null, InferenceScope? scope = null)
    {
        file ??= CurrentFile(scope);
        var key = (file, name);
        if (_topLevelTypes.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (!_inferringTopLevel.Add(key))
        {
            return new KeywordDeclaredType("any");
        }

        try
        {
            if (TryResolveJsonImportType(file, name) is { } jsonType)
            {
                _topLevelTypes[key] = jsonType;
                return jsonType;
            }

            if (TryResolveNamespaceImport(file, name) is { } namespaceFile)
            {
                var namespaceType = new ModuleNamespaceDeclaredType(namespaceFile);
                _topLevelTypes[key] = namespaceType;
                return namespaceType;
            }

            var declaration = ResolveNameDeclaration(file, name);
            if (declaration is null)
            {
                return new KeywordDeclaredType("any");
            }

            var declarationFile = declaration.File;
            var entry = declaration.Declaration;
            var declarationScope = new InferenceScope { SourceFile = declarationFile };
            DeclaredType result = entry.Statement switch
            {
                VariableStatementSyntax variable when entry.VariableDeclaration is not null =>
                    InferVariableDeclarationType(entry.VariableDeclaration, declarationScope),
                FunctionDeclarationSyntax function => new FunctionDeclaredType(
                    function.TypeParameters,
                    function.Parameters,
                    InferFunctionReturnType(function, declarationScope)),
                ClassDeclarationSyntax classDeclaration =>
                    new NamedDeclaredType(name, classDeclaration, declarationFile, IsClassReference: true),
                InterfaceDeclarationSyntax interfaceDeclaration =>
                    new NamedDeclaredType(name, SourceFile: declarationFile, Interface: interfaceDeclaration),
                TypeAliasDeclarationSyntax typeAlias =>
                    new NamedDeclaredType(name, SourceFile: declarationFile, TypeAlias: typeAlias),
                ModuleDeclarationSyntax moduleDeclaration =>
                    new NamedDeclaredType(name, SourceFile: declarationFile, Module: moduleDeclaration),
                EnumDeclarationSyntax => new NamedDeclaredType(name, SourceFile: declarationFile),
                _ => new KeywordDeclaredType("any"),
            };
            _topLevelTypes[key] = result;
            return result;
        }
        finally
        {
            _inferringTopLevel.Remove(key);
        }
    }

    private SourceFileSyntax? TryResolveNamespaceImport(SourceFileSyntax file, string name)
    {
        var index = GetFileDeclarationIndex(file);
        if (index.ImportsByName.TryGetValue(name, out var binding) &&
            binding.Import.NamespaceImport?.Value == name)
        {
            return ResolveImportedFile(file, binding.Import.ModuleSpecifier);
        }

        return null;
    }

    private DeclaredType InferCallExpressionType(CallExpressionSyntax call, InferenceScope? scope)
    {
        if (call.Expression is IdentifierExpressionSyntax { Value: "import" })
        {
            var importedType = InferDynamicImportType(call, scope);
            return importedType is KeywordDeclaredType { Keyword: "any" }
                ? importedType
                : new PromiseDeclaredType(importedType);
        }

        if (IsGlobalSymbolFactoryCall(call, scope))
        {
            // Symbol() and Symbol.for() produce symbol values. Direct `const` initializers
            // print as `unique symbol` at declaration emit (handled by EmitVariable), while
            // ordinary value reads widen to `symbol`.
            return new KeywordDeclaredType("symbol");
        }

        if (call.Expression is PropertyAccessExpressionSyntax
            {
                Expression: IdentifierExpressionSyntax { Value: "Promise" },
                Name.Value: "resolve",
            })
        {
            if (call.Arguments.Count == 0)
            {
                return new PromiseDeclaredType(new KeywordDeclaredType("void"));
            }

            var resolvedType = InferExpressionType(call.Arguments[0], scope);
            return resolvedType is PromiseDeclaredType promise
                ? promise
                : new PromiseDeclaredType(resolvedType);
        }

        if (IsObjectAssignCall(call))
        {
            return InferObjectAssignType(call, scope);
        }

        DeclaredType calleeType;
        if (call.Expression is IdentifierExpressionSyntax identifier)
        {
            if (scope?.TryGetLocal(identifier.Value, out var localType) == true)
            {
                calleeType = localType;
            }
            else
            {
                calleeType = ResolveTopLevelType(identifier.Value, CurrentFile(scope), scope);
            }
        }
        else
        {
            calleeType = InferExpressionType(call.Expression, scope);
        }

        var callHadNullish = TryStripNullishDeclaredType(calleeType, out var nonNullCalleeType);
        if (callHadNullish)
        {
            calleeType = nonNullCalleeType;
        }

        if (!TryGetFunctionDeclaredSignatures(calleeType, scope, out var signatures))
        {
            return new KeywordDeclaredType("any");
        }

        var function = SelectFunctionOverload(signatures, call, scope);
        DeclaredType callResult;
        if (function.TypeParameters.Count == 0)
        {
            callResult = function.ReturnType;
        }
        else
        {
            var typeParameterNames = new HashSet<string>(
                function.TypeParameters.Select(static parameter => parameter.Name.Value),
                StringComparer.Ordinal);
            var bindings = new Dictionary<string, DeclaredType>(StringComparer.Ordinal);
            for (var i = 0; i < call.TypeArguments.Count && i < function.TypeParameters.Count; i++)
            {
                bindings[function.TypeParameters[i].Name.Value] = new SyntaxDeclaredType(call.TypeArguments[i], MapSource: false);
            }

            for (var i = 0; i < call.Arguments.Count && i < function.Parameters.Count; i++)
            {
                var parameterType = function.Parameters[i].Type;
                if (parameterType is null)
                {
                    continue;
                }

                var argumentType = InferExpressionType(call.Arguments[i], scope);
                InferTypeParameterBindings(parameterType, argumentType, typeParameterNames, bindings);
            }

            callResult = bindings.Count == 0
                ? function.ReturnType
                : SubstituteDeclaredTypeBasic(function.ReturnType, bindings);
        }

        return callHadNullish && _strictNullChecks
            ? CombineTypes(
            [
                callResult,
                new KeywordDeclaredType("undefined"),
            ])
            : callResult;
    }

    private bool IsGlobalSymbolFactoryCall(CallExpressionSyntax call, InferenceScope? scope)
    {
        if (scope?.TryGetLocal("Symbol", out _) == true)
        {
            return false;
        }

        var current = CurrentFile(scope);
        if (current is not null && ResolveNameDeclaration(current, "Symbol") is not null)
        {
            return false;
        }

        if (call.Expression is IdentifierExpressionSyntax { Value: "Symbol" })
        {
            return call.Arguments.Count == 0;
        }

        return call.Expression is PropertyAccessExpressionSyntax
        {
            Expression: IdentifierExpressionSyntax { Value: "Symbol" },
            Name.Value: "for",
        };
    }

    private static bool IsObjectAssignCall(CallExpressionSyntax call) =>
        call.Expression is PropertyAccessExpressionSyntax
        {
            Expression: IdentifierExpressionSyntax { Value: "Object" },
            Name.Value: "assign",
        };

    private DeclaredType InferObjectAssignType(CallExpressionSyntax call, InferenceScope? scope)
    {
        if (call.Arguments.Count == 0)
        {
            return new KeywordDeclaredType("any");
        }

        var members = new List<DeclaredType>(call.Arguments.Count);
        foreach (var argument in call.Arguments)
        {
            members.Add(ExpandIntersectionAliasType(InferExpressionType(argument, scope)));
        }

        return members.Count == 1 ? members[0] : new IntersectionDeclaredType(members);
    }

    private DeclaredType ExpandIntersectionAliasType(DeclaredType type)
    {
        if (type is NamedDeclaredType
            {
                TypeAlias: { Type: IntersectionTypeSyntax intersection },
                SourceFile: { } owner,
            })
        {
            var expanded = new List<DeclaredType>(intersection.Types.Count);
            foreach (var member in intersection.Types)
            {
                expanded.Add(ConvertExternalDeclarationType(member, owner));
            }

            return new IntersectionDeclaredType(expanded);
        }

        return type;
    }

    private DeclaredType InferTaggedTemplateType(TaggedTemplateExpressionSyntax taggedTemplate, InferenceScope? scope)
    {
        var tagType = InferExpressionType(taggedTemplate.Tag, scope);
        if (!TryGetFunctionDeclaredSignatures(tagType, scope, out var signatures))
        {
            return new KeywordDeclaredType("any");
        }

        return ConvertExternalReturnType(signatures[0].ReturnType);
    }

    private DeclaredType ConvertExternalReturnType(DeclaredType type)
    {
        if (type is SyntaxDeclaredType { Syntax: var syntax } &&
            _sourceFile is not null &&
            SourceFileForNode(syntax) is { } owner &&
            !IsSameSourceFile(owner, _sourceFile))
        {
            return ConvertExternalDeclarationType(syntax, owner);
        }

        return type;
    }

    private DeclaredType InferDynamicImportType(CallExpressionSyntax call, InferenceScope? scope)
    {
        if (call.Arguments.Count == 0 || call.Arguments[0] is not LiteralExpressionSyntax literal)
        {
            return new KeywordDeclaredType("any");
        }

        var containingFile = CurrentFile(scope);
        if (containingFile is null)
        {
            return new KeywordDeclaredType("any");
        }

        var resolved = _moduleResolver.Resolve(containingFile.Source.FilePath, literal.CookedValue);
        if (resolved is null ||
            !_projectFilesByPath.TryGetValue(NormalizeProjectPathCached(resolved.FilePath), out var targetFile))
        {
            return new KeywordDeclaredType("any");
        }

        return new ModuleNamespaceDeclaredType(targetFile);
    }

    private bool TryGetFunctionDeclaredSignatures(
        DeclaredType type,
        InferenceScope? scope,
        out List<FunctionDeclaredType> functions)
    {
        functions = [];
        CollectFunctionDeclaredSignatures(
            type,
            scope,
            functions,
            new HashSet<object>(ReferenceEqualityComparer.Instance),
            depth: 0);
        return functions.Count > 0;
    }

    private void CollectFunctionDeclaredSignatures(
        DeclaredType type,
        InferenceScope? scope,
        List<FunctionDeclaredType> functions,
        HashSet<object> visited,
        int depth)
    {
        if (depth > 24 || !visited.Add(type))
        {
            return;
        }

        switch (type)
        {
            case FunctionDeclaredType function:
                functions.Add(function);
                return;
            case OverloadedFunctionDeclaredType overloaded:
                functions.AddRange(overloaded.Signatures);
                return;
            case UnionDeclaredType union:
                foreach (var member in union.Types)
                {
                    if (!IsNullishDeclaredType(member))
                    {
                        CollectFunctionDeclaredSignatures(member, scope, functions, visited, depth + 1);
                    }
                }

                return;
            case IntersectionDeclaredType intersection:
                foreach (var member in intersection.Types)
                {
                    CollectFunctionDeclaredSignatures(member, scope, functions, visited, depth + 1);
                }

                return;
            case NamedDeclaredType { TypeAlias: { } alias }:
                CollectFunctionDeclaredSignatures(
                    new SyntaxDeclaredType(alias.Type, MapSource: false),
                    scope,
                    functions,
                    visited,
                    depth + 1);
                return;
            case NamedDeclaredType { Interface: { } declaration, SourceFile: { } file }:
                CollectInterfaceCallDeclaredSignatures(declaration, file, scope, functions, visited, depth + 1);
                return;
            case SyntaxDeclaredType syntaxDeclared:
                CollectSyntaxFunctionDeclaredSignatures(syntaxDeclared, scope, functions, visited, depth + 1);
                return;
        }
    }

    private void CollectSyntaxFunctionDeclaredSignatures(
        SyntaxDeclaredType declared,
        InferenceScope? scope,
        List<FunctionDeclaredType> functions,
        HashSet<object> visited,
        int depth)
    {
        switch (declared.Syntax)
        {
            case ObjectTypeSyntax objectType:
                foreach (var member in objectType.Members)
                {
                    if (member is CallSignatureSyntax callSignature)
                    {
                        functions.Add(CreateFunctionDeclaredType(callSignature));
                    }
                }

                return;
            case TypeReferenceSyntax reference when reference.TypeName is IdentifierNameSyntax identifier:
                var owner = SourceFileForNode(declared.Syntax) ?? CurrentFile(scope);
                var resolved = owner is null ? null : ResolveNameDeclaration(owner, identifier.Value);
                if (resolved is not null)
                {
                    var resolvedType = CreateResolvedDeclaredType(resolved, []);
                    CollectFunctionDeclaredSignatures(resolvedType, scope, functions, visited, depth + 1);
                }

                return;
            case FunctionTypeSyntax functionType:
                functions.Add(new FunctionDeclaredType(
                    functionType.TypeParameters,
                    functionType.Parameters,
                    functionType.ReturnType is null
                        ? new KeywordDeclaredType("void")
                        : new SyntaxDeclaredType(functionType.ReturnType, MapSource: false),
                    functionType.IsConstructor,
                    functionType.IsAbstract));
                return;
            case ParenthesizedTypeSyntax parenthesized:
                CollectFunctionDeclaredSignatures(
                    new SyntaxDeclaredType(parenthesized.Type, declared.MapSource, declared.Renames),
                    scope,
                    functions,
                    visited,
                    depth + 1);
                return;
            case UnionTypeSyntax union:
                foreach (var member in union.Types)
                {
                    var memberType = new SyntaxDeclaredType(member, declared.MapSource, declared.Renames);
                    if (!IsNullishDeclaredType(memberType))
                    {
                        CollectFunctionDeclaredSignatures(memberType, scope, functions, visited, depth + 1);
                    }
                }

                return;
            case IntersectionTypeSyntax intersection:
                foreach (var member in intersection.Types)
                {
                    CollectFunctionDeclaredSignatures(
                        new SyntaxDeclaredType(member, declared.MapSource, declared.Renames),
                        scope,
                        functions,
                        visited,
                        depth + 1);
                }

                return;
        }
    }

    private void CollectInterfaceCallDeclaredSignatures(
        InterfaceDeclarationSyntax declaration,
        SourceFileSyntax file,
        InferenceScope? scope,
        List<FunctionDeclaredType> functions,
        HashSet<object> visited,
        int depth)
    {
        foreach (var member in declaration.Members)
        {
            if (member is CallSignatureSyntax callSignature)
            {
                functions.Add(CreateFunctionDeclaredType(callSignature));
            }
        }

        foreach (var extension in declaration.Extends)
        {
            if (extension is TypeReferenceSyntax { TypeName: IdentifierNameSyntax identifier } reference)
            {
                var resolved = ResolveNameDeclaration(file, identifier.Value);
                if (resolved is not null)
                {
                    CollectFunctionDeclaredSignatures(
                        CreateResolvedDeclaredType(resolved, reference.TypeArguments),
                        scope,
                        functions,
                        visited,
                        depth + 1);
                }
            }
        }
    }

    private static FunctionDeclaredType CreateFunctionDeclaredType(CallSignatureSyntax signature) =>
        new(
            signature.TypeParameters,
            signature.Parameters,
            signature.ReturnType is null
                ? new KeywordDeclaredType("any")
                : new SyntaxDeclaredType(signature.ReturnType, MapSource: false));

    private FunctionDeclaredType SelectFunctionOverload(
        IReadOnlyList<FunctionDeclaredType> signatures,
        CallExpressionSyntax call,
        InferenceScope? scope)
    {
        if (signatures.Count == 1)
        {
            return signatures[0];
        }

        FunctionDeclaredType? best = null;
        var bestScore = -1;
        foreach (var signature in signatures)
        {
            if (TryScoreFunctionCall(signature, call, scope, out var score) && score > bestScore)
            {
                best = signature;
                bestScore = score;
            }
        }

        return best ?? signatures[0];
    }

    private bool TryScoreFunctionCall(
        FunctionDeclaredType signature,
        CallExpressionSyntax call,
        InferenceScope? scope,
        out int score)
    {
        score = 0;
        var requiredCount = 0;
        var hasRest = false;
        foreach (var parameter in signature.Parameters)
        {
            if (parameter.IsRest)
            {
                hasRest = true;
                break;
            }

            if (!parameter.IsOptional && parameter.Initializer is null)
            {
                requiredCount++;
            }
        }

        if (call.Arguments.Count < requiredCount ||
            (!hasRest && call.Arguments.Count > signature.Parameters.Count))
        {
            return false;
        }

        for (var i = 0; i < call.Arguments.Count && i < signature.Parameters.Count; i++)
        {
            var parameter = signature.Parameters[i];
            var parameterTypeSyntax = parameter.IsRest && parameter.Type is ArrayTypeSyntax restArray
                ? restArray.ElementType
                : parameter.Type;
            if (parameterTypeSyntax is null)
            {
                score += 1;
                continue;
            }

            var argument = call.Arguments[i];
            var argumentType = InferExpressionType(argument, scope);
            if (!TryScoreArgument(argument, argumentType, parameterTypeSyntax, signature.TypeParameters, scope, out var argumentScore))
            {
                return false;
            }

            score += argumentScore;
        }

        if (call.TypeArguments.Count > 0 && signature.TypeParameters.Count != call.TypeArguments.Count)
        {
            score -= 2;
        }

        return true;
    }

    private bool TryScoreArgument(
        ExpressionSyntax argumentExpression,
        DeclaredType argumentType,
        TypeSyntax parameterType,
        IReadOnlyList<TypeParameterSyntax> typeParameters,
        InferenceScope? scope,
        out int score)
    {
        score = 0;
        switch (parameterType)
        {
            case ParenthesizedTypeSyntax parenthesized:
                return TryScoreArgument(
                    argumentExpression,
                    argumentType,
                    parenthesized.Type,
                    typeParameters,
                    scope,
                    out score);
            case LiteralTypeSyntax literalType:
            {
                var actual = TryGetLiteralComparisonKey(argumentExpression);
                var expected = TryGetLiteralComparisonKey(literalType.Literal);
                if (actual is null || expected is null)
                {
                    return false;
                }

                if (!string.Equals(actual, expected, StringComparison.Ordinal))
                {
                    return false;
                }

                score = 8;
                return true;
            }
            case TypeReferenceSyntax { TypeName: IdentifierNameSyntax identifier, TypeArguments.Count: 0 }
                when typeParameters.Any(parameter => string.Equals(parameter.Name.Value, identifier.Value, StringComparison.Ordinal)):
                score = 2;
                return true;
            case UnionTypeSyntax union:
            {
                var best = -1;
                foreach (var member in union.Types)
                {
                    if (TryScoreArgument(argumentExpression, argumentType, member, typeParameters, scope, out var memberScore))
                    {
                        best = Math.Max(best, memberScore);
                    }
                }

                if (best < 0)
                {
                    return false;
                }

                score = best;
                return true;
            }
            case IntersectionTypeSyntax intersection:
            {
                var total = 0;
                foreach (var member in intersection.Types)
                {
                    if (!TryScoreArgument(argumentExpression, argumentType, member, typeParameters, scope, out var memberScore))
                    {
                        return false;
                    }

                    total += memberScore;
                }

                score = total;
                return true;
            }
            case ArrayTypeSyntax arrayType:
                if (IsAnyType(argumentType))
                {
                    score = 1;
                    return true;
                }

                if (argumentType is ArrayDeclaredType argumentArray)
                {
                    return TryScoreDeclaredType(argumentArray.ElementType, arrayType.ElementType, typeParameters, out score);
                }

                if (argumentType is TupleDeclaredType argumentTuple)
                {
                    var total = 0;
                    foreach (var element in argumentTuple.Types)
                    {
                        if (!TryScoreDeclaredType(element, arrayType.ElementType, typeParameters, out var elementScore))
                        {
                            return false;
                        }

                        total += elementScore;
                    }

                    score = total;
                    return true;
                }

                return false;
            case TupleTypeSyntax tupleType:
                if (IsAnyType(argumentType))
                {
                    score = 1;
                    return true;
                }

                if (argumentType is not TupleDeclaredType tupleArgument ||
                    tupleArgument.Types.Count != tupleType.Elements.Count)
                {
                    return false;
                }

                var tupleScore = 0;
                for (var i = 0; i < tupleType.Elements.Count; i++)
                {
                    if (!TryScoreDeclaredType(tupleArgument.Types[i], tupleType.Elements[i], typeParameters, out var elementScore))
                    {
                        return false;
                    }

                    tupleScore += elementScore;
                }

                score = tupleScore;
                return true;
            case ObjectTypeSyntax objectType:
                if (IsAnyType(argumentType) || IsUnknownType(argumentType))
                {
                    score = 1;
                    return true;
                }

                if (argumentType is not ObjectDeclaredType objectArgument)
                {
                    return false;
                }

                var objectScore = 3;
                foreach (var member in objectType.Members)
                {
                    if (member is not PropertySignatureSyntax property)
                    {
                        continue;
                    }

                    var propertyName = GetPropertyNameText(property.Name);
                    var matched = objectArgument.Properties.FirstOrDefault(candidate =>
                        string.Equals(candidate.Name, propertyName, StringComparison.Ordinal));
                    if (matched is null)
                    {
                        if (property.IsOptional)
                        {
                            continue;
                        }

                        return false;
                    }

                    objectScore += property.IsOptional ? 1 : 2;
                }

                score = objectScore;
                return true;
            case FunctionTypeSyntax functionType:
                if (IsAnyType(argumentType) || IsUnknownType(argumentType))
                {
                    score = 1;
                    return true;
                }

                if (argumentType is not FunctionDeclaredType)
                {
                    return false;
                }

                score = 3;
                return true;
        }

        return TryScoreDeclaredType(argumentType, parameterType, typeParameters, out score);
    }

    private bool TryScoreDeclaredType(
        DeclaredType argumentType,
        TypeSyntax parameterType,
        IReadOnlyList<TypeParameterSyntax> typeParameters,
        out int score)
    {
        score = 0;
        while (parameterType is ParenthesizedTypeSyntax parenthesized)
        {
            parameterType = parenthesized.Type;
        }

        if (parameterType is TypeReferenceSyntax { TypeName: IdentifierNameSyntax identifier, TypeArguments.Count: 0 } &&
            typeParameters.Any(parameter => string.Equals(parameter.Name.Value, identifier.Value, StringComparison.Ordinal)))
        {
            score = 2;
            return true;
        }

        if (parameterType is LiteralTypeSyntax literalType)
        {
            if (argumentType is SyntaxDeclaredType { Syntax: LiteralTypeSyntax argumentLiteral })
            {
                var expected = TryGetLiteralComparisonKey(literalType.Literal);
                var actual = TryGetLiteralComparisonKey(argumentLiteral.Literal);
                if (expected is not null && string.Equals(expected, actual, StringComparison.Ordinal))
                {
                    score = 8;
                    return true;
                }

                return false;
            }

            if (literalType.Literal.Kind is SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral)
            {
                if (IsStringType(argumentType))
                {
                    score = 3;
                    return true;
                }
            }
            else if (literalType.Literal.Kind == SyntaxKind.NumericLiteralExpression && IsNumberType(argumentType))
            {
                score = 3;
                return true;
            }
            else if (literalType.Literal.Kind == SyntaxKind.BigIntLiteralExpression && IsBigIntType(argumentType))
            {
                score = 3;
                return true;
            }

            return false;
        }

        if (parameterType is UnionTypeSyntax union)
        {
            var best = -1;
            foreach (var member in union.Types)
            {
                if (TryScoreDeclaredType(argumentType, member, typeParameters, out var memberScore))
                {
                    best = Math.Max(best, memberScore);
                }
            }

            if (best < 0)
            {
                return false;
            }

            score = best;
            return true;
        }

        if (parameterType is IntersectionTypeSyntax intersection)
        {
            var total = 0;
            foreach (var member in intersection.Types)
            {
                if (!TryScoreDeclaredType(argumentType, member, typeParameters, out var memberScore))
                {
                    return false;
                }

                total += memberScore;
            }

            score = total;
            return true;
        }

        if (parameterType is ArrayTypeSyntax arrayType)
        {
            return argumentType is ArrayDeclaredType arrayArgument &&
                TryScoreDeclaredType(arrayArgument.ElementType, arrayType.ElementType, typeParameters, out score);
        }

        if (parameterType is TupleTypeSyntax tupleType && argumentType is TupleDeclaredType tupleArgument &&
            tupleType.Elements.Count == tupleArgument.Types.Count)
        {
            var total = 0;
            for (var i = 0; i < tupleType.Elements.Count; i++)
            {
                if (!TryScoreDeclaredType(tupleArgument.Types[i], tupleType.Elements[i], typeParameters, out var elementScore))
                {
                    return false;
                }

                total += elementScore;
            }

            score = total;
            return true;
        }

        if (IsAnyType(argumentType))
        {
            score = 1;
            return true;
        }

        if (parameterType is ObjectTypeSyntax && argumentType is ObjectDeclaredType)
        {
            score = 3;
            return true;
        }

        if (parameterType is FunctionTypeSyntax && argumentType is FunctionDeclaredType)
        {
            score = 3;
            return true;
        }

        var parameterDeclared = new SyntaxDeclaredType(parameterType, MapSource: false);
        if (IsUnknownType(parameterDeclared))
        {
            score = 1;
            return true;
        }

        if (IsStringType(argumentType) && IsStringType(parameterDeclared) ||
            IsNumberType(argumentType) && IsNumberType(parameterDeclared) ||
            IsBigIntType(argumentType) && IsBigIntType(parameterDeclared) ||
            IsBooleanType(argumentType) && IsBooleanType(parameterDeclared))
        {
            score = 4;
            return true;
        }

        if ((IsNullishDeclaredType(argumentType) && IsNullishDeclaredType(parameterDeclared)) ||
            TypeFingerprint(argumentType) == TypeFingerprint(parameterDeclared))
        {
            score = 5;
            return true;
        }

        if (argumentType is NamedDeclaredType namedArgument &&
            parameterType is TypeReferenceSyntax { TypeName: IdentifierNameSyntax parameterName } &&
            string.Equals(namedArgument.Name, parameterName.Value, StringComparison.Ordinal))
        {
            score = 4;
            return true;
        }

        return false;
    }

    private static bool IsAnyType(DeclaredType type) => type switch
    {
        KeywordDeclaredType { Keyword: "any" } => true,
        SyntaxDeclaredType { Syntax: KeywordTypeSyntax { Kind: SyntaxKind.AnyType } } => true,
        _ => false,
    };

    private static bool IsUnknownType(DeclaredType type) => type switch
    {
        KeywordDeclaredType { Keyword: "unknown" } => true,
        SyntaxDeclaredType { Syntax: KeywordTypeSyntax { Kind: SyntaxKind.UnknownType } } => true,
        _ => false,
    };

    private static bool IsBooleanType(DeclaredType type) => type switch
    {
        KeywordDeclaredType { Keyword: "boolean" } => true,
        SyntaxDeclaredType { Syntax: KeywordTypeSyntax { Kind: SyntaxKind.BooleanType } } => true,
        _ => false,
    };

    private static string? TryGetLiteralComparisonKey(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression switch
        {
            LiteralExpressionSyntax { Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral } literal =>
                "s:" + literal.CookedValue,
            LiteralExpressionSyntax { Kind: SyntaxKind.NumericLiteralExpression } literal =>
                "n:" + literal.Text,
            LiteralExpressionSyntax { Kind: SyntaxKind.TrueLiteralExpression } => "b:true",
            LiteralExpressionSyntax { Kind: SyntaxKind.FalseLiteralExpression } => "b:false",
            LiteralExpressionSyntax { Kind: SyntaxKind.BigIntLiteralExpression } literal => "i:" + literal.Text,
            _ => null,
        };
    }

    private void InferTypeParameterBindings(
        TypeSyntax parameterType,
        DeclaredType argumentType,
        HashSet<string> typeParameterNames,
        Dictionary<string, DeclaredType> bindings)
    {
        switch (parameterType)
        {
            case ParenthesizedTypeSyntax parenthesized:
                InferTypeParameterBindings(parenthesized.Type, argumentType, typeParameterNames, bindings);
                break;
            case TypeReferenceSyntax { TypeName: IdentifierNameSyntax identifier, TypeArguments.Count: 0 }:
                if (typeParameterNames.Contains(identifier.Value) &&
                    !bindings.ContainsKey(identifier.Value))
                {
                    bindings[identifier.Value] = argumentType;
                }

                break;
            case ArrayTypeSyntax array:
                switch (argumentType)
                {
                    case ArrayDeclaredType arrayArgument:
                        InferTypeParameterBindings(array.ElementType, arrayArgument.ElementType, typeParameterNames, bindings);
                        break;
                    case SyntaxDeclaredType { Syntax: ArrayTypeSyntax syntaxArgument }:
                        InferTypeParameterBindings(
                            array.ElementType,
                            new SyntaxDeclaredType(syntaxArgument.ElementType, MapSource: false),
                            typeParameterNames,
                            bindings);
                        break;
                }

                break;
            case ObjectTypeSyntax objectType:
                if (argumentType is not ObjectDeclaredType objectArgument)
                {
                    break;
                }

                foreach (var member in objectType.Members)
                {
                    if (member is not PropertySignatureSyntax property || property.Type is null)
                    {
                        continue;
                    }

                    var propertyName = GetPropertyNameText(property.Name);
                    var matching = objectArgument.Properties.FirstOrDefault(
                        candidate => string.Equals(candidate.Name, propertyName, StringComparison.Ordinal));
                    if (matching is not null)
                    {
                        InferTypeParameterBindings(property.Type, matching.Type, typeParameterNames, bindings);
                    }
                }

                break;
        }
    }

    private static string GetPropertyNameText(NameSyntax name) => name switch
    {
        IdentifierNameSyntax identifier => identifier.Value,
        LiteralNameSyntax literal when literal.Kind == SyntaxKind.StringLiteral =>
            FormatStringPropertyName(DecodeStringLiteralName(literal)),
        LiteralNameSyntax literal when literal.Kind == SyntaxKind.NoSubstitutionTemplateLiteral =>
            FormatStringPropertyName(DecodeTemplateLiteralName(literal)),
        _ => name.Source.ToString(name.Span),
    };

    private static string DecodeStringLiteralName(LiteralNameSyntax literal)
    {
        var decoded = JsStringLiteralDecoder.DecodeQuoted(literal.Source.Slice(literal.Span));
        return decoded.IsValid ? decoded.Value : StripLiteralQuotes(literal.Value);
    }

    private static string DecodeTemplateLiteralName(LiteralNameSyntax literal)
    {
        var decoded = JsStringLiteralDecoder.DecodeTemplate(literal.Source.Slice(literal.Span));
        return decoded.IsValid ? decoded.Value : StripLiteralQuotes(literal.Value);
    }

    private static string StripLiteralQuotes(string value) =>
        value.Length >= 2 && value[0] is '\'' or '"' or '`' && value[^1] == value[0]
            ? value[1..^1]
            : value;

    private DeclaredType SubstituteDeclaredTypeBasic(DeclaredType type, Dictionary<string, DeclaredType> bindings)
    {
        if (bindings.Count == 0)
        {
            return type;
        }

        switch (type)
        {
            case SyntaxDeclaredType syntax:
                return TrySubstituteSyntaxDeclaredType(syntax.Syntax, syntax.MapSource, bindings) ?? syntax;
            case ArrayDeclaredType array:
            {
                var elementType = SubstituteDeclaredTypeBasic(array.ElementType, bindings);
                return ReferenceEquals(elementType, array.ElementType)
                    ? array
                    : new ArrayDeclaredType(elementType, array.IsReadonly);
            }
            case PromiseDeclaredType promise:
            {
                var elementType = SubstituteDeclaredTypeBasic(promise.ElementType, bindings);
                return ReferenceEquals(elementType, promise.ElementType)
                    ? promise
                    : new PromiseDeclaredType(elementType);
            }
            case TupleDeclaredType tuple:
            {
                var types = tuple.Types.Select(member => SubstituteDeclaredTypeBasic(member, bindings)).ToArray();
                return types.SequenceEqual(tuple.Types)
                    ? tuple
                    : new TupleDeclaredType(types, tuple.OptionalElements?.ToArray());
            }
            case ObjectDeclaredType objectType:
            {
                List<DeclaredProperty>? properties = null;
                for (var i = 0; i < objectType.Properties.Count; i++)
                {
                    var property = objectType.Properties[i];
                    var propertyType = SubstituteDeclaredTypeBasic(property.Type, bindings);
                    if (ReferenceEquals(propertyType, property.Type))
                    {
                        properties?.Add(property);
                        continue;
                    }

                    if (properties is null)
                    {
                        properties = new List<DeclaredProperty>(objectType.Properties.Count);
                        for (var j = 0; j < i; j++)
                        {
                            properties.Add(objectType.Properties[j]);
                        }
                    }

                    properties.Add(new DeclaredProperty(property.Name, property.Optional, propertyType, property.NameNode));
                }

                return properties is null ? objectType : new ObjectDeclaredType(properties);
            }
            case UnionDeclaredType union:
            {
                List<DeclaredType>? members = null;
                for (var i = 0; i < union.Types.Count; i++)
                {
                    var member = SubstituteDeclaredTypeBasic(union.Types[i], bindings);
                    if (ReferenceEquals(member, union.Types[i]))
                    {
                        members?.Add(member);
                        continue;
                    }

                    if (members is null)
                    {
                        members = new List<DeclaredType>(union.Types.Count);
                        for (var j = 0; j < i; j++)
                        {
                            members.Add(union.Types[j]);
                        }
                    }

                    members.Add(member);
                }

                return members is null ? union : new UnionDeclaredType(members);
            }
            case IntersectionDeclaredType intersection:
            {
                List<DeclaredType>? members = null;
                for (var i = 0; i < intersection.Types.Count; i++)
                {
                    var member = SubstituteDeclaredTypeBasic(intersection.Types[i], bindings);
                    if (ReferenceEquals(member, intersection.Types[i]))
                    {
                        members?.Add(member);
                        continue;
                    }

                    if (members is null)
                    {
                        members = new List<DeclaredType>(intersection.Types.Count);
                        for (var j = 0; j < i; j++)
                        {
                            members.Add(intersection.Types[j]);
                        }
                    }

                    members.Add(member);
                }

                return members is null ? intersection : new IntersectionDeclaredType(members);
            }
            case FunctionDeclaredType function:
            {
                var activeBindings = bindings;
                if (function.TypeParameters.Count > 0)
                {
                    activeBindings = new Dictionary<string, DeclaredType>(bindings, StringComparer.Ordinal);
                    foreach (var typeParameter in function.TypeParameters)
                    {
                        activeBindings.Remove(typeParameter.Name.Value);
                    }
                }

                var returnType = SubstituteDeclaredTypeBasic(function.ReturnType, activeBindings);
                IReadOnlyList<DeclaredType?>? parameterTypes = null;
                var parameterTypesChanged = false;
                if (function.ParameterTypes is not null)
                {
                    var substituted = new DeclaredType?[function.ParameterTypes.Count];
                    for (var i = 0; i < substituted.Length; i++)
                    {
                        var parameterType = function.ParameterTypes[i];
                        substituted[i] = parameterType is null
                            ? null
                            : SubstituteDeclaredTypeBasic(parameterType, activeBindings);
                        parameterTypesChanged |= !ReferenceEquals(substituted[i], parameterType);
                    }

                    parameterTypes = substituted;
                }

                return ReferenceEquals(returnType, function.ReturnType) && !parameterTypesChanged
                    ? function
                    : new FunctionDeclaredType(
                        function.TypeParameters,
                        function.Parameters,
                        returnType,
                        function.IsConstructor,
                        function.IsAbstract,
                        parameterTypes);
            }
            case OverloadedFunctionDeclaredType overloaded:
            {
                var signatures = overloaded.Signatures
                    .Select(signature => SubstituteDeclaredTypeBasic(signature, bindings) as FunctionDeclaredType ?? signature)
                    .ToArray();
                return new OverloadedFunctionDeclaredType(signatures);
            }
            default:
                return type;
        }
    }

    private DeclaredType? TrySubstituteSyntaxDeclaredType(
        TypeSyntax syntax,
        bool mapSource,
        Dictionary<string, DeclaredType> bindings)
    {
        switch (syntax)
        {
            case ParenthesizedTypeSyntax parenthesized:
                return TrySubstituteSyntaxDeclaredType(parenthesized.Type, mapSource, bindings);
            case TypeReferenceSyntax { TypeName: IdentifierNameSyntax identifier, TypeArguments.Count: 0 }:
                return bindings.TryGetValue(identifier.Value, out var replacement) ? replacement : null;
            case ArrayTypeSyntax array:
            {
                var elementType = TrySubstituteSyntaxDeclaredType(array.ElementType, mapSource, bindings);
                return elementType is null ? null : new ArrayDeclaredType(elementType);
            }
            case UnionTypeSyntax union:
            {
                List<DeclaredType>? substituted = null;
                for (var i = 0; i < union.Types.Count; i++)
                {
                    var member = TrySubstituteSyntaxDeclaredType(union.Types[i], mapSource, bindings);
                    if (member is null)
                    {
                        substituted?.Add(new SyntaxDeclaredType(union.Types[i], mapSource));
                        continue;
                    }

                    if (substituted is null)
                    {
                        substituted = new List<DeclaredType>(union.Types.Count);
                        for (var j = 0; j < i; j++)
                        {
                            substituted.Add(new SyntaxDeclaredType(union.Types[j], mapSource));
                        }
                    }

                    substituted.Add(member);
                }

                if (substituted is null)
                {
                    return null;
                }

                return substituted.Count == 1 ? substituted[0] : new UnionDeclaredType(substituted);
            }
            default:
                return null;
        }
    }

    private DeclaredType InferNewExpressionType(NewExpressionSyntax newExpression, InferenceScope? scope)
    {
        var typeArguments = newExpression.TypeArguments.Count == 0
            ? null
            : newExpression.TypeArguments.ToArray();
        if (newExpression.Expression is IdentifierExpressionSyntax identifier)
        {
            var declaration = ResolveNameDeclaration(CurrentFile(scope), identifier.Value);
            if (declaration?.Declaration.Statement is ClassDeclarationSyntax classDeclaration)
            {
                return new NamedDeclaredType(
                    identifier.Value,
                    classDeclaration,
                    declaration.File,
                    IsClassReference: false,
                    TypeArguments: typeArguments);
            }

            if (declaration?.Declaration.VariableDeclaration is { } variableDeclaration)
            {
                var aliasType = InferBoundVariableType(
                    variableDeclaration,
                    declaration.File,
                    identifier.Value,
                    scope);
                if (ToConstructedInstanceType(aliasType, typeArguments) is { } constructedAliasType)
                {
                    return constructedAliasType;
                }
            }

            return new NamedDeclaredType(identifier.Value);
        }

        if (newExpression.Expression is PropertyAccessExpressionSyntax access)
        {
            if (TryResolveNamespaceClass(access, scope) is { } resolved)
            {
                return new NamedDeclaredType(
                    access.Source.ToString(access.Span),
                    resolved.Declaration.Statement as ClassDeclarationSyntax,
                    resolved.File,
                    IsClassReference: false,
                    TypeArguments: typeArguments);
            }

            if (InferExpressionType(access.Expression, scope) is ModuleNamespaceDeclaredType module &&
                ResolveExportedDeclaration(module.File, access.Name.Value, []) is { } exported &&
                exported.Declaration.Statement is ClassDeclarationSyntax exportedClass)
            {
                return new NamedDeclaredType(
                    access.Name.Value,
                    exportedClass,
                    module.File,
                    IsClassReference: false,
                    TypeArguments: typeArguments);
            }

            return new NamedDeclaredType(access.Source.ToString(access.Span));
        }

        return new KeywordDeclaredType("any");
    }

    private DeclaredType? InferBoundVariableType(
        VariableDeclarationSyntax declaration,
        SourceFileSyntax owner,
        string boundName,
        InferenceScope? outer)
    {
        var variableScope = new InferenceScope
        {
            Parent = outer,
            SourceFile = owner,
        };
        var initializerType = declaration.Initializer is not null
            ? InferExpressionType(declaration.Initializer, variableScope)
            : new KeywordDeclaredType("any");
        if (declaration.Name is IdentifierNameSyntax)
        {
            return initializerType;
        }

        if (declaration.Name is not (ObjectBindingPatternSyntax or ArrayBindingPatternSyntax))
        {
            return null;
        }

        BindBindingPatternLocals(declaration.Name, initializerType, variableScope);
        return variableScope.Locals.TryGetValue(boundName, out var boundType)
            ? boundType
            : null;
    }

    private static DeclaredType? ToConstructedInstanceType(
        DeclaredType? aliasType,
        IReadOnlyList<TypeSyntax>? typeArguments)
    {
        if (aliasType is not NamedDeclaredType
            {
                ClassDeclaration: { } classDeclaration,
                IsClassReference: true,
            } named)
        {
            return null;
        }

        return named with
        {
            Name = classDeclaration.Name?.Value ?? named.Name,
            IsClassReference = false,
            TypeArguments = typeArguments ?? named.TypeArguments,
        };
    }

    private ResolvedDeclaration? TryResolveNamespaceClass(PropertyAccessExpressionSyntax access, InferenceScope? scope)
    {
        if (access.Expression is not IdentifierExpressionSyntax namespaceIdentifier ||
            access.Name is not IdentifierNameSyntax memberName)
        {
            return null;
        }

        var file = CurrentFile(scope);
        var index = GetFileDeclarationIndex(file);
        if (!index.ImportsByName.TryGetValue(namespaceIdentifier.Value, out var binding) ||
            binding.Import.NamespaceImport?.Value != namespaceIdentifier.Value)
        {
            return null;
        }

        var targetFile = ResolveImportedFile(file, binding.Import.ModuleSpecifier);
        return targetFile is null ? null : ResolveExportedDeclaration(targetFile, memberName.Value, []);
    }

    private Dictionary<string, DeclaredType>? BuildTypeArgumentMap(
        IReadOnlyList<TypeParameterSyntax>? parameters,
        IReadOnlyList<TypeSyntax>? arguments,
        SourceFileSyntax? sourceFile,
        IReadOnlyDictionary<string, DeclaredType>? outer)
    {
        if (parameters is null || arguments is null || parameters.Count == 0 || arguments.Count == 0)
        {
            return outer is null ? null : new Dictionary<string, DeclaredType>(outer, StringComparer.Ordinal);
        }

        var map = outer is null
            ? new Dictionary<string, DeclaredType>(StringComparer.Ordinal)
            : new Dictionary<string, DeclaredType>(outer, StringComparer.Ordinal);
        var count = Math.Min(parameters.Count, arguments.Count);
        for (var i = 0; i < count; i++)
        {
            var argumentSyntax = arguments[i];
            var argumentType = SubstituteDeclaredType(
                new SyntaxDeclaredType(argumentSyntax, MapSource: false),
                outer);
            if (argumentType is SyntaxDeclaredType { Syntax: var retainedSyntax } &&
                ReferenceEquals(retainedSyntax, argumentSyntax) &&
                sourceFile is not null &&
                !IsSameSourceFile(sourceFile, _sourceFile))
            {
                argumentType = ConvertExternalDeclarationType(argumentSyntax, sourceFile);
            }

            map[parameters[i].Name.Value] = argumentType;
        }

        return map;
    }

    private DeclaredType SubstituteDeclaredType(
        DeclaredType type,
        IReadOnlyDictionary<string, DeclaredType>? substitutions)
    {
        if (substitutions is not { Count: > 0 })
        {
            return type;
        }

        switch (type)
        {
            case SyntaxDeclaredType syntax:
                switch (syntax.Syntax)
                {
                    case TypeReferenceSyntax
                    {
                        TypeArguments.Count: 0,
                        TypeName: IdentifierNameSyntax identifier,
                    } when substitutions.TryGetValue(identifier.Value, out var mapped):
                        return mapped;
                    case ParenthesizedTypeSyntax parenthesized:
                        return SubstituteDeclaredType(
                            new SyntaxDeclaredType(parenthesized.Type, syntax.MapSource, syntax.Renames),
                            substitutions);
                    case ArrayTypeSyntax array:
                    {
                        var element = SubstituteDeclaredType(
                            new SyntaxDeclaredType(array.ElementType, MapSource: false),
                            substitutions);
                        return element is SyntaxDeclaredType elementSyntax &&
                               ReferenceEquals(elementSyntax.Syntax, array.ElementType)
                            ? syntax
                            : new ArrayDeclaredType(element, array.IsReadonly);
                    }
                    case TupleTypeSyntax tuple:
                    {
                        var elements = tuple.Elements
                            .Select(element => SubstituteDeclaredType(
                                new SyntaxDeclaredType(element, MapSource: false),
                                substitutions))
                            .ToArray();
                        var changed = elements.Where((element, index) =>
                            element is not SyntaxDeclaredType elementSyntax ||
                            !ReferenceEquals(elementSyntax.Syntax, tuple.Elements[index])).Any();
                        return changed ? new TupleDeclaredType(elements) : syntax;
                    }
                    case UnionTypeSyntax union:
                    {
                        var members = union.Types
                            .Select(member => SubstituteDeclaredType(
                                new SyntaxDeclaredType(member, MapSource: false),
                                substitutions))
                            .ToArray();
                        var changed = members.Where((member, index) =>
                            member is not SyntaxDeclaredType memberSyntax ||
                            !ReferenceEquals(memberSyntax.Syntax, union.Types[index])).Any();
                        return changed
                            ? members.Length == 1 ? members[0] : new UnionDeclaredType(members)
                            : syntax;
                    }
                    case IntersectionTypeSyntax intersection:
                    {
                        var members = intersection.Types
                            .Select(member => SubstituteDeclaredType(
                                new SyntaxDeclaredType(member, MapSource: false),
                                substitutions))
                            .ToArray();
                        var changed = members.Where((member, index) =>
                            member is not SyntaxDeclaredType memberSyntax ||
                            !ReferenceEquals(memberSyntax.Syntax, intersection.Types[index])).Any();
                        return changed
                            ? members.Length == 1 ? members[0] : new IntersectionDeclaredType(members)
                            : syntax;
                    }
                    case ObjectTypeSyntax objectSyntax:
                    {
                        var properties = new List<DeclaredProperty>();
                        foreach (var member in objectSyntax.Members)
                        {
                            switch (member)
                            {
                                case PropertySignatureSyntax property:
                                    var propertyType = property.Type is null
                                        ? new KeywordDeclaredType("any")
                                        : SubstituteDeclaredType(
                                            new SyntaxDeclaredType(property.Type, MapSource: false),
                                            substitutions);
                                    properties.Add(new DeclaredProperty(
                                        GetPropertyNameText(property.Name),
                                        property.IsOptional,
                                        property.IsOptional ? WithOptionalUndefined(propertyType) : propertyType));
                                    break;
                                case MethodSignatureSyntax method:
                                    var methodType = SubstituteDeclaredType(CreateMethodDeclaredType(method), substitutions);
                                    properties.Add(new DeclaredProperty(
                                        GetPropertyNameText(method.Name),
                                        Optional: false,
                                        Type: methodType,
                                        IsMethod: true));
                                    break;
                                case IndexSignatureSyntax index when index.KeyType is KeywordTypeSyntax keyword:
                                    var indexType = SubstituteDeclaredType(
                                        new SyntaxDeclaredType(index.ValueType, MapSource: false),
                                        substitutions);
                                    properties.Add(new DeclaredProperty(
                                        keyword.Kind == SyntaxKind.NumberType ? "[x: number]" : "[x: string]",
                                        Optional: false,
                                        Type: indexType));
                                    break;
                            }
                        }

                        return new ObjectDeclaredType(properties);
                    }
                    default:
                        return syntax;
                }
            case NamedDeclaredType
            {
                ClassDeclaration: null,
                Interface: null,
                TypeAlias: null,
                Module: null,
                TypeArguments: null,
            } named when substitutions.TryGetValue(named.Name, out var mappedNamed):
                return mappedNamed;
            case ArrayDeclaredType array:
            {
                var element = SubstituteDeclaredType(array.ElementType, substitutions);
                return ReferenceEquals(element, array.ElementType)
                    ? array
                    : new ArrayDeclaredType(element, array.IsReadonly);
            }
            case TupleDeclaredType tuple:
            {
                var types = tuple.Types.Select(member => SubstituteDeclaredType(member, substitutions)).ToArray();
                return types.Where((member, index) => !ReferenceEquals(member, tuple.Types[index])).Any()
                    ? new TupleDeclaredType(types, tuple.OptionalElements)
                    : tuple;
            }
            case ObjectDeclaredType objectType:
            {
                var changed = false;
                var properties = objectType.Properties.Select(property =>
                {
                    var propertyType = SubstituteDeclaredType(property.Type, substitutions);
                    if (ReferenceEquals(propertyType, property.Type))
                    {
                        return property;
                    }

                    changed = true;
                    return property with { Type = propertyType };
                }).ToArray();
                return changed ? new ObjectDeclaredType(properties) : objectType;
            }
            case UnionDeclaredType union:
            {
                var types = union.Types.Select(member => SubstituteDeclaredType(member, substitutions)).ToArray();
                return types.Where((member, index) => !ReferenceEquals(member, union.Types[index])).Any()
                    ? new UnionDeclaredType(types)
                    : union;
            }
            case IntersectionDeclaredType intersection:
            {
                var types = intersection.Types.Select(member => SubstituteDeclaredType(member, substitutions)).ToArray();
                return types.Where((member, index) => !ReferenceEquals(member, intersection.Types[index])).Any()
                    ? new IntersectionDeclaredType(types)
                    : intersection;
            }
            case PromiseDeclaredType promise:
            {
                var element = SubstituteDeclaredType(promise.ElementType, substitutions);
                return ReferenceEquals(element, promise.ElementType) ? promise : new PromiseDeclaredType(element);
            }
            case FunctionDeclaredType function:
            {
                var returnType = SubstituteDeclaredType(function.ReturnType, substitutions);
                DeclaredType?[]? parameterTypes = null;
                var parameterTypesChanged = false;
                for (var i = 0; i < function.Parameters.Count; i++)
                {
                    DeclaredType? original = function.ParameterTypes is { } existing && i < existing.Count
                        ? existing[i]
                        : function.Parameters[i].Type is { } parameterSyntax
                            ? new SyntaxDeclaredType(parameterSyntax, MapSource: false)
                            : null;
                    if (original is null)
                    {
                        continue;
                    }

                    var substituted = SubstituteDeclaredType(original, substitutions);
                    if (ReferenceEquals(substituted, original))
                    {
                        continue;
                    }

                    if (parameterTypes is null)
                    {
                        parameterTypes = new DeclaredType?[function.Parameters.Count];
                        if (function.ParameterTypes is { } existingTypes)
                        {
                            for (var j = 0; j < existingTypes.Count && j < parameterTypes.Length; j++)
                            {
                                parameterTypes[j] = existingTypes[j];
                            }
                        }
                    }

                    parameterTypes[i] = substituted;
                    parameterTypesChanged = true;
                }

                if (ReferenceEquals(returnType, function.ReturnType) && !parameterTypesChanged)
                {
                    return function;
                }

                return function with
                {
                    ReturnType = returnType,
                    ParameterTypes = parameterTypes ?? function.ParameterTypes,
                };
            }
            case OverloadedFunctionDeclaredType overloaded:
            {
                var signatures = overloaded.Signatures
                    .Select(signature => (FunctionDeclaredType)SubstituteDeclaredType(signature, substitutions))
                    .ToArray();
                return signatures.Where((signature, index) => !ReferenceEquals(signature, overloaded.Signatures[index])).Any()
                    ? new OverloadedFunctionDeclaredType(signatures)
                    : overloaded;
            }
            default:
                return type;
        }
    }

    private DeclaredType? TryGetMemberType(
        DeclaredType receiverType,
        string name,
        InferenceScope? scope,
        IReadOnlyDictionary<string, DeclaredType>? substitutions = null)
    {
        if (TryGetBuiltinPrimitiveMemberType(receiverType, name, out var builtinMemberType))
        {
            return builtinMemberType;
        }

        receiverType = SubstituteDeclaredType(receiverType, substitutions);

        switch (receiverType)
        {
            case KeywordDeclaredType { Keyword: "string" } when name == "length":
                return new KeywordDeclaredType("number");
            case ArrayDeclaredType or TupleDeclaredType when name == "length":
                return new KeywordDeclaredType("number");
            case ModuleNamespaceDeclaredType module:
            {
                var resolved = ResolveExportedDeclaration(module.File, name, []);
                return resolved is null ? null : ResolveExportedMemberType(resolved);
            }
            case NamedDeclaredType { ClassDeclaration: not null } named:
            {
                var memberMap = BuildTypeArgumentMap(
                    named.ClassDeclaration.TypeParameters,
                    named.TypeArguments,
                    named.SourceFile ?? CurrentFile(scope),
                    substitutions);
                return TryGetClassMemberType(
                    named.ClassDeclaration,
                    named.SourceFile ?? CurrentFile(scope),
                    name,
                    named.IsClassReference,
                    out var classMember)
                    ? SubstituteDeclaredType(classMember, memberMap)
                    : null;
            }
            case NamedDeclaredType { Interface: not null } named when named.SourceFile is not null:
            {
                var memberMap = BuildTypeArgumentMap(
                    named.Interface.TypeParameters,
                    named.TypeArguments,
                    named.SourceFile,
                    substitutions);
                var member = TryGetInterfaceMemberType(named.Interface, named.SourceFile, name, []);
                return member is null ? null : SubstituteDeclaredType(member, memberMap);
            }
            case NamedDeclaredType { Module: not null } named when named.SourceFile is not null:
            {
                var resolved = ResolveNamespaceMemberDeclaration(named.SourceFile, named.Name, name);
                return resolved is null ? null : ResolveExportedMemberType(resolved);
            }
            case ObjectDeclaredType objectType:
                var declaredProperty = objectType.Properties
                    .FirstOrDefault(property => string.Equals(property.Name, name, StringComparison.Ordinal));
                return declaredProperty is null
                    ? null
                    : declaredProperty.Optional
                        ? WithOptionalUndefined(declaredProperty.Type)
                        : declaredProperty.Type;
            case NamedDeclaredType named when named.TypeAlias?.Type is ObjectTypeSyntax aliasObject:
            {
                var memberMap = BuildTypeArgumentMap(
                    named.TypeAlias.TypeParameters,
                    named.TypeArguments,
                    named.SourceFile,
                    substitutions);
                foreach (var member in aliasObject.Members)
                {
                    if (member is PropertySignatureSyntax property && NameMatches(property.Name, name))
                    {
                        if (property.Type is null)
                        {
                            return new KeywordDeclaredType("any");
                        }

                        var propertyType = named.SourceFile is not null
                            ? ConvertExternalDeclarationType(property.Type, named.SourceFile)
                            : new SyntaxDeclaredType(property.Type, MapSource: false);
                        propertyType = SubstituteDeclaredType(propertyType, memberMap);
                        return property.IsOptional ? WithOptionalUndefined(propertyType) : propertyType;
                    }
                }

                var methodSignatures = aliasObject.Members
                    .OfType<MethodSignatureSyntax>()
                    .Where(method => NameMatches(method.Name, name))
                    .Select(CreateMethodDeclaredType)
                    .ToArray();
                if (methodSignatures.Length == 1)
                {
                    return SubstituteDeclaredType(methodSignatures[0], memberMap);
                }

                if (methodSignatures.Length > 1)
                {
                    return SubstituteDeclaredType(new OverloadedFunctionDeclaredType(methodSignatures), memberMap);
                }

                return null;
            }
            case UnionDeclaredType union:
            {
                var members = new List<DeclaredType>();
                foreach (var constituent in union.Types)
                {
                    var member = TryGetMemberType(constituent, name, scope, substitutions);
                    if (member is null)
                    {
                        return null;
                    }

                    members.Add(member);
                }

                return members.Count == 0 ? null : CombineTypes(members);
            }
            case SyntaxDeclaredType syntax:
                return TryGetSyntaxMemberType(syntax.Syntax, name, scope, substitutions);
        }

        return null;
    }

    private static string? GetPrimitiveMemberOwner(DeclaredType type) => type switch
    {
        KeywordDeclaredType primitive => primitive.Keyword,
        SyntaxDeclaredType { Syntax: KeywordTypeSyntax keyword } => keyword.Keyword switch
        {
            SyntaxKind.StringKeyword => "string",
            SyntaxKind.NumberKeyword => "number",
            SyntaxKind.BigIntKeyword => "bigint",
            SyntaxKind.BooleanKeyword => "boolean",
            _ => null,
        },
        _ => null,
    };

    private static bool TryGetBuiltinPrimitiveMemberType(
        DeclaredType receiverType,
        string name,
        out DeclaredType memberType)
    {
        var owner = GetPrimitiveMemberOwner(receiverType);
        DeclaredType? returnType = owner switch
        {
            "number" when name is "toFixed" or "toExponential" or "toPrecision" or "toString" or "toLocaleString" =>
                new KeywordDeclaredType("string"),
            "number" when name is "valueOf" => new KeywordDeclaredType("number"),
            "string" when name is
                "toUpperCase" or "toLowerCase" or "toLocaleUpperCase" or "toLocaleLowerCase" or
                "trim" or "trimStart" or "trimEnd" or "slice" or "substring" or "substr" or
                "charAt" or "at" or "concat" or "repeat" or "padStart" or "padEnd" or
                "replace" or "replaceAll" or "normalize" => new KeywordDeclaredType("string"),
            "string" when name is "startsWith" or "endsWith" or "includes" =>
                new KeywordDeclaredType("boolean"),
            "string" when name is "indexOf" or "lastIndexOf" or "charCodeAt" or "codePointAt" or "localeCompare" or "search" =>
                new KeywordDeclaredType("number"),
            "string" when name == "split" => new ArrayDeclaredType(new KeywordDeclaredType("string")),
            "bigint" when name is "toString" or "toLocaleString" => new KeywordDeclaredType("string"),
            "bigint" when name == "valueOf" => new KeywordDeclaredType("bigint"),
            "boolean" when name is "toString" or "toLocaleString" => new KeywordDeclaredType("string"),
            "boolean" when name == "valueOf" => new KeywordDeclaredType("boolean"),
            _ => null,
        };
        if (returnType is null)
        {
            memberType = null!;
            return false;
        }

        memberType = new FunctionDeclaredType([], [], returnType);
        return true;
    }

    private DeclaredType ResolveExportedMemberType(ResolvedDeclaration resolved)
    {
        var scope = new InferenceScope { SourceFile = resolved.File };
        return resolved.Declaration.Statement switch
        {
            VariableStatementSyntax variable when resolved.Declaration.VariableDeclaration is not null =>
                InferVariableDeclarationType(resolved.Declaration.VariableDeclaration, scope),
            FunctionDeclarationSyntax function => new FunctionDeclaredType(
                function.TypeParameters,
                function.Parameters,
                InferFunctionReturnType(function, scope)),
            ClassDeclarationSyntax classDeclaration => new NamedDeclaredType(
                resolved.Declaration.Name,
                classDeclaration,
                resolved.File,
                IsClassReference: true),
            InterfaceDeclarationSyntax interfaceDeclaration => new NamedDeclaredType(
                resolved.Declaration.Name,
                SourceFile: resolved.File,
                Interface: interfaceDeclaration),
            TypeAliasDeclarationSyntax typeAlias => new NamedDeclaredType(
                resolved.Declaration.Name,
                SourceFile: resolved.File,
                TypeAlias: typeAlias),
            ModuleDeclarationSyntax moduleDeclaration => new NamedDeclaredType(
                resolved.Declaration.Name,
                SourceFile: resolved.File,
                Module: moduleDeclaration),
            _ => new NamedDeclaredType(resolved.Declaration.Name, SourceFile: resolved.File),
        };
    }

    private DeclaredType? TryGetSyntaxMemberType(
        TypeSyntax type,
        string name,
        InferenceScope? scope,
        IReadOnlyDictionary<string, DeclaredType>? substitutions = null)
    {
        if (substitutions is { Count: > 0 })
        {
            var substituted = SubstituteDeclaredType(new SyntaxDeclaredType(type, MapSource: false), substitutions);
            if (substituted is not SyntaxDeclaredType substitutedSyntax ||
                !ReferenceEquals(substitutedSyntax.Syntax, type))
            {
                return TryGetMemberType(substituted, name, scope);
            }
        }

        switch (type)
        {
            case ParenthesizedTypeSyntax parenthesized:
                return TryGetSyntaxMemberType(parenthesized.Type, name, scope);
            case TypeOperatorSyntax { OperatorToken: SyntaxKind.ReadonlyKeyword, Type: var operand }:
                return TryGetSyntaxMemberType(operand, name, scope);
            case ArrayTypeSyntax when name == "length":
            case TupleTypeSyntax when name == "length":
            case KeywordTypeSyntax { Kind: SyntaxKind.StringType } when name == "length":
                return new KeywordDeclaredType("number");
            case UnionTypeSyntax union:
            {
                var members = new List<DeclaredType>();
                foreach (var memberSyntax in union.Types)
                {
                    var memberType = new SyntaxDeclaredType(memberSyntax, MapSource: false);
                    if (IsNullishDeclaredType(memberType))
                    {
                        continue;
                    }

                    var member = TryGetMemberType(memberType, name, scope, substitutions);
                    if (member is null)
                    {
                        return null;
                    }

                    members.Add(member);
                }

                return members.Count == 0 ? null : CombineTypes(members);
            }
            case IntersectionTypeSyntax intersection:
            {
                var members = new List<DeclaredType>();
                foreach (var memberSyntax in intersection.Types)
                {
                    if (TryGetMemberType(
                            new SyntaxDeclaredType(memberSyntax, MapSource: false),
                            name,
                            scope,
                            substitutions) is { } member)
                    {
                        members.Add(member);
                    }
                }

                return members.Count == 0 ? null : CombineTypes(members);
            }
            case ObjectTypeSyntax objectType:
                return TryGetObjectTypeMemberType(objectType, name);
            case TypeReferenceSyntax reference when reference.TypeName is IdentifierNameSyntax identifier:
                var declaration = ResolveNameDeclaration(CurrentFile(scope), identifier.Value);
                if (declaration?.Declaration.Statement is InterfaceDeclarationSyntax interfaceDeclaration)
                {
                    var memberMap = BuildTypeArgumentMap(
                        interfaceDeclaration.TypeParameters,
                        reference.TypeArguments,
                        declaration.File,
                        substitutions);
                    var member = TryGetInterfaceMemberType(interfaceDeclaration, declaration.File, name, []);
                    return member is null ? null : SubstituteDeclaredType(member, memberMap);
                }

                if (declaration?.Declaration.Statement is ClassDeclarationSyntax classDeclaration)
                {
                    var memberMap = BuildTypeArgumentMap(
                        classDeclaration.TypeParameters,
                        reference.TypeArguments,
                        declaration.File,
                        substitutions);
                    return TryGetClassMemberType(classDeclaration, declaration.File, name, isStatic: false, out var classMember)
                        ? SubstituteDeclaredType(classMember, memberMap)
                        : null;
                }

                if (declaration?.Declaration.Statement is TypeAliasDeclarationSyntax alias)
                {
                    var memberMap = BuildTypeArgumentMap(
                        alias.TypeParameters,
                        reference.TypeArguments,
                        declaration.File,
                        substitutions);
                    return TryGetSyntaxMemberType(
                        alias.Type,
                        name,
                        new InferenceScope { SourceFile = declaration.File },
                        memberMap);
                }

                return null;
        }

        return null;
    }

    private DeclaredType? TryGetObjectTypeMemberType(ObjectTypeSyntax objectType, string name)
    {
        List<FunctionDeclaredType>? methods = null;
        foreach (var member in objectType.Members)
        {
            switch (member)
            {
                case PropertySignatureSyntax property when NameMatches(property.Name, name):
                    DeclaredType propertyType = property.Type is not null
                        ? new SyntaxDeclaredType(property.Type, MapSource: false)
                        : new KeywordDeclaredType("any");
                    return property.IsOptional ? WithOptionalUndefined(propertyType) : propertyType;
                case MethodSignatureSyntax method when NameMatches(method.Name, name):
                    (methods ??= []).Add(CreateMethodDeclaredType(method));
                    break;
            }
        }

        if (methods is null)
        {
            return null;
        }

        return methods.Count == 1 ? methods[0] : new OverloadedFunctionDeclaredType(methods);
    }

    private DeclaredType? TryGetInterfaceMemberType(
        InterfaceDeclarationSyntax declaration,
        SourceFileSyntax file,
        string name,
        HashSet<InterfaceDeclarationSyntax> visited)
    {
        if (!visited.Add(declaration))
        {
            return null;
        }

        List<FunctionDeclaredType>? methods = null;
        foreach (var member in declaration.Members)
        {
            switch (member)
            {
                case PropertySignatureSyntax property when NameMatches(property.Name, name):
                    var propertyType = property.Type is not null
                        ? _sourceFile is not null && !IsSameSourceFile(file, _sourceFile)
                            ? ConvertExternalDeclarationType(property.Type, file)
                            : new SyntaxDeclaredType(property.Type, MapSource: false)
                        : new KeywordDeclaredType("any");
                    return property.IsOptional ? WithOptionalUndefined(propertyType) : propertyType;
                case MethodSignatureSyntax method when NameMatches(method.Name, name):
                    (methods ??= []).Add(CreateMethodDeclaredType(method));
                    break;
            }
        }

        if (methods is not null)
        {
            return methods.Count == 1 ? methods[0] : new OverloadedFunctionDeclaredType(methods);
        }

        foreach (var extension in declaration.Extends)
        {
            if (extension is TypeReferenceSyntax { TypeName: IdentifierNameSyntax baseName })
            {
                var resolved = ResolveNameDeclaration(file, baseName.Value);
                if (resolved?.Declaration.Statement is InterfaceDeclarationSyntax baseInterface &&
                    TryGetInterfaceMemberType(baseInterface, resolved.File, name, visited) is { } inherited)
                {
                    return inherited;
                }
            }
        }

        return null;
    }

    private bool TryGetClassMemberType(
        ClassDeclarationSyntax classDeclaration,
        SourceFileSyntax file,
        string name,
        bool isStatic,
        out DeclaredType type)
    {
        var key = (classDeclaration, name, isStatic);
        if (_classMemberTypeCache.TryGetValue(key, out type!))
        {
            return true;
        }

        if (!_inferringClassMembers.Add(key))
        {
            type = new KeywordDeclaredType("any");
            return true;
        }

        try
        {
            var classScope = new InferenceScope
            {
                ClassDeclaration = classDeclaration,
                SourceFile = file,
            };

            List<MethodDeclarationSyntax>? matchingMethods = null;
            foreach (var member in classDeclaration.Members)
            {
                switch (member)
                {
                    case PropertyDeclarationSyntax property when
                        !IsPrivateIdentifierName(property.Name) &&
                        NameMatches(property.Name, name) &&
                        ((property.Modifiers & SyntaxModifiers.Static) != 0) == isStatic:
                        type = property.Type is not null
                            ? new SyntaxDeclaredType(property.Type)
                            : property.Initializer is not null
                                ? InferExpressionType(property.Initializer, classScope)
                                : new KeywordDeclaredType("any");
                        _classMemberTypeCache[key] = type;
                        return true;
                    case MethodDeclarationSyntax method when
                        !IsPrivateIdentifierName(method.Name) &&
                        NameMatches(method.Name, name) &&
                        ((method.Modifiers & SyntaxModifiers.Static) != 0) == isStatic:
                        (matchingMethods ??= []).Add(method);
                        break;
                    case GetAccessorDeclarationSyntax getter when
                        !IsPrivateIdentifierName(getter.Name) &&
                        NameMatches(getter.Name, name) &&
                        ((getter.Modifiers & SyntaxModifiers.Static) != 0) == isStatic:
                        type = InferGetterReturnType(classDeclaration, getter, classScope);
                        _classMemberTypeCache[key] = type;
                        return true;
                    case ConstructorDeclarationSyntax constructor when !isStatic:
                        foreach (var parameter in constructor.Parameters)
                        {
                            if (parameter.Name is IdentifierNameSyntax parameterName &&
                                parameterName.Value == name &&
                                (parameter.Modifiers & (SyntaxModifiers.Public | SyntaxModifiers.Private | SyntaxModifiers.Protected | SyntaxModifiers.Readonly)) != 0)
                            {
                                type = parameter.Type is not null
                                    ? new SyntaxDeclaredType(parameter.Type)
                                    : parameter.Initializer is not null
                                        ? InferExpressionType(parameter.Initializer, classScope)
                                        : new KeywordDeclaredType("any");
                                _classMemberTypeCache[key] = type;
                                return true;
                            }
                        }

                        break;
                }
            }

            if (matchingMethods is not null)
            {
                var overloads = matchingMethods.Where(static method => method.Body is null).ToArray();
                var overloadDeclarations = overloads.Length > 0 ? overloads : matchingMethods.ToArray();
                var signatures = overloadDeclarations
                    .Select(method => new FunctionDeclaredType(
                        method.TypeParameters,
                        method.Parameters,
                        InferMethodReturnType(method, classScope)))
                    .ToArray();
                type = signatures.Length == 1
                    ? signatures[0]
                    : new OverloadedFunctionDeclaredType(signatures);
                _classMemberTypeCache[key] = type;
                return true;
            }

            foreach (var clause in classDeclaration.HeritageClauses)
            {
                if (clause.Token != SyntaxKind.ExtendsKeyword)
                {
                    continue;
                }

                foreach (var baseType in clause.Types)
                {
                    if (baseType.Expression is IdentifierExpressionSyntax baseName)
                    {
                        var resolved = ResolveNameDeclaration(file, baseName.Value);
                        if (resolved?.Declaration.Statement is ClassDeclarationSyntax baseClass &&
                            TryGetClassMemberType(baseClass, resolved.File, name, isStatic, out type))
                        {
                            _classMemberTypeCache[key] = type;
                            return true;
                        }
                    }
                }
            }

            type = null!;
            return false;
        }
        finally
        {
            _inferringClassMembers.Remove(key);
        }
    }

    private static bool NameMatches(NameSyntax name, string expected) =>
        string.Equals(GetPropertyNameText(name), expected, StringComparison.Ordinal);

    private static FunctionDeclaredType CreateMethodDeclaredType(MethodSignatureSyntax method) =>
        new(
            method.TypeParameters,
            method.Parameters,
            method.ReturnType is not null
                ? new SyntaxDeclaredType(method.ReturnType, MapSource: false)
                : new KeywordDeclaredType("any"));

    private DeclaredType WithOptionalUndefined(DeclaredType type) =>
        _strictNullChecks && !IsNullishDeclaredType(type)
            ? CombineTypes(
            [
                type,
                new KeywordDeclaredType("undefined"),
            ])
            : type;

    private FileDeclarationIndex GetFileDeclarationIndex(SourceFileSyntax file)
    {
        if (_fileIndexCache.TryGetValue(file, out var cached))
        {
            return cached;
        }

        var index = new FileDeclarationIndex();
        foreach (var statement in file.Statements)
        {
            switch (statement)
            {
                case InterfaceDeclarationSyntax declaration:
                    AddIndexedDeclaration(index.DeclarationsByName, declaration.Name.Value, statement);
                    break;
                case TypeAliasDeclarationSyntax declaration:
                    AddIndexedDeclaration(index.DeclarationsByName, declaration.Name.Value, statement);
                    break;
                case ClassDeclarationSyntax declaration when declaration.Name is not null:
                    AddIndexedDeclaration(index.DeclarationsByName, declaration.Name.Value, statement);
                    break;
                case EnumDeclarationSyntax declaration:
                    AddIndexedDeclaration(index.DeclarationsByName, declaration.Name.Value, statement);
                    break;
                case FunctionDeclarationSyntax declaration when declaration.Name.Span.Length > 0:
                    AddIndexedDeclaration(index.DeclarationsByName, declaration.Name.Value, statement);
                    break;
                case VariableStatementSyntax declaration:
                    foreach (var variable in declaration.DeclarationList.Declarations)
                    {
                        if (variable.Name is IdentifierNameSyntax identifier)
                        {
                            AddIndexedDeclaration(index.DeclarationsByName, identifier.Value, statement, variable);
                        }
                        else
                        {
                            foreach (var bindingName in EnumerateDeclarationBindingNames(variable.Name))
                            {
                                AddIndexedDeclaration(index.DeclarationsByName, bindingName, statement, variable);
                            }
                        }
                    }

                    break;
                case ModuleDeclarationSyntax declaration when declaration.Name is IdentifierNameSyntax identifier:
                    AddIndexedDeclaration(index.DeclarationsByName, identifier.Value, statement);
                    break;
                case ImportEqualsDeclarationSyntax declaration:
                    AddIndexedDeclaration(index.DeclarationsByName, declaration.Name.Value, statement);
                    break;
                case ImportDeclarationSyntax import:
                    AddImportBindings(index.ImportsByName, import);
                    break;
            }
        }

        foreach (var statement in file.Statements)
        {
            var modifiers = GetModifiers(statement);
            if (modifiers is null || (modifiers.Value & SyntaxModifiers.Export) == 0)
            {
                continue;
            }

            foreach (var name in GetDeclarationNames(statement))
            {
                if (!index.DeclarationsByName.TryGetValue(name, out var entries))
                {
                    continue;
                }

                AddExportedDeclarations(index.ExportedDeclarationsByName, name, entries, file);
                if ((modifiers.Value & SyntaxModifiers.Default) != 0)
                {
                    AddExportedDeclarations(index.ExportedDeclarationsByName, "default", entries, file);
                }
            }
        }

        foreach (var statement in file.Statements)
        {
            switch (statement)
            {
                case ExportDeclarationSyntax exportDeclaration when exportDeclaration.ModuleSpecifier is null:
                    foreach (var specifier in exportDeclaration.NamedExports)
                    {
                        var localName = specifier.LocalName.Value;
                        var exportedName = specifier.ExportedName.Value;
                        if (index.DeclarationsByName.TryGetValue(localName, out var localEntries))
                        {
                            AddExportedDeclarations(index.ExportedDeclarationsByName, exportedName, localEntries, file);
                        }
                        else
                        {
                            index.LocalExportAliases[exportedName] = localName;
                        }
                    }

                    break;
                case ExportAssignmentSyntax { IsExportEquals: false, Expression: IdentifierExpressionSyntax defaultIdentifier }:
                    if (index.DeclarationsByName.TryGetValue(defaultIdentifier.Value, out var defaultEntries))
                    {
                        AddExportedDeclarations(index.ExportedDeclarationsByName, "default", defaultEntries, file);
                    }

                    break;
                case ExportDeclarationSyntax exportDeclaration when exportDeclaration.ModuleSpecifier is not null:
                    if (exportDeclaration.NamedExports.Count == 0 && exportDeclaration.NamespaceExport is null)
                    {
                        index.Reexports.Add(new ReexportBinding(exportDeclaration.ModuleSpecifier, "*", "*"));
                    }
                    else
                    {
                        foreach (var specifier in exportDeclaration.NamedExports)
                        {
                            index.Reexports.Add(new ReexportBinding(
                                exportDeclaration.ModuleSpecifier,
                                specifier.LocalName.Value,
                                specifier.ExportedName.Value));
                        }
                    }

                    break;
            }
        }

        _fileIndexCache[file] = index;
        return index;
    }

    private static void AddIndexedDeclaration(
        Dictionary<string, List<IndexedDeclaration>> map,
        string name,
        StatementSyntax statement,
        VariableDeclarationSyntax? variableDeclaration = null)
    {
        if (!map.TryGetValue(name, out var entries))
        {
            entries = new List<IndexedDeclaration>(1);
            map[name] = entries;
        }

        entries.Add(new IndexedDeclaration(name, statement, variableDeclaration));
    }

    private static void AddExportedDeclarations(
        Dictionary<string, List<ResolvedDeclaration>> map,
        string name,
        List<IndexedDeclaration> entries,
        SourceFileSyntax file)
    {
        if (!map.TryGetValue(name, out var resolved))
        {
            resolved = [];
            map[name] = resolved;
        }

        foreach (var entry in entries)
        {
            resolved.Add(new ResolvedDeclaration(entry, file));
        }
    }

    private static void AddImportBindings(Dictionary<string, ImportBinding> map, ImportDeclarationSyntax import)
    {
        if (import.DefaultImport is not null)
        {
            map[import.DefaultImport.Value] = new ImportBinding(import, import.DefaultImport.Value);
        }

        if (import.NamespaceImport is not null)
        {
            map[import.NamespaceImport.Value] = new ImportBinding(import, import.NamespaceImport.Value);
        }

        foreach (var specifier in import.NamedImports)
        {
            map[specifier.LocalName.Value] = new ImportBinding(import, specifier.LocalName.Value);
        }
    }

    private static IEnumerable<string> EnumerateDeclarationBindingNames(NameSyntax name)
    {
        switch (name)
        {
            case IdentifierNameSyntax identifier when identifier.Value.Length > 0:
                yield return identifier.Value;
                break;
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    foreach (var boundName in EnumerateDeclarationBindingNames(element.Name))
                    {
                        yield return boundName;
                    }
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    foreach (var boundName in EnumerateDeclarationBindingNames(element.Name))
                    {
                        yield return boundName;
                    }
                }

                break;
        }
    }

    private ResolvedDeclaration? ResolveNameDeclaration(SourceFileSyntax file, string name)
    {
        var index = GetFileDeclarationIndex(file);
        if (index.ImportsByName.TryGetValue(name, out var binding))
        {
            var importedName = GetImportedName(binding, name);
            if (importedName is null)
            {
                return null;
            }

            var targetFile = ResolveImportedFile(file, binding.Import.ModuleSpecifier);
            return targetFile is null ? null : ResolveExportedDeclaration(targetFile, importedName, []);
        }

        if (index.DeclarationsByName.TryGetValue(name, out var entries) && entries.Count > 0)
        {
            return new ResolvedDeclaration(entries[0], file);
        }

        return null;
    }

    private static string? GetImportedName(ImportBinding binding, string localName)
    {
        if (binding.Import.DefaultImport?.Value == localName)
        {
            return "default";
        }

        if (binding.Import.NamespaceImport?.Value == localName)
        {
            return null;
        }

        foreach (var specifier in binding.Import.NamedImports)
        {
            if (specifier.LocalName.Value == localName)
            {
                return specifier.ImportedName.Value;
            }
        }

        return localName;
    }

    private ResolvedDeclaration? ResolveExportedDeclaration(
        SourceFileSyntax file,
        string exportedName,
        HashSet<(SourceFileSyntax File, string Name)> visited)
    {
        if (!visited.Add((file, exportedName)))
        {
            return null;
        }

        var index = GetFileDeclarationIndex(file);
        if (index.ExportedDeclarationsByName.TryGetValue(exportedName, out var entries) && entries.Count > 0)
        {
            return entries[0];
        }

        if (index.LocalExportAliases.TryGetValue(exportedName, out var localName))
        {
            if (index.ImportsByName.TryGetValue(localName, out var importBinding))
            {
                var importedName = GetImportedName(importBinding, localName);
                if (importedName is not null)
                {
                    var targetFile = ResolveImportedFile(file, importBinding.Import.ModuleSpecifier);
                    if (targetFile is not null && ResolveExportedDeclaration(targetFile, importedName, visited) is { } resolvedImport)
                    {
                        return resolvedImport;
                    }
                }
            }

            if (index.DeclarationsByName.TryGetValue(localName, out var localEntries) && localEntries.Count > 0)
            {
                return new ResolvedDeclaration(localEntries[0], file);
            }
        }

        foreach (var reexport in index.Reexports)
        {
            if (reexport.ExportedName != exportedName && reexport.ExportedName != "*")
            {
                continue;
            }

            var targetFile = ResolveImportedFile(file, reexport.ModuleSpecifier);
            if (targetFile is null)
            {
                continue;
            }

            var importedName = reexport.ImportedName == "*" ? exportedName : reexport.ImportedName;
            if (ResolveExportedDeclaration(targetFile, importedName, visited) is { } resolved)
            {
                return resolved;
            }
        }

        // `export = Ns` makes the members of the local namespace Ns the module's
        // exports for declaration-level type reference resolution.
        foreach (var statement in file.Statements)
        {
            if (statement is ExportAssignmentSyntax
                {
                    IsExportEquals: true,
                    Expression: IdentifierExpressionSyntax exportEqualsIdentifier,
                } &&
                ResolveNamespaceMemberDeclaration(file, exportEqualsIdentifier.Value, exportedName) is { } namespaceMember)
            {
                return namespaceMember;
            }
        }

        return null;
    }

    private static ResolvedDeclaration? ResolveNamespaceMemberDeclaration(
        SourceFileSyntax file,
        string namespaceName,
        string memberName)
    {
        foreach (var statement in file.Statements)
        {
            if (statement is not ModuleDeclarationSyntax
                {
                    Name: IdentifierNameSyntax identifier,
                    ModuleBlock: { } block,
                } ||
                identifier.Value != namespaceName)
            {
                continue;
            }

            foreach (var member in block.Statements)
            {
                switch (member)
                {
                    case InterfaceDeclarationSyntax interfaceDeclaration when interfaceDeclaration.Name.Value == memberName:
                    case TypeAliasDeclarationSyntax typeAlias when typeAlias.Name.Value == memberName:
                    case ClassDeclarationSyntax classDeclaration when classDeclaration.Name?.Value == memberName:
                    case EnumDeclarationSyntax enumDeclaration when enumDeclaration.Name.Value == memberName:
                    case FunctionDeclarationSyntax functionDeclaration when functionDeclaration.Name.Value == memberName:
                    case ModuleDeclarationSyntax { Name: IdentifierNameSyntax nestedName } when nestedName.Value == memberName:
                        return new ResolvedDeclaration(new IndexedDeclaration(memberName, member), file);
                    case VariableStatementSyntax variableStatement:
                        foreach (var declaration in variableStatement.DeclarationList.Declarations)
                        {
                            if (declaration.Name is IdentifierNameSyntax variableName &&
                                variableName.Value == memberName)
                            {
                                return new ResolvedDeclaration(
                                    new IndexedDeclaration(memberName, member, declaration),
                                    file);
                            }
                        }

                        break;
                }
            }
        }

        return null;
    }

    private SourceFileSyntax? ResolveImportedFile(SourceFileSyntax fromFile, string moduleSpecifier)
    {
        var specifier = UnquoteModuleSpecifier(moduleSpecifier);
        if (string.IsNullOrEmpty(specifier) || _projectFilesByPath.Count == 0)
        {
            return null;
        }

        try
        {
            var resolved = _moduleResolver.Resolve(fromFile.Source.FilePath, specifier);
            if (resolved is not null &&
                _projectFilesByPath.TryGetValue(NormalizeProjectPathCached(resolved.FilePath), out var resolvedFile))
            {
                return resolvedFile;
            }
        }
        catch
        {
            // Fall through to the exact-path lookup for synthetic projects.
        }

        if (!specifier.StartsWith('.') && !Path.IsPathRooted(specifier))
        {
            return null;
        }

        var baseDirectory = Path.GetDirectoryName(fromFile.Source.FilePath);
        if (string.IsNullOrEmpty(baseDirectory))
        {
            baseDirectory = ".";
        }

        string combined;
        try
        {
            combined = Path.GetFullPath(Path.Combine(baseDirectory, specifier));
        }
        catch
        {
            return null;
        }

        var candidates = new List<string> { combined };
        var extension = Path.GetExtension(combined);
        if (extension.Length > 0)
        {
            var replacement = extension.ToLowerInvariant() switch
            {
                ".js" => ".ts",
                ".jsx" => ".tsx",
                ".mjs" => ".mts",
                ".cjs" => ".cts",
                _ => null,
            };
            if (replacement is not null)
            {
                candidates.Add(Path.ChangeExtension(combined, replacement));
            }
        }
        else
        {
            foreach (var suffix in new[] { ".ts", ".tsx", ".mts", ".cts", ".d.ts" })
            {
                candidates.Add(combined + suffix);
            }

            foreach (var indexName in new[] { "index.ts", "index.tsx", "index.mts", "index.cts", "index.d.ts" })
            {
                candidates.Add(Path.Combine(combined, indexName));
            }
        }

        foreach (var candidate in candidates)
        {
            if (_projectFilesByPath.TryGetValue(NormalizeProjectPathCached(candidate), out var file))
            {
                return file;
            }
        }

        return null;
    }

    private static string UnquoteModuleSpecifier(string moduleSpecifier)
    {
        if (moduleSpecifier.Length >= 2 &&
            (moduleSpecifier[0] == '"' || moduleSpecifier[0] == '\'') &&
            moduleSpecifier[^1] == moduleSpecifier[0])
        {
            return moduleSpecifier[1..^1];
        }

        return moduleSpecifier;
    }

    private DeclaredType? TryResolveJsonImportType(SourceFileSyntax file, string localName)
    {
        if (!_resolveJsonModule)
        {
            return null;
        }

        var index = GetFileDeclarationIndex(file);
        if (!index.ImportsByName.TryGetValue(localName, out var binding))
        {
            return null;
        }

        var jsonPath = ResolveJsonModulePath(file, binding.Import.ModuleSpecifier);
        if (jsonPath is null)
        {
            return null;
        }

        var shape = GetJsonModuleShape(jsonPath);
        if (shape is null)
        {
            return null;
        }

        if (binding.Import.DefaultImport?.Value == localName)
        {
            return shape.RootType;
        }

        if (binding.Import.NamespaceImport?.Value == localName)
        {
            return CreateJsonNamespaceType(shape, file);
        }

        foreach (var specifier in binding.Import.NamedImports)
        {
            if (specifier.LocalName.Value != localName)
            {
                continue;
            }

            var importedName = specifier.ImportedName.Value;
            if (importedName == "default")
            {
                return shape.RootType;
            }

            foreach (var property in shape.Properties)
            {
                if (property.Name == importedName)
                {
                    return property.Type;
                }
            }
        }

        return null;
    }

    private string? ResolveJsonModulePath(SourceFileSyntax fromFile, string moduleSpecifier)
    {
        if (!_resolveJsonModule)
        {
            return null;
        }

        var specifier = UnquoteModuleSpecifier(moduleSpecifier);
        if (!specifier.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var baseDirectory = Path.GetDirectoryName(fromFile.Source.FilePath);
        if (string.IsNullOrEmpty(baseDirectory))
        {
            baseDirectory = ".";
        }

        try
        {
            var fullPath = Path.GetFullPath(Path.Combine(baseDirectory, specifier));
            return File.Exists(fullPath) ? fullPath : null;
        }
        catch
        {
            return null;
        }
    }

    private JsonModuleShape? GetJsonModuleShape(string jsonPath)
    {
        var key = NormalizeProjectPathCached(jsonPath);
        if (_jsonModuleShapeCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(jsonPath));
            var rootType = ConvertJsonType(document.RootElement, 0);
            var properties = new List<DeclaredProperty>();
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    properties.Add(new DeclaredProperty(property.Name, Optional: false, ConvertJsonType(property.Value, 0)));
                }
            }

            var shape = new JsonModuleShape(rootType, properties);
            _jsonModuleShapeCache[key] = shape;
            return shape;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _jsonModuleShapeCache[key] = null;
            return null;
        }
    }

    private DeclaredType ConvertJsonType(JsonElement element, int depth)
    {
        if (depth > 64)
        {
            return new KeywordDeclaredType("any");
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var properties = new List<DeclaredProperty>();
                foreach (var property in element.EnumerateObject())
                {
                    properties.Add(new DeclaredProperty(property.Name, Optional: false, ConvertJsonType(property.Value, depth + 1)));
                }

                return new ObjectDeclaredType(properties);
            }
            case JsonValueKind.Array:
            {
                var elementTypes = new List<DeclaredType>();
                foreach (var item in element.EnumerateArray())
                {
                    var itemType = ConvertJsonType(item, depth + 1);
                    if (itemType is KeywordDeclaredType { Keyword: "any" })
                    {
                        continue;
                    }

                    elementTypes.Add(itemType);
                }

                if (elementTypes.Count == 0)
                {
                    return new ArrayDeclaredType(new KeywordDeclaredType("any"));
                }

                return new ArrayDeclaredType(CombineJsonTypes(elementTypes));
            }
            case JsonValueKind.String:
                return new KeywordDeclaredType("string");
            case JsonValueKind.Number:
                return new KeywordDeclaredType("number");
            case JsonValueKind.True or JsonValueKind.False:
                return new KeywordDeclaredType("boolean");
            case JsonValueKind.Null:
                return new KeywordDeclaredType(_strictNullChecks ? "null" : "any");
            default:
                return new KeywordDeclaredType("any");
        }
    }

    private DeclaredType CombineJsonTypes(IReadOnlyList<DeclaredType> types)
    {
        var unique = new List<DeclaredType>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in types)
        {
            var key = TypeFingerprint(type);
            if (seen.Add(key))
            {
                unique.Add(type);
            }
        }

        if (unique.Count > 1)
        {
            unique = unique.OrderBy(static type => CompareJsonUnionRank(type)).ToList();
        }

        return unique.Count == 1 ? unique[0] : new UnionDeclaredType(unique);
    }

    private static int CompareJsonUnionRank(DeclaredType type) => type switch
    {
        KeywordDeclaredType { Keyword: "string" } => 0,
        KeywordDeclaredType { Keyword: "number" } => 1,
        KeywordDeclaredType { Keyword: "bigint" } => 2,
        KeywordDeclaredType { Keyword: "boolean" } => 3,
        KeywordDeclaredType { Keyword: "null" } => 4,
        _ => 5,
    };

    private ObjectDeclaredType CreateJsonNamespaceType(JsonModuleShape shape, SourceFileSyntax file)
    {
        if (UsesEsmJsonNamespace(file))
        {
            return new ObjectDeclaredType([new DeclaredProperty("default", Optional: false, shape.RootType)]);
        }

        var properties = new List<DeclaredProperty>(shape.Properties.Count);
        foreach (var property in shape.Properties)
        {
            if (string.Equals(property.Name, "default", StringComparison.Ordinal))
            {
                properties.Add(new DeclaredProperty("default", property.Optional, shape.RootType, property.NameNode));
            }
            else
            {
                properties.Add(property);
            }
        }

        return new ObjectDeclaredType(properties);
    }

    private bool UsesEsmJsonNamespace(SourceFileSyntax file)
    {
        if (_moduleKind is not null and not ("node16" or "node18" or "node20" or "nodenext"))
        {
            return false;
        }

        var impliedFormat = ModuleFormatHelpers.GetImpliedNodeFormatForFile(file.Source.FilePath);
        return impliedFormat == ModuleFormat.EsModule;
    }

    private static TypePrintContext? ContextForScope(InferenceScope? scope, TypePrintContext? parent)
    {
        if (scope is null && parent is null)
        {
            return null;
        }

        var valueTypes = new Dictionary<string, TypeSyntax>(StringComparer.Ordinal);
        if (parent is not null)
        {
            foreach (var pair in parent.ValueTypeAnnotations)
            {
                valueTypes[pair.Key] = pair.Value;
            }
        }

        var chain = new List<InferenceScope>();
        for (var current = scope; current is not null; current = current.Parent)
        {
            chain.Add(current);
        }

        for (var i = chain.Count - 1; i >= 0; i--)
        {
            foreach (var pair in chain[i].Locals)
            {
                if (pair.Value is SyntaxDeclaredType syntax)
                {
                    valueTypes[pair.Key] = syntax.Syntax;
                }
                else
                {
                    valueTypes.Remove(pair.Key);
                }
            }
        }

        return new TypePrintContext
        {
            ScopeNames = parent?.ScopeNames ?? new HashSet<string>(StringComparer.Ordinal),
            Renames = parent?.Renames ?? new Dictionary<string, string>(StringComparer.Ordinal),
            InferRenames = parent?.InferRenames ?? new Dictionary<string, string>(StringComparer.Ordinal),
            ValueTypeAnnotations = valueTypes,
            ResolveValueQueries = parent?.ResolveValueQueries ?? false,
        };
    }
}
