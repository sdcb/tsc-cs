using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed class SemanticModel
{
    public SemanticModel(
        SourceFileSyntax sourceFile,
        IReadOnlyDictionary<string, TypeSymbol> types,
        IReadOnlyDictionary<string, ValueSymbol> values,
        DiagnosticBag diagnostics,
        IReadOnlyList<ModuleImport>? imports = null)
    {
        SourceFile = sourceFile;
        Types = types;
        Values = values;
        Diagnostics = diagnostics;
        Imports = imports ?? [];
    }

    public SourceFileSyntax SourceFile { get; }

    public IReadOnlyDictionary<string, TypeSymbol> Types { get; }

    public IReadOnlyDictionary<string, ValueSymbol> Values { get; }

    public DiagnosticBag Diagnostics { get; }

    public IReadOnlyList<ModuleImport> Imports { get; }
}

public sealed class Checker
{
    private readonly SourceFileSyntax _sourceFile;
    private readonly DiagnosticBag _diagnostics;
    private readonly Dictionary<string, TypeSymbol> _types;
    private readonly Dictionary<string, ValueSymbol> _values;
    private readonly Stack<Dictionary<string, ValueSymbol>> _localScopes = new();
    private readonly TypeResolver _resolver;
    private readonly SourceModule? _module;
    private readonly ModuleLinkContext? _linkContext;
    private readonly BundledLibraryLoader? _libraries;
    private TsType _currentReturnType = PrimitiveType.Any;
    private bool _hasReturnValue;

    public Checker(SourceFileSyntax sourceFile, DiagnosticBag diagnostics)
    {
        _sourceFile = sourceFile;
        _diagnostics = diagnostics;
        _types = new Dictionary<string, TypeSymbol>(StringComparer.Ordinal);
        _values = new Dictionary<string, ValueSymbol>(StringComparer.Ordinal);
        _resolver = new TypeResolver(sourceFile.Source, diagnostics, _types, _values);
    }

    internal Checker(SourceModule module, ModuleLinkContext linkContext, BundledLibraryLoader? libraries)
    {
        _sourceFile = module.Syntax;
        _diagnostics = module.Diagnostics;
        _module = module;
        _linkContext = linkContext;
        _libraries = libraries;
        _types = module.Types;
        _values = module.Values;
        _resolver = new TypeResolver(module.Source, module.Diagnostics, _types, _values, ResolveValueForTypeQuery, libraries);
    }

    internal TypeResolver Resolver => _resolver;

    public SemanticModel Check()
    {
        if (_module is null)
        {
            RegisterTypeDeclarations();
            RegisterValueDeclarations();
        }

        ResolveTopLevelTypeAliases();
        ResolveTopLevelValueTypes();
        CheckTopLevelStatements();
        return new SemanticModel(_sourceFile, _types, _values, _diagnostics, _module?.Imports);
    }

    private void RegisterTypeDeclarations()
    {
        foreach (var statement in _sourceFile.Statements)
        {
            switch (statement)
            {
                case InterfaceDeclarationSyntax interfaceDeclaration:
                    RegisterType(new InterfaceSymbol(interfaceDeclaration, _resolver), interfaceDeclaration.Name.Span);
                    break;
                case TypeAliasDeclarationSyntax typeAlias:
                    RegisterType(new TypeAliasSymbol(typeAlias, _resolver), typeAlias.Name.Span);
                    break;
                case ClassDeclarationSyntax classDeclaration:
                    var className = classDeclaration.Name?.Value ?? "default";
                    RegisterType(new ClassSymbol(className, classDeclaration, _resolver), classDeclaration.Name?.Span ?? classDeclaration.Span);
                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    RegisterType(new EnumSymbol(enumDeclaration), enumDeclaration.Name.Span);
                    break;
            }
        }
    }

    private void RegisterType(TypeSymbol symbol, TextSpan span)
    {
        if (!_types.TryAdd(symbol.Name, symbol))
        {
            Report(span, 2300, DiagnosticMessages.Format(2300, symbol.Name));
        }
    }

