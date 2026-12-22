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
        DiagnosticBag diagnostics)
    {
        SourceFile = sourceFile;
        Types = types;
        Values = values;
        Diagnostics = diagnostics;
    }

    public SourceFileSyntax SourceFile { get; }

    public IReadOnlyDictionary<string, TypeSymbol> Types { get; }

    public IReadOnlyDictionary<string, ValueSymbol> Values { get; }

    public DiagnosticBag Diagnostics { get; }
}

public sealed class Checker
{
    private readonly SourceFileSyntax _sourceFile;
    private readonly DiagnosticBag _diagnostics;
    private readonly Dictionary<string, TypeSymbol> _types = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ValueSymbol> _values = new(StringComparer.Ordinal);
    private readonly Stack<Dictionary<string, ValueSymbol>> _localScopes = new();
    private readonly TypeResolver _resolver;
    private TsType _currentReturnType = PrimitiveType.Any;
    private bool _hasReturnValue;

    public Checker(SourceFileSyntax sourceFile, DiagnosticBag diagnostics)
    {
        _sourceFile = sourceFile;
        _diagnostics = diagnostics;
        _resolver = new TypeResolver(sourceFile.Source, diagnostics, _types, _values);
    }

    public SemanticModel Check()
    {
        RegisterTypeDeclarations();
        RegisterValueDeclarations();
        ResolveTopLevelValueTypes();
        CheckTopLevelStatements();
        return new SemanticModel(_sourceFile, _types, _values, _diagnostics);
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
            ResolveValueSymbolType(symbol, topLevel: true);
        }
    }

    private void ResolveValueSymbolType(ValueSymbol symbol, bool topLevel)
    {
        if (symbol.IsTypeResolved)
        {
            return;
        }

        symbol.IsTypeResolved = true;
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

    private FunctionType ResolveFunctionSignature(FunctionDeclarationSyntax declaration)
    {
        var parameters = declaration.Parameters
            .Select(parameter => new ParameterType(
                parameter.Name.Value,
                parameter.Type is null ? PrimitiveType.Any : _resolver.ResolveType(parameter.Type),
                parameter.IsOptional || parameter.Initializer is not null,
                parameter.IsRest))
            .ToArray();
        var returnType = declaration.ReturnType is null ? PrimitiveType.Any : _resolver.ResolveType(declaration.ReturnType);
        return new FunctionType(parameters, returnType, declaration.Name.Value);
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
            ReportTypeMismatch(expressionType, _currentReturnType, statement.Expression.Span);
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
            FunctionExpressionSyntax functionExpression => ResolveFunctionSignature(functionExpression.Declaration),
            _ => PrimitiveType.Any,
        };
    }

    private TsType ResolveIdentifier(IdentifierExpressionSyntax identifier)
    {
        if (TryLookupValue(identifier.Value, out var symbol))
        {
            if (!symbol.IsTypeResolved && symbol.VariableDeclaration is not null)
            {
                ResolveValueSymbolType(symbol, topLevel: false);
            }

            return symbol.Type;
        }

        Report(identifier.Span, 2304, DiagnosticMessages.Format(2304, identifier.Value));
        return ErrorType.Instance;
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
                    var type = TryLookupValue(shorthand.Name.Value, out var symbol) ? symbol.Type : ErrorType.Instance;
                    if (!TryLookupValue(shorthand.Name.Value, out _))
                    {
                        Report(shorthand.Name.Span, 2304, DiagnosticMessages.Format(2304, shorthand.Name.Value));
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
        var required = function.Parameters.Count(static parameter => !parameter.IsOptional && !parameter.IsRest);
        if (argumentTypes.Count < required || argumentTypes.Count > function.Parameters.Count && function.Parameters.LastOrDefault()?.IsRest != true)
        {
            if (required == function.Parameters.Count)
            {
                Report(call.Span, 2554, DiagnosticMessages.Format(2554, required, argumentTypes.Count));
            }
            else
            {
                Report(call.Span, 2555, DiagnosticMessages.Format(2555, required, argumentTypes.Count));
            }
        }

        for (var i = 0; i < argumentTypes.Count && i < function.Parameters.Count; i++)
        {
            var parameter = function.Parameters[i];
            var target = parameter.IsRest && parameter.Type is ArrayType array ? array.ElementType : parameter.Type;
            if (!TypeRelations.IsAssignableTo(argumentTypes[i], target))
            {
                ReportTypeMismatch(argumentTypes[i], target, call.Arguments[i].Span);
            }
        }
    }

    private TsType CheckPropertyAccess(PropertyAccessExpressionSyntax access)
    {
        var expressionType = CheckExpression(access.Expression);
        if (expressionType is ObjectType objectType)
        {
            var property = objectType.Properties.FirstOrDefault(item => item.Name == access.Name.Value);
            if (property is not null)
            {
                return property.IsOptional ? (TsType)new UnionType([property.Type, PrimitiveType.Undefined]) : property.Type;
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
        foreach (var argument in expression.Arguments)
        {
            CheckExpression(argument);
        }

        var callee = CheckExpression(expression.Expression);
        return callee is ObjectType objectType ? new ObjectType(objectType.Name) : new ObjectType(null);
    }

    private TsType CheckAssignment(AssignmentExpressionSyntax assignment)
    {
        var left = CheckExpression(assignment.Left);
        var right = CheckExpression(assignment.Right);
        if (assignment.OperatorToken == SyntaxKind.EqualsToken && !TypeRelations.IsAssignableTo(right, left))
        {
            ReportTypeMismatch(right, left, assignment.Right.Span);
        }

        return right;
    }

    private FunctionType CheckArrow(ArrowFunctionSyntax arrow)
    {
        var parameters = arrow.Parameters
            .Select(parameter => new ParameterType(
                parameter.Name.Value,
                parameter.Type is null ? PrimitiveType.Any : _resolver.ResolveType(parameter.Type),
                parameter.IsOptional || parameter.Initializer is not null,
                parameter.IsRest))
            .ToArray();
        TsType returnType;
        if (arrow.ReturnType is not null)
        {
            returnType = _resolver.ResolveType(arrow.ReturnType);
        }
        else
        {
            returnType = arrow.Body is ExpressionSyntax bodyExpression ? CheckExpression(bodyExpression) : PrimitiveType.Any;
        }

        return new FunctionType(parameters, returnType);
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
