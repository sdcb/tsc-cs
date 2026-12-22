using System.Globalization;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class DeclarationEmitter
{
    private sealed class InferenceScope
    {
        public InferenceScope? Parent { get; init; }

        public Dictionary<string, DeclaredType> Locals { get; } = new(StringComparer.Ordinal);

        public ClassDeclarationSyntax? ClassDeclaration { get; init; }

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

    private DeclaredType InferVariableDeclarationType(VariableDeclarationSyntax declaration, InferenceScope? scope)
    {
        if (declaration.Type is not null)
        {
            return new SyntaxDeclaredType(declaration.Type);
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

    private DeclaredType InferFunctionReturnType(FunctionDeclarationSyntax function, InferenceScope? parent = null)
    {
        if (function.ReturnType is not null)
        {
            return new SyntaxDeclaredType(function.ReturnType);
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

                return ResolveTopLevelType(identifier.Value);
            case ObjectLiteralExpressionSyntax objectLiteral:
                return InferObjectLiteralType(objectLiteral, scope);
            case ArrayLiteralExpressionSyntax arrayLiteral:
                return InferArrayLiteralType(arrayLiteral, scope);
            case ParenthesizedExpressionSyntax parenthesized:
                return InferExpressionType(parenthesized.Expression, scope);
            case PrefixUnaryExpressionSyntax prefix:
                return prefix.OperatorToken switch
                {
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
                if (call.Expression is IdentifierExpressionSyntax callee)
                {
                    return TryGetFunctionReturnTypeByName(callee.Value);
                }

                return new KeywordDeclaredType("any");
            case NewExpressionSyntax newExpression:
                return newExpression.Expression switch
                {
                    IdentifierExpressionSyntax identifier => new NamedDeclaredType(identifier.Value),
                    PropertyAccessExpressionSyntax access => new NamedDeclaredType(access.Source.ToString(access.Span)),
                    _ => new KeywordDeclaredType("any"),
                };
            case PropertyAccessExpressionSyntax access:
                if (access.Expression is ThisExpressionSyntax && scope?.ClassDeclaration is not null)
                {
                    var propertyType = TryGetClassPropertyType(scope.ClassDeclaration, access.Name.Value);
                    if (propertyType is not null)
                    {
                        return propertyType;
                    }
                }

                if (InferExpressionType(access.Expression, scope) is ObjectDeclaredType objectType)
                {
                    var property = objectType.Properties.FirstOrDefault(item => string.Equals(item.Name, access.Name.Value, StringComparison.Ordinal));
                    if (property is not null)
                    {
                        return property.Type;
                    }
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
                return new FunctionDeclaredType(arrow.TypeParameters, arrow.Parameters, InferArrowReturnType(arrow));
            case FunctionExpressionSyntax functionExpression:
                return new FunctionDeclaredType(
                    functionExpression.Declaration.TypeParameters,
                    functionExpression.Declaration.Parameters,
                    InferFunctionReturnType(functionExpression.Declaration, scope));
            default:
                return new KeywordDeclaredType("any");
        }
    }

    private DeclaredType InferArrowReturnType(ArrowFunctionSyntax arrow)
    {
        if (arrow.ReturnType is not null)
        {
            return new SyntaxDeclaredType(arrow.ReturnType);
        }

        var scope = new InferenceScope();
        foreach (var parameter in arrow.Parameters)
        {
            if (parameter.Name is IdentifierNameSyntax identifier)
            {
                scope.Locals[identifier.Value] = parameter.Type is not null
                    ? new SyntaxDeclaredType(parameter.Type)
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
                    properties.Add(new DeclaredProperty(
                        property.Name.Source.ToString(property.Name.Span),
                        Optional: false,
                        InferExpressionType(property.Initializer, scope)));
                    break;
                case ShorthandPropertyAssignmentSyntax shorthand:
                    properties.Add(new DeclaredProperty(
                        shorthand.Name.Value,
                        Optional: false,
                        scope?.TryGetLocal(shorthand.Name.Value, out var localType) == true
                            ? localType
                            : ResolveTopLevelType(shorthand.Name.Value)));
                    break;
                case SpreadAssignmentSyntax spread:
                    if (InferExpressionType(spread.Expression, scope) is ObjectDeclaredType spreadType)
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

        return unique.Count == 1 ? unique[0] : new UnionDeclaredType(unique);
    }

    private string TypeFingerprint(DeclaredType type) => type switch
    {
        SyntaxDeclaredType syntax => "s:" + syntax.Syntax.Text,
        NamedDeclaredType named => "n:" + named.Name,
        KeywordDeclaredType keyword => "k:" + keyword.Keyword,
        ArrayDeclaredType array => "a:" + TypeFingerprint(array.ElementType),
        ObjectDeclaredType objectType => "o:" + string.Join(";", objectType.Properties.Select(static property => property.Name + ":" + property.Type.ToString())),
        UnionDeclaredType union => "u:" + string.Join("|", union.Types.Select(TypeFingerprint)),
        FunctionDeclaredType function => "f:" + function.Parameters.Count.ToString(CultureInfo.InvariantCulture),
        _ => type.ToString() ?? string.Empty,
    };

    private DeclaredType ResolveTopLevelType(string name)
    {
        if (_topLevelTypes.TryGetValue(name, out var cached))
        {
            return cached;
        }

        if (!_inferringTopLevel.Add(name))
        {
            return new KeywordDeclaredType("any");
        }

        try
        {
            if (!_declarationsByName.TryGetValue(name, out var entries) || entries.Count == 0)
            {
                return new KeywordDeclaredType("any");
            }

            var entry = entries[0];
            DeclaredType result = entry.Statement switch
            {
                VariableStatementSyntax variable when entry.VariableDeclaration is not null =>
                    InferVariableDeclarationType(entry.VariableDeclaration, scope: null),
                FunctionDeclarationSyntax function => new FunctionDeclaredType(
                    function.TypeParameters,
                    function.Parameters,
                    InferFunctionReturnType(function)),
                ClassDeclarationSyntax or EnumDeclarationSyntax or InterfaceDeclarationSyntax or TypeAliasDeclarationSyntax or ModuleDeclarationSyntax =>
                    new NamedDeclaredType(name),
                _ => new KeywordDeclaredType("any"),
            };
            _topLevelTypes[name] = result;
            return result;
        }
        finally
        {
            _inferringTopLevel.Remove(name);
        }
    }

    private DeclaredType TryGetFunctionReturnTypeByName(string name)
    {
        if (_functionReturnByNameCache.TryGetValue(name, out var cached))
        {
            return cached;
        }

        if (!_declarationsByName.TryGetValue(name, out var entries))
        {
            return new KeywordDeclaredType("any");
        }

        var function = entries.Select(static entry => entry.Statement).OfType<FunctionDeclarationSyntax>().FirstOrDefault();
        if (function is null)
        {
            return new KeywordDeclaredType("any");
        }

        var result = InferFunctionReturnType(function);
        _functionReturnByNameCache[name] = result;
        return result;
    }

    private DeclaredType? TryGetClassPropertyType(ClassDeclarationSyntax classDeclaration, string name)
    {
        if (!_classPropertyTypeCache.TryGetValue(classDeclaration, out var properties))
        {
            properties = new Dictionary<string, DeclaredType>(StringComparer.Ordinal);
            var classScope = new InferenceScope { ClassDeclaration = classDeclaration };
            foreach (var member in classDeclaration.Members)
            {
                switch (member)
                {
                    case PropertyDeclarationSyntax property when property.Name is IdentifierNameSyntax identifier:
                        properties[identifier.Value] = property.Type is not null
                            ? new SyntaxDeclaredType(property.Type)
                            : property.Initializer is not null
                                ? InferExpressionType(property.Initializer, classScope)
                                : new KeywordDeclaredType("any");
                        break;
                    case ConstructorDeclarationSyntax constructor:
                        foreach (var parameter in constructor.Parameters)
                        {
                            if (parameter.Name is IdentifierNameSyntax parameterName &&
                                (parameter.Modifiers & (SyntaxModifiers.Public | SyntaxModifiers.Private | SyntaxModifiers.Protected | SyntaxModifiers.Readonly)) != 0)
                            {
                                properties[parameterName.Value] = parameter.Type is not null
                                    ? new SyntaxDeclaredType(parameter.Type)
                                    : parameter.Initializer is not null
                                        ? InferExpressionType(parameter.Initializer, classScope)
                                        : new KeywordDeclaredType("any");
                            }
                        }

                        break;
                }
            }

            _classPropertyTypeCache[classDeclaration] = properties;
        }

        return properties.TryGetValue(name, out var type) ? type : null;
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