    private void RegisterValueDeclarations()
    {
        foreach (var statement in _sourceFile.Statements)
        {
            switch (statement)
            {
                case VariableStatementSyntax variableStatement:
                    var isConst = variableStatement.DeclarationList.DeclarationKind == SyntaxKind.ConstKeyword;
                    foreach (var declaration in variableStatement.DeclarationList.Declarations)
                    {
                        RegisterValue(new ValueSymbol(declaration.Name.Value, declaration.Name.Span)
                        {
                            Modifiers = variableStatement.Modifiers,
                            IsConst = isConst,
                            VariableDeclaration = declaration,
                        });
                    }

                    break;
                case FunctionDeclarationSyntax functionDeclaration:
                    RegisterValue(new ValueSymbol(functionDeclaration.Name.Value, functionDeclaration.Name.Span)
                    {
                        Modifiers = functionDeclaration.Modifiers,
                        IsFunction = true,
                        FunctionDeclaration = functionDeclaration,
                    });
                    break;
                case ClassDeclarationSyntax classDeclaration:
                    var className = classDeclaration.Name?.Value ?? "default";
                    RegisterValue(new ValueSymbol(className, classDeclaration.Name?.Span ?? classDeclaration.Span)
                    {
                        Modifiers = classDeclaration.Modifiers,
                        ClassDeclaration = classDeclaration,
                        DeclarationTypeSymbol = _types.GetValueOrDefault(className),
                    });
                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    RegisterValue(new ValueSymbol(enumDeclaration.Name.Value, enumDeclaration.Name.Span)
                    {
                        Modifiers = enumDeclaration.Modifiers,
                        EnumDeclaration = enumDeclaration,
                        DeclarationTypeSymbol = _types.GetValueOrDefault(enumDeclaration.Name.Value),
                    });
                    break;
            }
        }
    }

    private void RegisterValue(ValueSymbol symbol)
    {
        if (!_values.TryAdd(symbol.Name, symbol))
        {
            Report(symbol.Span, 2300, DiagnosticMessages.Format(2300, symbol.Name));
        }
    }

    private void ResolveTopLevelValueTypes()
    {
        foreach (var symbol in _values.Values)
        {
            if (symbol is ImportedValueSymbol or NamespaceValueSymbol)
            {
                continue;
            }

            ResolveValueSymbolType(symbol, topLevel: true);
        }
    }

    private void ResolveTopLevelTypeAliases()
    {
        foreach (var statement in _sourceFile.Statements)
        {
            if (statement is TypeAliasDeclarationSyntax declaration &&
                _types.TryGetValue(declaration.Name.Value, out var symbol) &&
                symbol is TypeAliasSymbol alias)
            {
                _ = alias.Type;
            }
        }
    }

    internal void ResolveValueSymbolType(ValueSymbol symbol, bool topLevel)
    {
        if (symbol.IsTypeResolved)
        {
            return;
        }

        symbol.IsTypeResolved = true;
        if (symbol is ImportedValueSymbol imported)
        {
            ResolveImportedValueSymbol(imported);
            return;
        }

        if (symbol is NamespaceValueSymbol namespaceSymbol)
        {
            symbol.Type = namespaceSymbol.NamespaceType is { } namespaceType ? namespaceType : ErrorType.Instance;
            return;
        }

        if (symbol.ExportExpressionDeclaration is { } exportExpression)
        {
            symbol.Type = CheckExpression(exportExpression);
            return;
        }

        if (symbol.ClassDeclaration is { } classDeclaration)
        {
            ResolveClassValueType(symbol, classDeclaration);
            return;
        }

        if (symbol.EnumDeclaration is { } enumDeclaration)
        {
            ResolveEnumValueType(symbol, enumDeclaration);
            return;
        }

        if (symbol.VariableDeclaration is { } declaration)
        {
            var declaredType = declaration.Type is null ? null : _resolver.ResolveType(declaration.Type);
            var initializerType = declaration.Initializer is null ? null : CheckExpression(declaration.Initializer);
            symbol.Type = declaredType ?? initializerType ?? PrimitiveType.Any;
            if (declaredType is not null && initializerType is not null && !TypeRelations.IsAssignableTo(initializerType, declaredType))
            {
                ReportTypeMismatch(initializerType, declaredType, declaration.Initializer!.Span);
            }

            return;
        }

        if (symbol.FunctionDeclaration is { } function)
        {
            symbol.Type = ResolveFunctionSignature(function);
            return;
        }

        symbol.Type = PrimitiveType.Any;
    }

    private void ResolveClassValueType(ValueSymbol symbol, ClassDeclarationSyntax declaration)
    {
        var instanceType = symbol.DeclarationTypeSymbol?.Type ?? PrimitiveType.Any;
        var constructor = declaration.Members
            .OfType<ConstructorDeclarationSyntax>()
            .FirstOrDefault(static constructor => constructor.Body is not null) ??
            declaration.Members.OfType<ConstructorDeclarationSyntax>().FirstOrDefault();
        var environment = _resolver.CreateTypeArgumentMap(declaration.TypeParameters);
        var parameters = constructor is null
            ? []
            : constructor.Parameters.Select(parameter => new ParameterType(
                parameter.Name.Value,
                parameter.Type is null ? PrimitiveType.Any : _resolver.ResolveType(parameter.Type, environment),
                parameter.IsOptional || parameter.Initializer is not null,
                parameter.IsRest)).ToArray();
        symbol.Type = new ConstructorType(parameters, instanceType, symbol.Name);
    }

