using System.Globalization;
using System.Text.Json;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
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

    private readonly record struct MappedKeyName(string Name, bool IsUniqueSymbol = false);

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

        if (declaration.Name is ArrayBindingPatternSyntax)
        {
            if (declaration.Initializer is ArrayLiteralExpressionSyntax arrayLiteral)
            {
                return InferArrayBindingLiteralType(arrayLiteral, scope);
            }

            return declaration.Initializer is not null
                ? InferExpressionType(declaration.Initializer, scope)
                : new KeywordDeclaredType("any");
        }

        if (declaration.Name is ObjectBindingPatternSyntax)
        {
            return declaration.Initializer is not null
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

    private DeclaredType ConvertExternalDeclarationType(TypeSyntax syntax, SourceFileSyntax owner)
    {
        switch (syntax)
        {
            case ParenthesizedTypeSyntax parenthesized:
                return ConvertExternalDeclarationType(parenthesized.Type, owner);
            case TypeReferenceSyntax reference:
                return ConvertExternalTypeReference(reference, owner);
            case FunctionTypeSyntax function:
                return new FunctionDeclaredType(
                    function.TypeParameters,
                    function.Parameters,
                    function.ReturnType is null
                        ? new KeywordDeclaredType("void")
                        : ConvertExternalDeclarationType(function.ReturnType, owner));
            case ArrayTypeSyntax array:
                return new ArrayDeclaredType(ConvertExternalDeclarationType(array.ElementType, owner));
            case TupleTypeSyntax tuple:
                return new TupleDeclaredType(tuple.Elements
                    .Select(element => ConvertExternalDeclarationType(element, owner))
                    .ToArray());
            case UnionTypeSyntax union:
                return new UnionDeclaredType(union.Types
                    .Select(type => ConvertExternalDeclarationType(type, owner))
                    .ToArray());
            case IntersectionTypeSyntax intersection:
                return new IntersectionDeclaredType(intersection.Types
                    .Select(type => ConvertExternalDeclarationType(type, owner))
                    .ToArray());
            case ObjectTypeSyntax objectType:
                return ConvertExternalObjectType(objectType, owner);
            case MappedTypeSyntax mapped:
                return ConvertExternalMappedType(mapped, owner);
            case TypeQuerySyntax query:
                return ConvertExternalTypeQuery(query, owner);
            default:
                return new SyntaxDeclaredType(syntax, MapSource: false);
        }
    }

    private DeclaredType ConvertExternalObjectType(ObjectTypeSyntax objectType, SourceFileSyntax owner)
        => ConvertObjectMembersToDeclaredType(objectType.Members, owner);

    private DeclaredType ConvertObjectMembersToDeclaredType(
        IReadOnlyList<TypeElementSyntax> members,
        SourceFileSyntax owner)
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
                ? ConvertExternalDeclarationType(property.Type, owner)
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

    private DeclaredType ConvertExternalMappedType(MappedTypeSyntax mapped, SourceFileSyntax owner)
    {
        var constraintKeys = ExpandMappedKeyNames(ConvertExternalDeclarationType(mapped.Constraint, owner), 0);
        if (constraintKeys.Count == 0)
        {
            return new SyntaxDeclaredType(mapped, MapSource: false);
        }

        var keys = mapped.NameType is not null
            ? ExpandMappedKeyNames(ConvertExternalDeclarationType(mapped.NameType, owner), 0)
            : constraintKeys;
        if (keys.Count == 0)
        {
            return new SyntaxDeclaredType(mapped, MapSource: false);
        }

        var valueType = mapped.Type is not null
            ? ConvertExternalDeclarationType(mapped.Type, owner)
            : new KeywordDeclaredType("any");
        var optional = mapped.QuestionToken is not null;
        if (optional && valueType is not KeywordDeclaredType { Keyword: "undefined" })
        {
            valueType = new UnionDeclaredType([valueType, new KeywordDeclaredType("undefined")]);
        }

        var properties = new List<DeclaredProperty>(keys.Count);
        foreach (var key in keys)
        {
            var formattedKey = "[" + key.Name + "]";
            var name = key.IsUniqueSymbol
                ? formattedKey
                : IsSimpleDeclaredPropertyName(key.Name) ? key.Name : JsStringCodec.Quote(key.Name);
            properties.Add(new DeclaredProperty(
                name,
                optional,
                valueType,
                NonSerializablePropertyName: key.IsUniqueSymbol ? formattedKey : null));
        }

        return new ObjectDeclaredType(properties);
    }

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
            case SyntaxDeclaredType { Syntax: ParenthesizedTypeSyntax parenthesized }:
                return ExpandMappedKeyNames(new SyntaxDeclaredType(parenthesized.Type, MapSource: false), depth + 1);
            case SyntaxDeclaredType { Syntax: LiteralTypeSyntax literal }:
                return [new MappedKeyName(literal.Literal is LiteralExpressionSyntax expression
                    ? expression.CookedValue
                    : literal.Literal.Text)];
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
                    SyntaxKind.AwaitKeyword => InferExpressionType(prefix.Operand, scope),
                    SyntaxKind.TypeOfKeyword => new KeywordDeclaredType("string"),
                    SyntaxKind.VoidKeyword => new KeywordDeclaredType("undefined"),
                    SyntaxKind.DeleteKeyword or SyntaxKind.ExclamationToken => new KeywordDeclaredType("boolean"),
                    SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.TildeToken or SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken => new KeywordDeclaredType("number"),
                    _ => new KeywordDeclaredType("any"),
                };
            case PostfixUnaryExpressionSyntax:
                return new KeywordDeclaredType("number");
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
                if (TryGetMemberType(receiverType, access.Name.Value, scope) is { } memberType)
                {
                    return memberType;
                }

                return new KeywordDeclaredType("any");
            case ElementAccessExpressionSyntax:
                return new KeywordDeclaredType("any");
            case AsExpressionSyntax asExpression:
                return asExpression.Kind == SyntaxKind.SatisfiesExpression
                    ? InferExpressionType(asExpression.Expression, scope)
                    : new SyntaxDeclaredType(asExpression.Type);
            case TypeAssertionExpressionSyntax assertion:
                return new SyntaxDeclaredType(assertion.Type);
            case NonNullExpressionSyntax nonNull:
                return InferExpressionType(nonNull.Expression, scope);
            case TemplateExpressionSyntax:
                return new KeywordDeclaredType("string");
            case ArrowFunctionSyntax arrow:
                return new FunctionDeclaredType(arrow.TypeParameters, arrow.Parameters, InferArrowReturnType(arrow, scope));
            case FunctionExpressionSyntax functionExpression:
                return new FunctionDeclaredType(
                    functionExpression.Declaration.TypeParameters,
                    functionExpression.Declaration.Parameters,
                    InferFunctionReturnType(functionExpression.Declaration, scope));
            default:
                return new KeywordDeclaredType("any");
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
                scope.Locals[identifier.Value] = parameter.Type is not null
                    ? owner is not null && TryConvertTypeReference(parameter.Type, owner) is { } converted
                        ? converted
                        : new SyntaxDeclaredType(parameter.Type)
                    : new KeywordDeclaredType("any");
            }
        }

        if (arrow.Body is ExpressionSyntax expression)
        {
            return InferExpressionType(expression, scope);
        }

        if (arrow.Body is BlockSyntax block)
        {
            var returnTypes = new List<DeclaredType>();
            CollectReturnTypes(block.Statements, scope, returnTypes);
            return returnTypes.Count == 0 ? new KeywordDeclaredType("void") : CombineTypes(returnTypes);
        }

        return new KeywordDeclaredType("any");
    }

    private ObjectDeclaredType InferObjectLiteralType(ObjectLiteralExpressionSyntax literal, InferenceScope? scope)
    {
        var properties = new List<DeclaredProperty>();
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
                            InferExpressionType(property.Initializer, scope)));
                        break;
                    }

                    properties.Add(new DeclaredProperty(
                        property.Name.Source.ToString(property.Name.Span),
                        Optional: false,
                        InferExpressionType(property.Initializer, scope),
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

        return new ObjectDeclaredType(properties);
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
                continue;
            }

            if (element is SpreadElementSyntax spread)
            {
                if (InferExpressionType(spread.Expression, scope) is ArrayDeclaredType arrayType)
                {
                    elementTypes.Add(arrayType.ElementType);
                }
                else
                {
                    elementTypes.Add(new KeywordDeclaredType("any"));
                }

                continue;
            }

            elementTypes.Add(InferExpressionType(element, scope));
        }

        if (elementTypes.Count == 0)
        {
            return new ArrayDeclaredType(new KeywordDeclaredType("any"));
        }

        return new ArrayDeclaredType(CombineTypes(elementTypes));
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
                if (IsStringType(left) || IsStringType(right))
                {
                    return new KeywordDeclaredType("string");
                }

                if (IsNumberType(left) && IsNumberType(right))
                {
                    return new KeywordDeclaredType("number");
                }

                return new KeywordDeclaredType("any");
            }
            case SyntaxKind.MinusToken or SyntaxKind.AsteriskToken or SyntaxKind.SlashToken or SyntaxKind.PercentToken or
                SyntaxKind.AsteriskAsteriskToken or SyntaxKind.AmpersandToken or SyntaxKind.BarToken or SyntaxKind.CaretToken or
                SyntaxKind.LessThanLessThanToken or SyntaxKind.GreaterThanGreaterThanToken or SyntaxKind.GreaterThanGreaterThanGreaterThanToken:
                return new KeywordDeclaredType("number");
            case SyntaxKind.EqualsEqualsToken or SyntaxKind.ExclamationEqualsToken or SyntaxKind.EqualsEqualsEqualsToken or
                SyntaxKind.ExclamationEqualsEqualsToken or SyntaxKind.LessThanToken or SyntaxKind.LessThanEqualsToken or
                SyntaxKind.GreaterThanToken or SyntaxKind.GreaterThanEqualsToken or SyntaxKind.InKeyword or SyntaxKind.InstanceOfKeyword:
                return new KeywordDeclaredType("boolean");
            case SyntaxKind.AmpersandAmpersandToken or SyntaxKind.BarBarToken or SyntaxKind.QuestionQuestionToken:
                return CombineTypes(
                [
                    InferExpressionType(binary.Left, scope),
                    InferExpressionType(binary.Right, scope),
                ]);
            default:
                return new KeywordDeclaredType("any");
        }
    }

    private static bool IsStringType(DeclaredType type) => type switch
    {
        KeywordDeclaredType { Keyword: "string" } => true,
        _ => false,
    };

    private static bool IsNumberType(DeclaredType type) => type switch
    {
        KeywordDeclaredType { Keyword: "number" } => true,
        _ => false,
    };

    private DeclaredType CombineTypes(IReadOnlyList<DeclaredType> types)
    {
        if (types.Count == 0)
        {
            return new KeywordDeclaredType("any");
        }

        var unique = new List<DeclaredType>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in types)
        {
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
        KeywordDeclaredType { Keyword: "any" or "unknown" } => -2,
        KeywordDeclaredType { Keyword: "void" } => -1,
        KeywordDeclaredType { Keyword: "string" } => 0,
        KeywordDeclaredType { Keyword: "number" } => 1,
        KeywordDeclaredType { Keyword: "bigint" } => 2,
        KeywordDeclaredType { Keyword: "boolean" } => 3,
        KeywordDeclaredType { Keyword: "symbol" } => 4,
        KeywordDeclaredType { Keyword: "object" } => 6,
        NamedDeclaredType => 8,
        ObjectDeclaredType => 9,
        ArrayDeclaredType => 10,
        TupleDeclaredType => 11,
        FunctionDeclaredType => 12,
        IntersectionDeclaredType => 13,
        KeywordDeclaredType { Keyword: "null" } => 30,
        KeywordDeclaredType { Keyword: "undefined" } => 31,
        _ => 14,
    };

    private string TypeFingerprint(DeclaredType type) => type switch
    {
        SyntaxDeclaredType syntax => "s:" + syntax.Syntax.Text,
        NamedDeclaredType named => "n:" + named.Name,
        ModuleNamespaceDeclaredType module => "m:" + NormalizeProjectPath(module.File.Source.FilePath),
        UniqueSymbolDeclaredType unique => "q:" + (unique.SourceFile is null
            ? unique.SymbolName
            : NormalizeProjectPath(unique.SourceFile.Source.FilePath) + ":" + unique.SymbolName),
        KeywordDeclaredType keyword => "k:" + keyword.Keyword,
        ArrayDeclaredType array => "a:" + TypeFingerprint(array.ElementType),
        TupleDeclaredType tuple => "t:" + string.Join(";", tuple.Types.Select(TypeFingerprint)),
        ObjectDeclaredType objectType => "o:" + string.Join(";", objectType.Properties.Select(property => property.Name + ":" + TypeFingerprint(property.Type))),
        UnionDeclaredType union => "u:" + string.Join("|", union.Types.Select(TypeFingerprint)),
        IntersectionDeclaredType intersection => "i:" + string.Join("&", intersection.Types.Select(TypeFingerprint)),
        FunctionDeclaredType function => "f:" + function.Parameters.Count.ToString(CultureInfo.InvariantCulture),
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
            if (targetFile is null || !IsSameSourceFile(targetFile, named.SourceFile))
            {
                continue;
            }

            if (import.NamespaceImport is not null)
            {
                var localName = import.NamespaceImport.Value;
                if (IsSameDeclaredSymbol(ResolveExportedDeclaration(targetFile, named.Name, []), named))
                {
                    referenceName = localName;
                    displayName = localName + "." + named.Name;
                    return true;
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
            relative = MapEmittedModuleExtension(relative);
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
            return InferDynamicImportType(call, scope);
        }

        if (IsGlobalSymbolFactoryCall(call, scope))
        {
            // Symbol() and Symbol.for() produce symbol values. Direct `const` initializers
            // print as `unique symbol` at declaration emit (handled by EmitVariable), while
            // ordinary value reads widen to `symbol`.
            return new KeywordDeclaredType("symbol");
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

        if (!TryGetFunctionDeclaredType(calleeType, out var function))
        {
            return new KeywordDeclaredType("any");
        }

        if (function.TypeParameters.Count == 0)
        {
            return function.ReturnType;
        }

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

        return bindings.Count == 0
            ? function.ReturnType
            : SubstituteDeclaredType(function.ReturnType, bindings);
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
        if (!TryGetFunctionDeclaredType(tagType, out var function))
        {
            return new KeywordDeclaredType("any");
        }

        return ConvertExternalReturnType(function.ReturnType);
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

    private static bool TryGetFunctionDeclaredType(DeclaredType type, out FunctionDeclaredType function)
    {
        if (type is FunctionDeclaredType declared)
        {
            function = declared;
            return true;
        }

        if (type is SyntaxDeclaredType { Syntax: FunctionTypeSyntax syntax })
        {
            function = new FunctionDeclaredType(
                syntax.TypeParameters,
                syntax.Parameters,
                syntax.ReturnType is null
                    ? new KeywordDeclaredType("void")
                    : new SyntaxDeclaredType(syntax.ReturnType, MapSource: false));
            return true;
        }

        function = null!;
        return false;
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
        _ => name.Source.ToString(name.Span),
    };

    private DeclaredType SubstituteDeclaredType(DeclaredType type, Dictionary<string, DeclaredType> bindings)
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
                var elementType = SubstituteDeclaredType(array.ElementType, bindings);
                return ReferenceEquals(elementType, array.ElementType) ? array : new ArrayDeclaredType(elementType);
            }
            case TupleDeclaredType tuple:
            {
                var types = tuple.Types.Select(member => SubstituteDeclaredType(member, bindings)).ToArray();
                return types.SequenceEqual(tuple.Types) ? tuple : new TupleDeclaredType(types);
            }
            case ObjectDeclaredType objectType:
            {
                List<DeclaredProperty>? properties = null;
                for (var i = 0; i < objectType.Properties.Count; i++)
                {
                    var property = objectType.Properties[i];
                    var propertyType = SubstituteDeclaredType(property.Type, bindings);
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
                    var member = SubstituteDeclaredType(union.Types[i], bindings);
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
                    var member = SubstituteDeclaredType(intersection.Types[i], bindings);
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

                var returnType = SubstituteDeclaredType(function.ReturnType, activeBindings);
                return ReferenceEquals(returnType, function.ReturnType)
                    ? function
                    : new FunctionDeclaredType(function.TypeParameters, function.Parameters, returnType);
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
        if (newExpression.Expression is IdentifierExpressionSyntax identifier)
        {
            var declaration = ResolveNameDeclaration(CurrentFile(scope), identifier.Value);
            if (declaration?.Declaration.Statement is ClassDeclarationSyntax classDeclaration)
            {
                return new NamedDeclaredType(identifier.Value, classDeclaration, declaration.File, IsClassReference: false);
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
                    IsClassReference: false);
            }

            return new NamedDeclaredType(access.Source.ToString(access.Span));
        }

        return new KeywordDeclaredType("any");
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

    private DeclaredType? TryGetMemberType(DeclaredType receiverType, string name, InferenceScope? scope)
    {
        switch (receiverType)
        {
            case ModuleNamespaceDeclaredType module:
            {
                var resolved = ResolveExportedDeclaration(module.File, name, []);
                return resolved is null ? null : ResolveExportedMemberType(resolved);
            }
            case NamedDeclaredType { ClassDeclaration: not null } named:
                return TryGetClassMemberType(
                    named.ClassDeclaration,
                    named.SourceFile ?? CurrentFile(scope),
                    name,
                    named.IsClassReference,
                    out var classMember)
                    ? classMember
                    : null;
            case NamedDeclaredType { Interface: not null } named when named.SourceFile is not null:
                return TryGetInterfaceMemberType(named.Interface, named.SourceFile, name, []);
            case NamedDeclaredType { Module: not null } named when named.SourceFile is not null:
            {
                var resolved = ResolveNamespaceMemberDeclaration(named.SourceFile, named.Name, name);
                return resolved is null ? null : ResolveExportedMemberType(resolved);
            }
            case ObjectDeclaredType objectType:
                return objectType.Properties
                    .FirstOrDefault(property => string.Equals(property.Name, name, StringComparison.Ordinal))?.Type;
            case NamedDeclaredType named when named.TypeAlias?.Type is ObjectTypeSyntax aliasObject:
                foreach (var member in aliasObject.Members)
                {
                    if (member is PropertySignatureSyntax property && NameMatches(property.Name, name))
                    {
                        if (property.Type is null)
                        {
                            return new KeywordDeclaredType("any");
                        }

                        return named.SourceFile is not null
                            ? ConvertExternalDeclarationType(property.Type, named.SourceFile)
                            : new SyntaxDeclaredType(property.Type, MapSource: false);
                    }
                }

                return null;
            case UnionDeclaredType union:
            {
                var members = new List<DeclaredType>();
                foreach (var constituent in union.Types)
                {
                    var member = TryGetMemberType(constituent, name, scope);
                    if (member is null)
                    {
                        return null;
                    }

                    members.Add(member);
                }

                return members.Count == 0 ? null : CombineTypes(members);
            }
            case SyntaxDeclaredType syntax:
                return TryGetSyntaxMemberType(syntax.Syntax, name, scope);
        }

        return null;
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

    private DeclaredType? TryGetSyntaxMemberType(TypeSyntax type, string name, InferenceScope? scope)
    {
        switch (type)
        {
            case ParenthesizedTypeSyntax parenthesized:
                return TryGetSyntaxMemberType(parenthesized.Type, name, scope);
            case ObjectTypeSyntax objectType:
                return TryGetObjectTypeMemberType(objectType, name);
            case TypeReferenceSyntax { TypeName: IdentifierNameSyntax identifier }:
                var declaration = ResolveNameDeclaration(CurrentFile(scope), identifier.Value);
                if (declaration?.Declaration.Statement is InterfaceDeclarationSyntax interfaceDeclaration)
                {
                    return TryGetInterfaceMemberType(interfaceDeclaration, declaration.File, name, []);
                }

                if (declaration?.Declaration.Statement is ClassDeclarationSyntax classDeclaration)
                {
                    return TryGetClassMemberType(classDeclaration, declaration.File, name, isStatic: false, out var classMember)
                        ? classMember
                        : null;
                }

                if (declaration?.Declaration.Statement is TypeAliasDeclarationSyntax { Type: ObjectTypeSyntax aliasObject })
                {
                    return TryGetObjectTypeMemberType(aliasObject, name);
                }

                return null;
        }

        return null;
    }

    private static DeclaredType? TryGetObjectTypeMemberType(ObjectTypeSyntax objectType, string name)
    {
        foreach (var member in objectType.Members)
        {
            switch (member)
            {
                case PropertySignatureSyntax property when NameMatches(property.Name, name):
                    return property.Type is not null
                        ? new SyntaxDeclaredType(property.Type, MapSource: false)
                        : new KeywordDeclaredType("any");
                case MethodSignatureSyntax method when NameMatches(method.Name, name):
                    return new FunctionDeclaredType(
                        method.TypeParameters,
                        method.Parameters,
                        method.ReturnType is not null
                            ? new SyntaxDeclaredType(method.ReturnType, MapSource: false)
                            : new KeywordDeclaredType("any"));
            }
        }

        return null;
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

        foreach (var member in declaration.Members)
        {
            switch (member)
            {
                case PropertySignatureSyntax property when NameMatches(property.Name, name):
                    return property.Type is not null
                        ? _sourceFile is not null && !IsSameSourceFile(file, _sourceFile)
                            ? ConvertExternalDeclarationType(property.Type, file)
                            : new SyntaxDeclaredType(property.Type, MapSource: false)
                        : new KeywordDeclaredType("any");
                case MethodSignatureSyntax method when NameMatches(method.Name, name):
                    return new FunctionDeclaredType(
                        method.TypeParameters,
                        method.Parameters,
                        method.ReturnType is not null
                            ? new SyntaxDeclaredType(method.ReturnType, MapSource: false)
                            : new KeywordDeclaredType("any"));
            }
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
                        type = new FunctionDeclaredType(
                            method.TypeParameters,
                            method.Parameters,
                            InferMethodReturnType(method, classScope));
                        _classMemberTypeCache[key] = type;
                        return true;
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

    private static bool NameMatches(NameSyntax name, string expected) => name switch
    {
        IdentifierNameSyntax identifier => string.Equals(identifier.Value, expected, StringComparison.Ordinal),
        _ => string.Equals(name.Value, expected, StringComparison.Ordinal),
    };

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