    private void ResolveEnumValueType(ValueSymbol symbol, EnumDeclarationSyntax declaration)
    {
        var enumType = symbol.DeclarationTypeSymbol?.Type ?? new OpaqueType(symbol.Name);
        var properties = declaration.Members
            .Select(member => new TsProperty(Unquote(member.Name.Value), enumType, false, true))
            .ToArray();
        symbol.Type = new ObjectType(symbol.Name, () => properties);
    }

    private void ResolveImportedValueSymbol(ImportedValueSymbol imported)
    {
        if (_linkContext is null)
        {
            imported.Issue = ImportedValueIssue.Missing;
            imported.Type = ErrorType.Instance;
            return;
        }

        var resolution = _linkContext.ResolveImportedValue(imported);
        switch (resolution.Status)
        {
            case ValueResolutionStatus.Found when resolution.Owner is not null && resolution.Symbol is not null:
                resolution.Owner.Module.Checker.ResolveValueSymbolType(resolution.Symbol, topLevel: false);
                imported.Type = resolution.Symbol.Type;
                break;
            case ValueResolutionStatus.OnlyType:
                imported.Issue = ImportedValueIssue.OnlyType;
                imported.Type = ErrorType.Instance;
                break;
            case ValueResolutionStatus.ExportedTypeOnly:
                if (resolution.Owner is not null && resolution.Symbol is not null)
                {
                    resolution.Owner.Module.Checker.ResolveValueSymbolType(resolution.Symbol, topLevel: false);
                    imported.Type = resolution.Symbol.Type;
                }
                else
                {
                    imported.Type = ErrorType.Instance;
                }

                imported.Issue = ImportedValueIssue.ExportedTypeOnly;
                break;
            case ValueResolutionStatus.Circular:
                imported.Issue = ImportedValueIssue.Circular;
                imported.Type = ErrorType.Instance;
                break;
            default:
                imported.Issue = ImportedValueIssue.Missing;
                imported.Type = ErrorType.Instance;
                break;
        }
    }

    private TsType ResolveValueForTypeQuery(ValueSymbol symbol)
    {
        if (!symbol.IsTypeResolved)
        {
            ResolveValueSymbolType(symbol, topLevel: false);
        }

        return symbol.Type;
    }

    private FunctionType ResolveFunctionSignature(FunctionDeclarationSyntax declaration)
    {
        var environment = _resolver.CreateTypeArgumentMap(declaration.TypeParameters);
        var parameters = declaration.Parameters
            .Select(parameter => new ParameterType(
                parameter.Name.Value,
                parameter.Type is null ? PrimitiveType.Any : _resolver.ResolveType(parameter.Type, environment),
                parameter.IsOptional || parameter.Initializer is not null,
                parameter.IsRest))
            .ToArray();
        var returnType = declaration.ReturnType is null ? PrimitiveType.Any : _resolver.ResolveType(declaration.ReturnType, environment);
        return new FunctionType(
            parameters,
            returnType,
            declaration.Name.Value,
            declaration.TypeParameters.Select(static parameter => parameter.Name.Value).ToArray());
    }

    private FunctionType CheckFunctionExpression(FunctionExpressionSyntax expression)
    {
        CheckFunctionDeclaration(expression.Declaration);
        return ResolveFunctionSignature(expression.Declaration);
    }

    private void CheckTopLevelStatements()
    {
        foreach (var statement in _sourceFile.Statements)
        {
            switch (statement)
            {
                case FunctionDeclarationSyntax function:
                    CheckFunctionDeclaration(function);
                    break;
                case InterfaceDeclarationSyntax or TypeAliasDeclarationSyntax or VariableStatementSyntax:
                    break;
                default:
                    CheckStatement(statement);
                    break;
            }
        }
    }

    private void CheckFunctionDeclaration(FunctionDeclarationSyntax declaration)
    {
        if (declaration.Body is null)
        {
            return;
        }

        var parameters = ResolveFunctionSignature(declaration);
        _localScopes.Push(new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
        foreach (var parameter in parameters.Parameters)
        {
            _localScopes.Peek()[parameter.Name] = new ValueSymbol(parameter.Name, declaration.Span) { Type = parameter.Type, IsTypeResolved = true };
        }

        var previousReturn = _currentReturnType;
        var previousHasReturn = _hasReturnValue;
        _currentReturnType = parameters.ReturnType;
        _hasReturnValue = false;
        try
        {
            CheckStatement(declaration.Body);
            if (!parameters.ReturnType.IsAny && parameters.ReturnType != PrimitiveType.Void && parameters.ReturnType != PrimitiveType.Undefined && !_hasReturnValue)
            {
                Report(declaration.Name.Span, 2355, DiagnosticMessages.Format(2355));
            }
        }
        finally
        {
            _currentReturnType = previousReturn;
            _hasReturnValue = previousHasReturn;
            _localScopes.Pop();
        }
    }

    private void CheckStatement(StatementSyntax statement)
    {
        switch (statement)
        {
            case BlockSyntax block:
                _localScopes.Push(new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
                try
                {
                    foreach (var child in block.Statements)
                    {
                        CheckStatement(child);
                    }
                }
                finally
                {
                    _localScopes.Pop();
                }

                break;
            case VariableStatementSyntax variableStatement:
                CheckLocalVariableStatement(variableStatement);
                break;
            case FunctionDeclarationSyntax nestedFunction:
                var symbol = new ValueSymbol(nestedFunction.Name.Value, nestedFunction.Name.Span)
                {
                    Type = ResolveFunctionSignature(nestedFunction),
                    IsTypeResolved = true,
                    FunctionDeclaration = nestedFunction,
                    IsFunction = true,
                    Modifiers = nestedFunction.Modifiers,
                };
                DeclareLocal(symbol);
                CheckFunctionDeclaration(nestedFunction);
                break;
            case ExpressionStatementSyntax expressionStatement:
                CheckExpression(expressionStatement.Expression);
                break;
            case ReturnStatementSyntax returnStatement:
                CheckReturnStatement(returnStatement);
                break;
            case IfStatementSyntax ifStatement:
                CheckExpression(ifStatement.Condition);
                CheckStatement(ifStatement.ThenStatement);
                if (ifStatement.ElseStatement is not null)
                {
                    CheckStatement(ifStatement.ElseStatement);
                }

                break;
            case WhileStatementSyntax whileStatement:
                CheckExpression(whileStatement.Condition);
                CheckStatement(whileStatement.Statement);
                break;
            case ForStatementSyntax forStatement:
                _localScopes.Push(new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
                try
                {
                    if (forStatement.InitializerDeclaration is not null)
                    {
                        CheckLocalVariableDeclarationList(forStatement.InitializerDeclaration);
                    }

                    if (forStatement.InitializerExpression is not null)
                    {
                        CheckExpression(forStatement.InitializerExpression);
                    }

                    if (forStatement.Condition is not null)
                    {
                        CheckExpression(forStatement.Condition);
                    }

                    if (forStatement.Incrementor is not null)
                    {
                        CheckExpression(forStatement.Incrementor);
                    }

                    CheckStatement(forStatement.Statement);
                }
                finally
                {
                    _localScopes.Pop();
                }

                break;
            case DoStatementSyntax doStatement:
                CheckStatement(doStatement.Statement);
                CheckExpression(doStatement.Condition);
                break;
            case ThrowStatementSyntax throwStatement:
                CheckExpression(throwStatement.Expression);
                break;
        }
    }

    private void CheckLocalVariableStatement(VariableStatementSyntax statement) => CheckLocalVariableDeclarationList(statement.DeclarationList);

    private void CheckLocalVariableDeclarationList(VariableDeclarationListSyntax list)
    {
        foreach (var declaration in list.Declarations)
        {
            var declaredType = declaration.Type is null ? null : _resolver.ResolveType(declaration.Type);
            var initializerType = declaration.Initializer is null ? null : CheckExpression(declaration.Initializer);
            if (declaredType is not null && initializerType is not null && !TypeRelations.IsAssignableTo(initializerType, declaredType))
            {
                ReportTypeMismatch(initializerType, declaredType, declaration.Initializer!.Span);
            }

            DeclareLocal(new ValueSymbol(declaration.Name.Value, declaration.Name.Span)
            {
                Type = declaredType ?? initializerType ?? PrimitiveType.Any,
                IsTypeResolved = true,
                IsConst = list.DeclarationKind == SyntaxKind.ConstKeyword,
                VariableDeclaration = declaration,
            });
        }
    }

    private void DeclareLocal(ValueSymbol symbol)
    {
        var scope = _localScopes.Count == 0 ? null : _localScopes.Peek();
        if (scope is null)
        {
            return;
        }

        if (!scope.TryAdd(symbol.Name, symbol))
        {
            Report(symbol.Span, 2300, DiagnosticMessages.Format(2300, symbol.Name));
        }
    }

    private void CheckReturnStatement(ReturnStatementSyntax statement)
    {
        if (statement.Expression is null)
        {
            if (!TypeRelations.IsAssignableTo(PrimitiveType.Undefined, _currentReturnType) && _currentReturnType != PrimitiveType.Void)
            {
                Report(statement.Span, 2322, DiagnosticMessages.Format(2322, "undefined", _currentReturnType.DisplayName));
            }

            return;
        }

        _hasReturnValue = true;
        var expressionType = CheckExpression(statement.Expression);
        if (!TypeRelations.IsAssignableTo(expressionType, _currentReturnType))
        {
                ReportTypeMismatch(expressionType, _currentReturnType, statement.Span);
        }
    }

    private TsType CheckExpression(ExpressionSyntax expression)
    {
        return expression switch
        {
            IdentifierExpressionSyntax identifier => ResolveIdentifier(identifier),
            LiteralExpressionSyntax literal => ResolveLiteral(literal),
            ThisExpressionSyntax => ResolveIdentifierName("this", expression.Span),
            SuperExpressionSyntax => PrimitiveType.Any,
            ObjectLiteralExpressionSyntax objectLiteral => CheckObjectLiteral(objectLiteral),
            ArrayLiteralExpressionSyntax arrayLiteral => CheckArrayLiteral(arrayLiteral),
            ParenthesizedExpressionSyntax parenthesized => CheckExpression(parenthesized.Expression),
            PrefixUnaryExpressionSyntax prefix => CheckPrefixUnary(prefix),
            PostfixUnaryExpressionSyntax postfix => CheckPostfixUnary(postfix),
            BinaryExpressionSyntax binary => CheckBinary(binary),
            ConditionalExpressionSyntax conditional => new UnionType([CheckExpression(conditional.WhenTrue), CheckExpression(conditional.WhenFalse)]),
            CallExpressionSyntax call => CheckCall(call),
            PropertyAccessExpressionSyntax propertyAccess => CheckPropertyAccess(propertyAccess),
            ElementAccessExpressionSyntax elementAccess => CheckElementAccess(elementAccess),
            NewExpressionSyntax newExpression => CheckNew(newExpression),
            AssignmentExpressionSyntax assignment => CheckAssignment(assignment),
            ArrowFunctionSyntax arrow => CheckArrow(arrow),
            AsExpressionSyntax assertion => CheckAssertion(assertion),
            NonNullExpressionSyntax nonNull => RemoveNullish(CheckExpression(nonNull.Expression)),
            FunctionExpressionSyntax functionExpression => CheckFunctionExpression(functionExpression),
            _ => PrimitiveType.Any,
        };
    }

    private TsType ResolveIdentifier(IdentifierExpressionSyntax identifier)
    {
        if (TryLookupValueIncludingGlobals(identifier.Value, out var symbol))
        {
            return ResolveValueUse(symbol, identifier.Value, identifier.Span);
        }

        Report(identifier.Span, 2304, DiagnosticMessages.Format(2304, identifier.Value));
        return ErrorType.Instance;
    }

    private TsType ResolveValueUse(ValueSymbol symbol, string name, TextSpan span)
    {
        if (!symbol.IsTypeResolved)
        {
            ResolveValueSymbolType(symbol, topLevel: false);
        }

        if (symbol is ImportedValueSymbol imported)
        {
            if (imported.Issue is ImportedValueIssue.Missing or ImportedValueIssue.Circular)
            {
                return ErrorType.Instance;
            }

            if (imported.IsTypeOnlyImport)
            {
                Report(span, 1361, DiagnosticMessages.Format(1361, name));
                return ErrorType.Instance;
            }

            if (imported.Issue == ImportedValueIssue.OnlyType)
            {
                Report(span, 2693, DiagnosticMessages.Format(2693, name));
                return ErrorType.Instance;
            }

            if (imported.Issue == ImportedValueIssue.ExportedTypeOnly)
            {
                Report(span, 1362, DiagnosticMessages.Format(1362, name));
                return ErrorType.Instance;
            }
        }
        else if (symbol is NamespaceValueSymbol { IsTypeOnlyImport: true, Target: not null })
        {
            Report(span, 1361, DiagnosticMessages.Format(1361, name));
            return ErrorType.Instance;
        }

        return symbol.Type;
    }

    private TsType ResolveIdentifierName(string name, TextSpan span) => TryLookupValue(name, out var symbol)
        ? symbol.Type
        : ErrorType.Instance;

    private static TsType ResolveLiteral(LiteralExpressionSyntax literal) => literal.Kind switch
    {
        SyntaxKind.StringLiteralExpression => new LiteralType(new ExpressionSyntaxValue(literal.Text ?? string.Empty), PrimitiveType.String),
        SyntaxKind.NumericLiteralExpression => new LiteralType(new ExpressionSyntaxValue(literal.Text ?? string.Empty), PrimitiveType.Number),
        SyntaxKind.BigIntLiteralExpression => PrimitiveType.BigInt,
        SyntaxKind.TrueLiteralExpression => new LiteralType(new ExpressionSyntaxValue("true"), PrimitiveType.Boolean),
        SyntaxKind.FalseLiteralExpression => new LiteralType(new ExpressionSyntaxValue("false"), PrimitiveType.Boolean),
        SyntaxKind.NullLiteralExpression => PrimitiveType.Null,
        _ => PrimitiveType.Any,
    };

    private ObjectType CheckObjectLiteral(ObjectLiteralExpressionSyntax literal)
    {
        var properties = new List<TsProperty>();
        foreach (var element in literal.Properties)
        {
            switch (element)
            {
                case PropertyAssignmentSyntax property:
                    properties.Add(new TsProperty(Unquote(property.Name.Value), CheckExpression(property.Initializer), false, false));
                    break;
                case ShorthandPropertyAssignmentSyntax shorthand:
                    TsType type;
                    if (TryLookupValueIncludingGlobals(shorthand.Name.Value, out var symbol))
                    {
                        type = ResolveValueUse(symbol, shorthand.Name.Value, shorthand.Name.Span);
                    }
                    else
                    {
                        Report(shorthand.Name.Span, 2304, DiagnosticMessages.Format(2304, shorthand.Name.Value));
                        type = ErrorType.Instance;
                    }

                    properties.Add(new TsProperty(shorthand.Name.Value, type, false, false));
                    break;
            }
        }

        return new ObjectType(null, () => properties);
    }

    private ArrayType CheckArrayLiteral(ArrayLiteralExpressionSyntax literal)
    {
        var elementTypes = literal.Elements.Select(CheckExpression).ToArray();
        TsType elementType = elementTypes.Length == 0 ? PrimitiveType.Any : new UnionType(elementTypes);
        return new ArrayType(elementType);
    }

    private TsType CheckPrefixUnary(PrefixUnaryExpressionSyntax expression)
    {
        var operand = CheckExpression(expression.Operand);
        return expression.OperatorToken switch
        {
            SyntaxKind.ExclamationToken => PrimitiveType.Boolean,
            SyntaxKind.TypeOfKeyword => PrimitiveType.String,
            SyntaxKind.DeleteKeyword => PrimitiveType.Boolean,
            SyntaxKind.AwaitKeyword => operand,
            SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken => operand,
            _ => PrimitiveType.Number,
        };
    }

    private TsType CheckPostfixUnary(PostfixUnaryExpressionSyntax expression)
    {
        var operand = CheckExpression(expression.Operand);
        return operand;
    }

    private TsType CheckBinary(BinaryExpressionSyntax expression)
    {
        var left = CheckExpression(expression.Left);
        var right = CheckExpression(expression.Right);
        return expression.OperatorToken switch
        {
            SyntaxKind.PlusToken when IsStringLike(left) || IsStringLike(right) => PrimitiveType.String,
            SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.AsteriskToken or SyntaxKind.SlashToken or SyntaxKind.PercentToken or
                SyntaxKind.AsteriskAsteriskToken or SyntaxKind.AmpersandToken or SyntaxKind.BarToken or SyntaxKind.CaretToken or
                SyntaxKind.LessThanLessThanToken or SyntaxKind.GreaterThanGreaterThanToken or SyntaxKind.GreaterThanGreaterThanGreaterThanToken => PrimitiveType.Number,
            SyntaxKind.EqualsEqualsToken or SyntaxKind.ExclamationEqualsToken or SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.ExclamationEqualsEqualsToken or
                SyntaxKind.LessThanToken or SyntaxKind.LessThanEqualsToken or SyntaxKind.GreaterThanToken or SyntaxKind.GreaterThanEqualsToken or
                SyntaxKind.InKeyword or SyntaxKind.InstanceOfKeyword => PrimitiveType.Boolean,
            SyntaxKind.AmpersandAmpersandToken or SyntaxKind.BarBarToken or SyntaxKind.QuestionQuestionToken => new UnionType([left, right]),
            SyntaxKind.CommaToken => right,
            _ => PrimitiveType.Any,
        };
    }

    private TsType CheckCall(CallExpressionSyntax call)
    {
        var callee = CheckExpression(call.Expression);
        var argumentTypes = call.Arguments.Select(CheckExpression).ToArray();
        if (callee is FunctionType function)
        {
            CheckArguments(function, argumentTypes, call);
            return function.ReturnType;
        }

        return PrimitiveType.Any;
    }

    private void CheckArguments(FunctionType function, IReadOnlyList<TsType> argumentTypes, CallExpressionSyntax call)
    {
        CheckArguments(function.Parameters, argumentTypes, call.Span, call.Arguments.Select(static argument => argument.Span).ToArray());
    }

    private void CheckArguments(
        IReadOnlyList<ParameterType> parameters,
        IReadOnlyList<TsType> argumentTypes,
        TextSpan callSpan,
        IReadOnlyList<TextSpan> argumentSpans)
    {
        var required = parameters.Count(static parameter => !parameter.IsOptional && !parameter.IsRest);
        if (argumentTypes.Count < required || argumentTypes.Count > parameters.Count && parameters.LastOrDefault()?.IsRest != true)
        {
            if (required == parameters.Count)
            {
                Report(callSpan, 2554, DiagnosticMessages.Format(2554, required, argumentTypes.Count));
            }
            else
            {
                Report(callSpan, 2555, DiagnosticMessages.Format(2555, required, argumentTypes.Count));
            }
        }

        for (var i = 0; i < argumentTypes.Count && i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            var target = parameter.IsRest && parameter.Type is ArrayType array ? array.ElementType : parameter.Type;
            if (!TypeRelations.IsAssignableTo(argumentTypes[i], target))
            {
                ReportTypeMismatch(argumentTypes[i], target, argumentSpans[i]);
            }
        }
    }

    private TsType CheckPropertyAccess(PropertyAccessExpressionSyntax access)
    {
        var expressionType = CheckExpression(access.Expression);
        if (expressionType is ModuleNamespaceType namespaceType)
        {
            return CheckNamespacePropertyAccess(namespaceType, access);
        }

        if (expressionType is ObjectType objectType)
        {
            var property = objectType.Properties.FirstOrDefault(item => item.Name == access.Name.Value);
            if (property is not null)
            {
                return property.IsOptional ? (TsType)new UnionType([property.Type, PrimitiveType.Undefined]) : property.Type;
            }

            if (objectType.IndexValueType is { } indexValueType)
            {
                return indexValueType;
            }
        }

        if (expressionType is ArrayType && access.Name.Value is "length" or "toString" or "map" or "filter" or "reduce" or "forEach" or "slice" or "push")
        {
            return access.Name.Value == "length" ? PrimitiveType.Number : PrimitiveType.Any;
        }

        if (expressionType.IsAny || expressionType is PrimitiveType { DisplayName: "object" })
        {
            return PrimitiveType.Any;
        }

        Report(access.Name.Span, 2339, DiagnosticMessages.Format(2339, access.Name.Value, expressionType.DisplayName));
        return ErrorType.Instance;
    }

    private TsType CheckNamespacePropertyAccess(ModuleNamespaceType namespaceType, PropertyAccessExpressionSyntax access)
    {
        var result = _linkContext?.LookupExport(namespaceType.Target, access.Name.Value);
        if (result.HasValue &&
            result.Value.Status == ExportLookupStatus.Found &&
            result.Value.Binding is { IsTypeOnly: false, ValueSymbol: { } valueSymbol, Owner: { } owner })
        {
            owner.Module.Checker.ResolveValueSymbolType(valueSymbol, topLevel: false);
            if (valueSymbol is ImportedValueSymbol imported && imported.Issue != ImportedValueIssue.None)
            {
                if (imported.Issue == ImportedValueIssue.OnlyType)
                {
                    Report(access.Name.Span, 2693, DiagnosticMessages.Format(2693, access.Name.Value));
                }

                return ErrorType.Instance;
            }

            return valueSymbol.Type;
        }

        Report(access.Name.Span, 2339, DiagnosticMessages.Format(2339, access.Name.Value, namespaceType.DisplayName));
        return ErrorType.Instance;
    }

    private TsType CheckElementAccess(ElementAccessExpressionSyntax access)
    {
        var expressionType = CheckExpression(access.Expression);
        CheckExpression(access.ArgumentExpression);
        return expressionType switch
        {
            ArrayType array => array.ElementType,
            TupleType tuple => tuple.ElementTypes.Count == 0 ? PrimitiveType.Undefined : new UnionType(tuple.ElementTypes),
            PrimitiveType { DisplayName: "string" } => PrimitiveType.String,
            _ => PrimitiveType.Any,
        };
    }

    private TsType CheckNew(NewExpressionSyntax expression)
    {
        var argumentTypes = expression.Arguments.Select(CheckExpression).ToArray();
        var callee = CheckExpression(expression.Expression);
        if (callee is ConstructorType constructor)
        {
            CheckArguments(
                constructor.Parameters,
                argumentTypes,
                expression.Span,
                expression.Arguments.Select(static argument => argument.Span).ToArray());
            return constructor.InstanceType;
        }

        return callee is ObjectType objectType ? new ObjectType(objectType.Name) : new ObjectType(null);
    }

    private TsType CheckAssignment(AssignmentExpressionSyntax assignment)
    {
        var left = CheckExpression(assignment.Left);
        var right = CheckExpression(assignment.Right);
        if (assignment.OperatorToken == SyntaxKind.EqualsToken && !TypeRelations.IsAssignableTo(right, left))
        {
            ReportTypeMismatch(right, left, assignment.Span);
        }

        return right;
    }

    private FunctionType CheckArrow(ArrowFunctionSyntax arrow)
    {
        var environment = _resolver.CreateTypeArgumentMap(arrow.TypeParameters);
        var parameters = arrow.Parameters
            .Select(parameter => new ParameterType(
                parameter.Name.Value,
                parameter.Type is null ? PrimitiveType.Any : _resolver.ResolveType(parameter.Type, environment),
                parameter.IsOptional || parameter.Initializer is not null,
                parameter.IsRest))
            .ToArray();
        _localScopes.Push(new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
        for (var i = 0; i < arrow.Parameters.Count; i++)
        {
            _localScopes.Peek()[arrow.Parameters[i].Name.Value] = new ValueSymbol(arrow.Parameters[i].Name.Value, arrow.Parameters[i].Name.Span)
            {
                Type = parameters[i].Type,
                IsTypeResolved = true,
            };
        }

        var explicitReturnType = arrow.ReturnType is null ? null : _resolver.ResolveType(arrow.ReturnType, environment);
        var previousReturn = _currentReturnType;
        var previousHasReturn = _hasReturnValue;
        _currentReturnType = explicitReturnType ?? PrimitiveType.Any;
        _hasReturnValue = false;
        TsType returnType;
        try
        {
            if (arrow.Body is ExpressionSyntax bodyExpression)
            {
                var expressionType = CheckExpression(bodyExpression);
                if (explicitReturnType is not null)
                {
                    if (!TypeRelations.IsAssignableTo(expressionType, explicitReturnType))
                    {
                        ReportTypeMismatch(expressionType, explicitReturnType, bodyExpression.Span);
                    }

                    returnType = explicitReturnType;
                }
                else
                {
                    returnType = expressionType;
                }
            }
            else if (arrow.Body is BlockSyntax bodyBlock)
            {
                CheckStatement(bodyBlock);
                if (explicitReturnType is not null &&
                    !explicitReturnType.IsAny &&
                    explicitReturnType != PrimitiveType.Void &&
                    explicitReturnType != PrimitiveType.Undefined &&
                    !_hasReturnValue)
                {
                    Report(arrow.Span, 2355, DiagnosticMessages.Format(2355));
                }

                returnType = explicitReturnType ?? PrimitiveType.Any;
            }
            else
            {
                returnType = explicitReturnType ?? PrimitiveType.Any;
            }
        }
        finally
        {
            _currentReturnType = previousReturn;
            _hasReturnValue = previousHasReturn;
            _localScopes.Pop();
        }

        return new FunctionType(
            parameters,
            returnType,
            typeParameterNames: arrow.TypeParameters.Select(static parameter => parameter.Name.Value).ToArray());
    }

    private TsType CheckAssertion(AsExpressionSyntax assertion)
    {
        var sourceType = CheckExpression(assertion.Expression);
        var targetType = _resolver.ResolveType(assertion.Type);
        if (assertion.Kind == SyntaxKind.SatisfiesExpression && !TypeRelations.IsAssignableTo(sourceType, targetType))
        {
            ReportTypeMismatch(sourceType, targetType, assertion.Expression.Span);
        }

        return assertion.Kind == SyntaxKind.SatisfiesExpression ? sourceType : targetType;
    }

    private bool TryLookupValue(string name, out ValueSymbol symbol)
    {
        foreach (var scope in _localScopes)
        {
            if (scope.TryGetValue(name, out symbol!))
            {
                return true;
            }
        }

        return _values.TryGetValue(name, out symbol!);
    }

    private bool TryLookupValueIncludingGlobals(string name, out ValueSymbol symbol)
    {
        if (TryLookupValue(name, out symbol))
        {
            return true;
        }

        return _libraries is not null && _libraries.TryGetValue(name, out symbol!);
    }

    private void ReportTypeMismatch(TsType source, TsType target, TextSpan span)
    {
        Report(span, 2322, DiagnosticMessages.Format(2322, source.DisplayName, target.DisplayName));
    }

    private void Report(TextSpan span, int code, string message) => _diagnostics.ReportError(_sourceFile.Source, span, code, message);

    private static bool IsStringLike(TsType type) => type is PrimitiveType { DisplayName: "string" } ||
        type is LiteralType { BaseType.DisplayName: "string" } ||
        type is ArrayType or TupleType;

    private static TsType RemoveNullish(TsType type)
    {
        if (type is not UnionType union)
        {
            return type is PrimitiveType { DisplayName: "null" or "undefined" } ? PrimitiveType.Never : type;
        }

        return new UnionType(union.Types.Where(static item => item is not PrimitiveType { DisplayName: "null" or "undefined" }));
    }

    private static string Unquote(string value) => value.Length >= 2 && (value[0] == '\'' || value[0] == '"') ? value[1..^1] : value;
}
