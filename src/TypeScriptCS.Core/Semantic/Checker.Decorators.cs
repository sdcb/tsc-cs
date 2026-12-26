using TypeScriptCS.Diagnostics;
using TypeScriptCS.StringUtil;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private readonly HashSet<ClassDeclarationSyntax> _checkedClassDecoratorScopes =
        new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<DecoratorSyntax> _grammarCheckedDecorators =
        new(ReferenceEqualityComparer.Instance);
    private int _deferredDecoratorIdentifierUseDepth;
    private int _nonIifeFunctionDepth;
    private bool _requiresTypedPropertyDescriptor;

    internal bool RequiresTypedPropertyDescriptor => _requiresTypedPropertyDescriptor;

    private enum DecoratorUseContext
    {
        Class,
        Property,
        MemberOrParameter,
        Accessor,
    }

    // Provenance: pinned typescript-go internal/checker/checker.go
    // checkResolvedBlockScopedVariable / isBlockScopedNameDeclaredBeforeUse.
    // Decorators evaluate before the class binding is initialized: direct references
    // (including immediately invoked functions) report the block-scoped/class/enum
    // use-before diagnostics, while deferred references inside non-IIFE functions are allowed.
    // This runs after InitializeTopLevelFlow so definite-assignment checks (TS2454) see the
    // same pre-declaration flow state as ordinary source-order references.
    private void CheckClassDecoratorUseBeforeDeclaration(ClassDeclarationSyntax declaration, bool inAmbientContext)
    {
        if (!_checkedClassDecoratorScopes.Add(declaration) ||
            inAmbientContext ||
            (declaration.Modifiers & SyntaxModifiers.Declare) != 0 ||
            _module?.IsDeclarationFile == true ||
            _sourceFile.Source.FilePath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        foreach (var decorator in declaration.Decorators)
        {
            WalkDecoratorExpression(
                declaration,
                decorator.Expression,
                new HashSet<string>(StringComparer.Ordinal),
                DecoratorUseContext.Class);
        }

        foreach (var member in declaration.Members)
        {
            var memberContext = member switch
            {
                PropertyDeclarationSyntax => DecoratorUseContext.Property,
                GetAccessorDeclarationSyntax or SetAccessorDeclarationSyntax => DecoratorUseContext.Accessor,
                _ => DecoratorUseContext.MemberOrParameter,
            };
            foreach (var decorator in member.Decorators)
            {
                WalkDecoratorExpression(
                    declaration,
                    decorator.Expression,
                    new HashSet<string>(StringComparer.Ordinal),
                    memberContext);
            }

            IReadOnlyList<ParameterSyntax>? parameters = member switch
            {
                ConstructorDeclarationSyntax constructor => constructor.Parameters,
                MethodDeclarationSyntax method => method.Parameters,
                GetAccessorDeclarationSyntax getter => getter.Parameters,
                SetAccessorDeclarationSyntax setter => setter.Parameters,
                _ => null,
            };
            if (parameters is null)
            {
                continue;
            }

            foreach (var parameter in parameters)
            {
                foreach (var decorator in parameter.Decorators)
                {
                    WalkDecoratorExpression(
                        declaration,
                        decorator.Expression,
                        new HashSet<string>(StringComparer.Ordinal),
                        DecoratorUseContext.MemberOrParameter);
                }
            }
        }
    }

    private void CheckDecoratorIdentifierUse(
        ClassDeclarationSyntax currentClass,
        string name,
        TextSpan span,
        IReadOnlySet<string> shadowed,
        DecoratorUseContext context)
    {
        if (shadowed.Contains(name) || !TryLookupValueIncludingGlobals(name, out var symbol))
        {
            return;
        }

        var target = symbol.ClassDeclaration ??
            (symbol.DeclarationTypeSymbol as ClassSymbol)?.Declaration;
        if (context == DecoratorUseContext.Accessor &&
            !ReferenceEquals(target, currentClass))
        {
            // Provenance: pinned typescript-go internal/checker/checker.go
            // isUsedInFunctionOrInstanceProperty; accessor decorators are function-like
            // and defer forward declarations. A standard decorator's reference to its own
            // class is the evaluated class binding and remains an error, including in an IIFE.
            return;
        }

        if (target is not null)
        {
            if (!ReferenceEquals(target.Source, _sourceFile.Source) ||
                (target.Modifiers & SyntaxModifiers.Declare) != 0)
            {
                return;
            }

            if (ReferenceEquals(target, currentClass))
            {
                // Legacy decorators do not report self references in their own decorators.
                if (Options?.EffectiveExperimentalDecorators == true)
                {
                    return;
                }
            }
            else if (target.Span.Start <= span.Start || _functionNestingDepth > 0)
            {
                return;
            }

            Report(span, 2449, DiagnosticMessages.Format(2449, name));
            return;
        }

        var enumDeclaration = symbol.EnumDeclaration ??
            (symbol.DeclarationTypeSymbol as EnumSymbol)?.Declaration;
        if (enumDeclaration is not null)
        {
            if (ReferenceEquals(enumDeclaration.Source, _sourceFile.Source) &&
                (enumDeclaration.Modifiers & SyntaxModifiers.Declare) == 0 &&
                enumDeclaration.Span.Start > span.Start &&
                (_functionNestingDepth == 0 || IsSymbolDeclaredInCurrentFunctionScope(symbol)))
            {
                Report(span, 2450, DiagnosticMessages.Format(2450, name));
            }

            return;
        }

        if (IsBlockScopedUsedBeforeDeclaration(symbol, span))
        {
            Report(span, 2448, DiagnosticMessages.Format(2448, name));
        }

        // Provenance: pinned typescript-go internal/checker/checker.go checkIdentifier.
        // Only decorators evaluated in the enclosing control-flow container (class
        // decorators, including IIFE expressions) run definite-assignment analysis against
        // that container. Member and parameter decorators are contained by a property or
        // method/function-like node, so an initialized outer variable is assumed initialized.
        if (context == DecoratorUseContext.Class &&
            _nonNullOperandDepth == 0 &&
            _flow.Assigned.TryGetValue(symbol, out var assigned) &&
            !assigned &&
            !IsBenignUnassigned(symbol))
        {
            Report(span, 2454, DiagnosticMessages.Format(2454, name));
        }
    }

    private bool IsSymbolDeclaredInCurrentFunctionScope(ValueSymbol symbol)
    {
        foreach (var scope in _localScopes)
        {
            foreach (var candidate in scope.Values)
            {
                if (ReferenceEquals(candidate, symbol))
                {
                    return true;
                }
            }

            if (_functionBodyValueScopes.Contains(scope))
            {
                return false;
            }
        }

        return false;
    }

    private void CheckDecoratorPropertyUseBeforeInitialization(
        ClassDeclarationSyntax currentClass,
        PropertyAccessExpressionSyntax access,
        IReadOnlySet<string> shadowed)
    {
        var receiver = UnwrapParentheses(access.Expression);
        if (receiver is not IdentifierExpressionSyntax identifier ||
            shadowed.Contains(identifier.Value) ||
            !TryLookupValueIncludingGlobals(identifier.Value, out var receiverSymbol))
        {
            return;
        }

        var classDeclaration = receiverSymbol.ClassDeclaration ??
            (receiverSymbol.DeclarationTypeSymbol as ClassSymbol)?.Declaration;
        if (_nonIifeFunctionDepth > 0 && !ReferenceEquals(classDeclaration, currentClass))
        {
            return;
        }

        var enumDeclaration = receiverSymbol.EnumDeclaration ??
            (receiverSymbol.DeclarationTypeSymbol as EnumSymbol)?.Declaration;
        var propertyName = Unquote(access.Name.Value);
        if (enumDeclaration is not null)
        {
            if (!ReferenceEquals(enumDeclaration.Source, _sourceFile.Source) ||
                (enumDeclaration.Modifiers & SyntaxModifiers.Declare) != 0)
            {
                return;
            }

            // Provenance: pinned typescript-go internal/checker/checker.go
            // checkPropertyNotUsedBeforeDeclaration. A property access inside a property
            // decorator runs while the property initializer is being evaluated; referencing an
            // enum member declared later is reported on the accessed property name.
            var declarations = (receiverSymbol.DeclarationTypeSymbol as EnumSymbol)?.AllDeclarations ??
                receiverSymbol.EnumDeclarations;
            foreach (var declaration in declarations)
            {
                var member = declaration.Members.FirstOrDefault(candidate =>
                    Unquote(candidate.Name.Value) == propertyName);
                if (member is null)
                {
                    continue;
                }

                if (member.Name.Span.Start > access.Name.Span.Start)
                {
                    Report(access.Name.Span, 2729, DiagnosticMessages.Format(2729, propertyName));
                }

                return;
            }

            return;
        }

        if (TypeRelations.Materialize(receiverSymbol.Type) is ModuleNamespaceType namespaceType)
        {
            var resolution = namespaceType.Target.ResolveExportCore(
                propertyName,
                new HashSet<ExportLookupKey>());
            if (resolution.Status == ExportLookupStatus.Found &&
                resolution.Binding?.ValueSymbol is { } memberSymbol &&
                memberSymbol.Span.Start > access.Name.Span.Start)
            {
                Report(access.Name.Span, 2729, DiagnosticMessages.Format(2729, propertyName));
            }

            return;
        }

        if (classDeclaration is not null &&
            ReferenceEquals(classDeclaration.Source, _sourceFile.Source) &&
            (classDeclaration.Modifiers & SyntaxModifiers.Declare) == 0)
        {
            var member = classDeclaration.Members.FirstOrDefault(candidate =>
                Unquote(GetDecoratorMemberName(candidate)?.Value ?? string.Empty) == propertyName);
            var eligible = member switch
            {
                PropertyDeclarationSyntax property =>
                    (property.Modifiers & SyntaxModifiers.Static) != 0 &&
                    !(property.IsOptional && (property.Modifiers & SyntaxModifiers.Accessor) == 0),
                GetAccessorDeclarationSyntax getter =>
                    (getter.Modifiers & SyntaxModifiers.Static) != 0,
                SetAccessorDeclarationSyntax setter =>
                    (setter.Modifiers & SyntaxModifiers.Static) != 0,
                _ => false,
            };
            if (eligible &&
                member is not null &&
                GetDecoratorMemberName(member) is { } memberName &&
                memberName.Span.Start > access.Name.Span.Start)
            {
                Report(access.Name.Span, 2729, DiagnosticMessages.Format(2729, propertyName));
            }
        }
    }

    private TsType CheckDecoratorExpressionWithOuterFlow(ExpressionSyntax expression, bool deferIdentifierUse = false)
    {
        _decoratorOuterFlowDepth++;
        if (deferIdentifierUse)
        {
            _deferredDecoratorIdentifierUseDepth++;
        }

        try
        {
            return CheckExpression(expression);
        }
        finally
        {
            _decoratorOuterFlowDepth--;
            if (deferIdentifierUse)
            {
                _deferredDecoratorIdentifierUseDepth--;
            }
        }
    }

    private void WalkDecoratorExpression(
        ClassDeclarationSyntax currentClass,
        ExpressionSyntax expression,
        IReadOnlySet<string> shadowed,
        DecoratorUseContext context)
    {
        switch (expression)
        {
            case IdentifierExpressionSyntax identifier:
                CheckDecoratorIdentifierUse(currentClass, identifier.Value, identifier.Span, shadowed, context);
                return;
            case ParenthesizedExpressionSyntax parenthesized:
                WalkDecoratorExpression(currentClass, parenthesized.Expression, shadowed, context);
                return;
            case CallExpressionSyntax call:
                var callee = UnwrapParentheses(call.Expression);
                if (callee is ArrowFunctionSyntax arrow)
                {
                    WalkInvokedDecoratorArrow(currentClass, arrow, shadowed, context);
                }
                else if (callee is FunctionExpressionSyntax functionExpression)
                {
                    WalkInvokedDecoratorFunction(currentClass, functionExpression, shadowed, context);
                }
                else
                {
                    WalkDecoratorExpression(currentClass, call.Expression, shadowed, context);
                }

                foreach (var argument in call.Arguments)
                {
                    WalkDecoratorExpression(currentClass, argument, shadowed, context);
                }

                return;
            case ArrowFunctionSyntax:
            case FunctionExpressionSyntax:
                // Non-IIFE function bodies are deferred until invoked later.
                return;
            case PropertyAccessExpressionSyntax propertyAccess:
                if (context == DecoratorUseContext.Property)
                {
                    CheckDecoratorPropertyUseBeforeInitialization(currentClass, propertyAccess, shadowed);
                }

                WalkDecoratorExpression(currentClass, propertyAccess.Expression, shadowed, context);
                return;
            case ElementAccessExpressionSyntax elementAccess:
                WalkDecoratorExpression(currentClass, elementAccess.Expression, shadowed, context);
                WalkDecoratorExpression(currentClass, elementAccess.ArgumentExpression, shadowed, context);
                return;
            case NewExpressionSyntax newExpression:
                WalkDecoratorExpression(currentClass, newExpression.Expression, shadowed, context);
                foreach (var argument in newExpression.Arguments)
                {
                    WalkDecoratorExpression(currentClass, argument, shadowed, context);
                }

                return;
            case BinaryExpressionSyntax binary:
                WalkDecoratorExpression(currentClass, binary.Left, shadowed, context);
                WalkDecoratorExpression(currentClass, binary.Right, shadowed, context);
                return;
            case AssignmentExpressionSyntax assignment:
                WalkDecoratorExpression(currentClass, assignment.Left, shadowed, context);
                WalkDecoratorExpression(currentClass, assignment.Right, shadowed, context);
                return;
            case ConditionalExpressionSyntax conditional:
                WalkDecoratorExpression(currentClass, conditional.Condition, shadowed, context);
                WalkDecoratorExpression(currentClass, conditional.WhenTrue, shadowed, context);
                WalkDecoratorExpression(currentClass, conditional.WhenFalse, shadowed, context);
                return;
            case PrefixUnaryExpressionSyntax prefix:
                WalkDecoratorExpression(currentClass, prefix.Operand, shadowed, context);
                return;
            case PostfixUnaryExpressionSyntax postfix:
                WalkDecoratorExpression(currentClass, postfix.Operand, shadowed, context);
                return;
            case AsExpressionSyntax asExpression:
                WalkDecoratorExpression(currentClass, asExpression.Expression, shadowed, context);
                return;
            case TypeAssertionExpressionSyntax typeAssertion:
                WalkDecoratorExpression(currentClass, typeAssertion.Expression, shadowed, context);
                return;
            case NonNullExpressionSyntax nonNull:
                WalkDecoratorExpression(currentClass, nonNull.Expression, shadowed, context);
                return;
            case InstantiationExpressionSyntax instantiation:
                WalkDecoratorExpression(currentClass, instantiation.Expression, shadowed, context);
                return;
            case SpreadElementSyntax spread:
                WalkDecoratorExpression(currentClass, spread.Expression, shadowed, context);
                return;
            case YieldExpressionSyntax { Expression: { } yielded }:
                WalkDecoratorExpression(currentClass, yielded, shadowed, context);
                return;
            case ArrayLiteralExpressionSyntax array:
                foreach (var element in array.Elements)
                {
                    WalkDecoratorExpression(currentClass, element, shadowed, context);
                }

                return;
            case ObjectLiteralExpressionSyntax literal:
                foreach (var property in literal.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax assignment:
                            if (assignment.Name is ComputedPropertyNameSyntax computed)
                            {
                                WalkDecoratorExpression(currentClass, computed.Expression, shadowed, context);
                            }

                            WalkDecoratorExpression(currentClass, assignment.Initializer, shadowed, context);
                            break;
                        case ShorthandPropertyAssignmentSyntax shorthand:
                            CheckDecoratorIdentifierUse(
                                currentClass,
                                shorthand.Name.Value,
                                shorthand.Name.Span,
                                shadowed,
                                context);
                            if (shorthand.Initializer is not null)
                            {
                                WalkDecoratorExpression(currentClass, shorthand.Initializer, shadowed, context);
                            }

                            break;
                        case SpreadAssignmentSyntax spreadAssignment:
                            WalkDecoratorExpression(currentClass, spreadAssignment.Expression, shadowed, context);
                            break;
                        case MethodDeclarationSyntax method:
                            if (method.Name is ComputedPropertyNameSyntax methodComputed)
                            {
                                WalkDecoratorExpression(currentClass, methodComputed.Expression, shadowed, context);
                            }

                            break;
                        case GetAccessorDeclarationSyntax getter:
                            if (getter.Name is ComputedPropertyNameSyntax getterComputed)
                            {
                                WalkDecoratorExpression(currentClass, getterComputed.Expression, shadowed, context);
                            }

                            break;
                        case SetAccessorDeclarationSyntax setter:
                            if (setter.Name is ComputedPropertyNameSyntax setterComputed)
                            {
                                WalkDecoratorExpression(currentClass, setterComputed.Expression, shadowed, context);
                            }

                            break;
                    }
                }

                return;
            case TemplateExpressionSyntax template:
                foreach (var span in template.Spans)
                {
                    WalkDecoratorExpression(currentClass, span.Expression, shadowed, context);
                }

                return;
            case TaggedTemplateExpressionSyntax tagged:
                WalkDecoratorExpression(currentClass, tagged.Tag, shadowed, context);
                WalkDecoratorExpression(currentClass, tagged.Template, shadowed, context);
                return;
        }
    }

    private void WalkInvokedDecoratorArrow(
        ClassDeclarationSyntax currentClass,
        ArrowFunctionSyntax arrow,
        IReadOnlySet<string> shadowed,
        DecoratorUseContext context)
    {
        var nestedContext = context == DecoratorUseContext.Property
            ? DecoratorUseContext.MemberOrParameter
            : context;
        var inner = new HashSet<string>(shadowed, StringComparer.Ordinal);
        foreach (var parameter in arrow.Parameters)
        {
            CollectBindingNames(parameter.Name, inner);
        }

        foreach (var parameter in arrow.Parameters)
        {
            if (parameter.Initializer is not null)
            {
                WalkDecoratorExpression(currentClass, parameter.Initializer, inner, nestedContext);
            }
        }

        if (arrow.Body is ExpressionSyntax bodyExpression)
        {
            WalkDecoratorExpression(currentClass, bodyExpression, inner, nestedContext);
        }
        else if (arrow.Body is BlockSyntax bodyBlock)
        {
            WalkDecoratorBlock(currentClass, bodyBlock, inner, nestedContext);
        }
    }

    private void WalkInvokedDecoratorFunction(
        ClassDeclarationSyntax currentClass,
        FunctionExpressionSyntax expression,
        IReadOnlySet<string> shadowed,
        DecoratorUseContext context)
    {
        var nestedContext = context == DecoratorUseContext.Property
            ? DecoratorUseContext.MemberOrParameter
            : context;
        var declaration = expression.Declaration;
        var inner = new HashSet<string>(shadowed, StringComparer.Ordinal);
        foreach (var parameter in declaration.Parameters)
        {
            CollectBindingNames(parameter.Name, inner);
        }

        if (declaration.Name.Value.Length > 0)
        {
            inner.Add(declaration.Name.Value);
        }

        if (declaration.Body is not null)
        {
            WalkDecoratorBlock(currentClass, declaration.Body, inner, nestedContext);
        }
    }

    private void WalkDecoratorBlock(
        ClassDeclarationSyntax currentClass,
        BlockSyntax block,
        IReadOnlySet<string> shadowed,
        DecoratorUseContext context)
    {
        var inner = new HashSet<string>(shadowed, StringComparer.Ordinal);
        foreach (var statement in block.Statements)
        {
            switch (statement)
            {
                case VariableStatementSyntax variableStatement:
                    foreach (var declaration in variableStatement.DeclarationList.Declarations)
                    {
                        CollectBindingNames(declaration.Name, inner);
                    }

                    break;
                case FunctionDeclarationSyntax function:
                    inner.Add(function.Name.Value);
                    break;
                case ClassDeclarationSyntax { Name: { } className }:
                    inner.Add(className.Value);
                    break;
            }
        }

        foreach (var statement in block.Statements)
        {
            switch (statement)
            {
                case BlockSyntax nestedBlock:
                    WalkDecoratorBlock(currentClass, nestedBlock, inner, context);
                    break;
                case VariableStatementSyntax variableStatement:
                    foreach (var declaration in variableStatement.DeclarationList.Declarations)
                    {
                        if (declaration.Initializer is not null)
                        {
                            WalkDecoratorExpression(currentClass, declaration.Initializer, inner, context);
                        }
                    }

                    break;
                case ExpressionStatementSyntax expressionStatement:
                    WalkDecoratorExpression(currentClass, expressionStatement.Expression, inner, context);
                    break;
                case ReturnStatementSyntax { Expression: { } returnExpression }:
                    WalkDecoratorExpression(currentClass, returnExpression, inner, context);
                    break;
                case ThrowStatementSyntax throwStatement:
                    WalkDecoratorExpression(currentClass, throwStatement.Expression, inner, context);
                    break;
            }
        }
    }

    private void CheckStandardParameterDecorators(IReadOnlyList<ClassElementSyntax> members)
    {
        foreach (var member in members)
        {
            IReadOnlyList<ParameterSyntax>? parameters = member switch
            {
                ConstructorDeclarationSyntax constructor => constructor.Parameters,
                MethodDeclarationSyntax method => method.Parameters,
                GetAccessorDeclarationSyntax getter => getter.Parameters,
                SetAccessorDeclarationSyntax setter => setter.Parameters,
                _ => null,
            };
            if (parameters is null)
            {
                continue;
            }

            foreach (var parameter in parameters)
            {
                if (parameter.Decorators.Count > 0)
                {
                    Report(parameter.Decorators[0].Span, 1206, DiagnosticMessages.Format(1206));
                }
            }
        }
    }

    private void CheckStandardClassMemberDecorators(IReadOnlyList<ClassElementSyntax> members)
    {
        // Provenance: pinned typescript-go internal/checker/grammarchecks.go
        // checkGrammarModifiers and internal/ast/utilities.go NodeCanBeDecorated.
        foreach (var member in members)
        {
            if (!member.HasDecorators)
            {
                continue;
            }

            if (member is MethodDeclarationSyntax { Body: null } method)
            {
                Report(method.Decorators[0].Span, 1249, DiagnosticMessages.Format(1249));
                continue;
            }

            var valid = member switch
            {
                PropertyDeclarationSyntax property =>
                    (property.Modifiers & (SyntaxModifiers.Abstract | SyntaxModifiers.Declare)) == 0,
                MethodDeclarationSyntax => true,
                GetAccessorDeclarationSyntax { Body: not null } or
                    SetAccessorDeclarationSyntax { Body: not null } => true,
                _ => false,
            };
            if (!valid)
            {
                Report(member.Decorators[0].Span, 1206, DiagnosticMessages.Format(1206));
            }
        }
    }

    private void CheckLegacyMethodDecorator(DecoratorSyntax decorator, bool deferIdentifierUse = false)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go resolveDecorator,
        // isPotentiallyUncalledDecorator and getLegacyDecoratorArgumentCount. Legacy method
        // and accessor decorators accept two runtime arguments when all callable signatures
        // take at most two parameters; otherwise the runtime supplies the descriptor as a third.
        var decoratorType = TypeRelations.Materialize(
            CheckDecoratorExpressionWithOuterFlow(decorator.Expression, deferIdentifierUse));
        IReadOnlyList<FunctionType> signatures = decoratorType switch
        {
            FunctionType function => [function],
            ObjectType { CallSignatures.Count: > 0 } callable => callable.CallSignatures,
            _ => [],
        };
        if (signatures.Count == 0 ||
            signatures.Any(static signature => DecoratorAcceptsArguments(
                signature,
                GetDecoratorArity(signature).Maximum <= 2 ? 2 : 3)))
        {
            return;
        }

        if (decorator.Expression is not ParenthesizedExpressionSyntax &&
            signatures.All(static signature => IsPotentiallyUncalledDecorator(
                signature,
                GetDecoratorArity(signature).Maximum <= 2 ? 2 : 3)))
        {
            Report(
                decorator.Span,
                1329,
                DiagnosticMessages.Format(1329, decorator.Expression.Text));
            return;
        }

        var arities = signatures.Select(GetDecoratorArity).ToArray();
        var minCount = arities.Min(static arity => arity.Minimum);
        var maxCount = arities.Max(static arity => arity.Maximum);
        var hasRest = arities.Any(static arity => arity.HasRest);
        const int runtimeArguments = 3;
        if (minCount < runtimeArguments && runtimeArguments < maxCount)
        {
            var maxBelow = arities
                .Where(arity => arity.Minimum < runtimeArguments)
                .Select(static arity => arity.Minimum)
                .DefaultIfEmpty(int.MinValue)
                .Max();
            var minAbove = arities
                .Where(arity => runtimeArguments < arity.Maximum)
                .Select(static arity => arity.Maximum)
                .DefaultIfEmpty(int.MaxValue)
                .Min();
            Report(
                decorator.Span,
                1241,
                DiagnosticMessages.Format(1241) + "\n  " +
                DiagnosticMessages.Format(2575, runtimeArguments, maxBelow, minAbove));
            return;
        }

        var expected = hasRest
            ? minCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : minCount == maxCount
                ? minCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : $"{minCount.ToString(System.Globalization.CultureInfo.InvariantCulture)}-{maxCount.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        var chainCode = hasRest ? 1279 : 1278;
        var span = maxCount < runtimeArguments ? decorator.Expression.Span : decorator.Span;
        Report(
            span,
            1241,
            DiagnosticMessages.Format(1241) + "\n  " +
            DiagnosticMessages.Format(chainCode, expected, runtimeArguments));
    }

    private void CheckLegacyAccessorDecoratorConflicts(ClassDeclarationSyntax declaration)
    {
        if (Options?.EffectiveExperimentalDecorators != true)
        {
            return;
        }

        var getters = new Dictionary<(bool IsStatic, string Name), bool>();
        var setters = new Dictionary<(bool IsStatic, string Name), bool>();
        foreach (var member in declaration.Members.OrderBy(static member => member.Span.Start))
        {
            if (member is GetAccessorDeclarationSyntax getter)
            {
                TryGetLegacyAccessorConflictKey(getter.Name, out var accessorName);
                var key = ((getter.Modifiers & SyntaxModifiers.Static) != 0, accessorName);
                var decorated = getter.Decorators.Count > 0;
                if (decorated &&
                    setters.TryGetValue(key, out var setterDecorated) &&
                    setterDecorated)
                {
                    Report(getter.Decorators[0].Span, 1207, DiagnosticMessages.Format(1207));
                }

                getters.TryAdd(key, decorated);
            }
            else if (member is SetAccessorDeclarationSyntax setter)
            {
                TryGetLegacyAccessorConflictKey(setter.Name, out var accessorName);
                var key = ((setter.Modifiers & SyntaxModifiers.Static) != 0, accessorName);
                var decorated = setter.Decorators.Count > 0;
                if (decorated &&
                    getters.TryGetValue(key, out var getterDecorated) &&
                    getterDecorated)
                {
                    Report(setter.Decorators[0].Span, 1207, DiagnosticMessages.Format(1207));
                }

                setters.TryAdd(key, decorated);
            }
        }
    }

    private bool TryGetLegacyAccessorConflictKey(NameSyntax name, out string key)
    {
        if (name is ComputedPropertyNameSyntax computed)
        {
            if (computed.Expression is LiteralExpressionSyntax literal &&
                TryGetLiteralExpressionPropertyKey(literal, out var literalKey))
            {
                key = "prop\0" + literalKey;
                return true;
            }

            var previousFlow = _flow;
            _flow = _flow.Clone();
            _diagnosticSuppressionDepth++;
            try
            {
                var computedType = TypeRelations.Materialize(CheckExpression(computed.Expression));
                if (computedType is LiteralType literalType)
                {
                    if (literalType.BaseType.DisplayName == "number")
                    {
                        key = "prop\0" + TemplateLiteralFormatting.FormatNumberLiteral(literalType.Value);
                        return true;
                    }

                    if (literalType.BaseType.DisplayName == "string")
                    {
                        key = "prop\0" + Unquote(literalType.UnderlyingValue ?? literalType.Value);
                        return true;
                    }

                    if (literalType.BaseType.DisplayName == "symbol")
                    {
                        key = "symbol\0" + literalType.Value;
                        return true;
                    }
                }
            }
            finally
            {
                _diagnosticSuppressionDepth--;
                _flow = previousFlow;
            }

            key = "expr\0" + computed.Text;
            return true;
        }

        if (name is LiteralNameSyntax literalName && literalName.Kind == SyntaxKind.NumericLiteral)
        {
            key = "prop\0" + TemplateLiteralFormatting.FormatNumberLiteral(Unquote(literalName.Value));
            return true;
        }

        key = "prop\0" + Unquote(name.Value);
        return true;
    }

    private void CheckClassDecorators(
        IReadOnlyList<DecoratorSyntax> decorators,
        ClassDeclarationSyntax? declaration = null,
        ClassExpressionSyntax? classExpression = null,
        bool isClassExpression = false)
    {
        // Provenance: pinned typescript-go internal/ast/utilities.go NodeCanBeDecorated
        // and internal/checker/grammarchecks.go checkGrammarModifiers. Standard decorators
        // may decorate class expressions; legacy decorators may only decorate declarations.
        if (isClassExpression && Options?.EffectiveExperimentalDecorators == true)
        {
            if (decorators.Count > 0)
            {
                Report(decorators[0].Span, 1206, DiagnosticMessages.Format(1206));
            }

            return;
        }

        if (Options?.EffectiveExperimentalDecorators == true)
        {
            if (declaration is not null &&
                decorators.Count > 0 &&
                declaration.Members.Any(IsStaticPrivateIdentifierMember))
            {
                // Provenance: pinned typescript-go internal/checker/checker.go
                // checkClassDeclaration reports TS18036 for legacy class decorators combined
                // with any static private-identifier member.
                Report(decorators[0].Span, 18036, DiagnosticMessages.Format(18036));
            }

            CheckLegacyClassDecorators(decorators);
            return;
        }

        foreach (var decorator in decorators)
        {
            CheckDecoratorGrammar(decorator);
            TsType? classType = declaration is not null
                ? BuildLegacyClassDecoratorTargetType(declaration, out _)
                : classExpression is not null
                    ? BuildClassExpressionDecoratorTargetType(classExpression)
                    : null;
            if (classType is null)
            {
                continue;
            }

            var contextType = TryInstantiateGlobalDecoratorType("ClassDecoratorContext", [classType]) ??
                PrimitiveType.Any;
            CheckDecoratorApplication(
                decorator,
                1238,
                [classType, contextType],
                new UnionType([PrimitiveType.Void, classType]),
                legacyVoidReturnDiagnostic: false,
                static signature => Math.Min(Math.Max(CountDecoratorParameters(signature), 1), 2));
        }
    }

    private static bool IsStaticPrivateIdentifierMember(ClassElementSyntax member)
    {
        var isStatic = member switch
        {
            PropertyDeclarationSyntax property => (property.Modifiers & SyntaxModifiers.Static) != 0,
            MethodDeclarationSyntax method => (method.Modifiers & SyntaxModifiers.Static) != 0,
            GetAccessorDeclarationSyntax getter => (getter.Modifiers & SyntaxModifiers.Static) != 0,
            SetAccessorDeclarationSyntax setter => (setter.Modifiers & SyntaxModifiers.Static) != 0,
            _ => false,
        };
        return isStatic && HasPrivateIdentifierName(member);
    }

    // Provenance: pinned typescript-go internal/checker/grammarchecks.go
    // reportObviousDecoratorErrors / checkGrammarModifiers. Only class declarations are
    // decorator-capable statement nodes; attached decorators on every other statement are
    // retained by the parser so the checker can report them here in source order.
    private void CheckIllegalStatementDecorators(StatementSyntax statement)
    {
        if (!statement.HasDecorators || statement is ClassDeclarationSyntax)
        {
            return;
        }

        Report(statement.Decorators[0].Span, 1206, DiagnosticMessages.Format(1206));
    }

    private static bool IsClassDecoratorApplicable(FunctionType signature)
    {
        var (minimum, maximum, _, effectiveArguments) = GetClassDecoratorArity(signature);
        return effectiveArguments >= minimum && effectiveArguments <= maximum;
    }

    private void ReportClassDecoratorSignatureError(DecoratorSyntax decorator, FunctionType signature)
    {
        var (minimum, maximum, hasRest, effectiveArguments) = GetClassDecoratorArity(signature);
        var expected = hasRest
            ? minimum.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : minimum == maximum
                ? minimum.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : $"{minimum}-{maximum}";
        var runtimeArguments = 2;
        var chain = hasRest
            ? DiagnosticMessages.Format(1279, expected, runtimeArguments)
            : DiagnosticMessages.Format(1278, expected, runtimeArguments);
        var span = effectiveArguments > maximum
            ? decorator.Expression.Span
            : decorator.Span;
        Report(
            span,
            1238,
            DiagnosticMessages.Format(1238) + "\n  " + chain);
    }

    private static (int Minimum, int Maximum, bool HasRest, int EffectiveArguments) GetClassDecoratorArity(
        FunctionType signature)
    {
        var arity = GetDecoratorArity(signature);
        // Standard decorators clamp the candidate argument count to one or two arguments
        // when checking whether a callable signature can be used as a decorator.
        var effectiveArguments = Math.Min(Math.Max(GetDecoratorParameterCount(signature), 1), 2);
        return (arity.Minimum, arity.Maximum, arity.HasRest, effectiveArguments);
    }

    // Provenance: pinned typescript-go internal/checker/checker.go checkDecorators /
    // checkDecorator / resolveDecorator and getLegacyDecoratorCallSignature. In legacy mode a
    // class decorator is invoked with a single synthetic argument whose type is the class
    // constructor side (`typeof C`, including `prototype: C`), and must return either that
    // constructor type or void. Signature resolution reports TS1238 (with the nested argument
    // relation chain), TS1329 for a likely uncalled decorator, and TS1270 for an incompatible
    // return type, matching the pinned checker's decorator call resolution.
    private void CheckLegacyClassDecorators(IReadOnlyList<DecoratorSyntax> decorators)
    {
        if (decorators.Count == 0 ||
            !TryFindLegacyDecoratedClassDeclaration(decorators, out var declaration))
        {
            return;
        }

        ObjectType? targetType = null;
        ObjectType? returnTargetType = null;
        const int runtimeArguments = 1;
        foreach (var decorator in decorators)
        {
            var decoratorExpressionType = TypeRelations.Materialize(CheckExpression(decorator.Expression));
            if (decoratorExpressionType is ErrorType ||
                decoratorExpressionType.IsAny ||
                decoratorExpressionType is PrimitiveType { DisplayName: "unknown" })
            {
                continue;
            }

            var signatures = CollectDecoratorCallSignatures(decoratorExpressionType);
            if (signatures.Count == 0)
            {
                ReportLegacyClassDecoratorNotCallable(decorator, decoratorExpressionType);
                continue;
            }

            // Provenance: pinned typescript-go internal/checker/checker.go resolveDecorator /
            // isPotentiallyUncalledDecorator. A decorator whose signatures all accept zero
            // arguments is likely meant to be called before being used as a decorator.
            if (decorator.Expression is not ParenthesizedExpressionSyntax &&
                signatures.All(signature => IsPotentiallyUncalledDecorator(signature, runtimeArguments)))
            {
                Report(
                    decorator.Span,
                    1329,
                    DiagnosticMessages.Format(1329, decorator.Expression.Text));
                continue;
            }

            if (!signatures.Any(signature => DecoratorAcceptsArguments(signature, runtimeArguments)))
            {
                ReportLegacyClassDecoratorArityError(
                    decorator,
                    signatures.Select(GetDecoratorArity).ToArray(),
                    runtimeArguments);
                continue;
            }

            if (targetType is null)
            {
                targetType = BuildLegacyClassDecoratorTargetType(declaration, out returnTargetType);
            }

            FunctionType? matchedSignature = null;
            IReadOnlyDictionary<object, TsType>? matchedMapping = null;
            RelationFailure? bestFailure = null;
            TsType? bestSourceType = null;
            TsType? bestParameterType = null;
            var bestSpan = default(TextSpan?);
            foreach (var signature in signatures)
            {
                if (!DecoratorAcceptsArguments(signature, runtimeArguments) ||
                    !TryMatchSignature(
                        signature.TypeParameters,
                        signature.Parameters,
                        [targetType],
                        [],
                        inferredTypeArguments: null,
                        out var mapping,
                        out var substitutedParameters,
                        null,
                        null,
                        true))
                {
                    continue;
                }

                if (ArgumentsAssignable(substitutedParameters, [targetType]))
                {
                    matchedSignature = signature;
                    matchedMapping = mapping;
                    break;
                }

                if (substitutedParameters.Count == 0)
                {
                    continue;
                }

                if (bestFailure is null &&
                    TryGetDecoratorTupleRemainderFailure(
                        substitutedParameters,
                        [targetType],
                        out var remainderSource,
                        out var remainderTarget,
                        out var remainderFailure,
                        out var remainderFailureIndex))
                {
                    bestFailure = remainderFailure;
                    bestSourceType = remainderSource;
                    bestParameterType = remainderTarget;
                    bestSpan = remainderFailureIndex is null ? decorator.Span : null;
                    continue;
                }

                var parameter = substitutedParameters[0];
                var parameterType = parameter.IsRest
                    ? GetDecoratorRestParameterTypeAtPosition(substitutedParameters, parameter, 0, runtimeArguments)
                    : TypeRelations.Materialize(parameter.Type);
                if (TypeRelations.TryCheckAssignable(targetType, parameterType, out var relationFailure))
                {
                    matchedSignature = signature;
                    matchedMapping = mapping;
                    break;
                }

                if (bestFailure is null)
                {
                    bestFailure = relationFailure;
                    bestSourceType = targetType;
                    bestParameterType = parameterType;
                    bestSpan = null;
                }
            }

            if (matchedSignature is null)
            {
                if (bestFailure is not null && bestParameterType is not null)
                {
                    ReportLegacyClassDecoratorArgumentFailure(
                        decorator,
                        bestSourceType ?? targetType,
                        bestParameterType,
                        bestFailure,
                        bestSpan);
                }

                continue;
            }

            CheckLegacyClassDecoratorReturnType(
                decorator,
                matchedSignature,
                matchedMapping,
                returnTargetType ?? targetType);
        }
    }

    private void ReportLegacyClassDecoratorArityError(
        DecoratorSyntax decorator,
        IReadOnlyList<(int Minimum, int Maximum, bool HasRest)> arities,
        int runtimeArguments)
    {
        ReportDecoratorArityError(decorator, arities, runtimeArguments, 1238);
    }

    private void ReportDecoratorArityError(
        DecoratorSyntax decorator,
        IReadOnlyList<(int Minimum, int Maximum, bool HasRest)> arities,
        int runtimeArguments,
        int diagnosticCode)
    {
        var minCount = arities.Min(static arity => arity.Minimum);
        var maxCount = arities.Max(static arity => arity.Maximum);
        var hasRest = arities.Any(static arity => arity.HasRest);
        if (minCount < runtimeArguments && runtimeArguments < maxCount)
        {
            var maxBelow = arities
                .Where(arity => arity.Minimum < runtimeArguments)
                .Select(static arity => arity.Minimum)
                .DefaultIfEmpty(int.MinValue)
                .Max();
            var minAbove = arities
                .Where(arity => runtimeArguments < arity.Maximum)
                .Select(static arity => arity.Maximum)
                .DefaultIfEmpty(int.MaxValue)
                .Min();
            Report(
                decorator.Span,
                diagnosticCode,
                DiagnosticMessages.Format(diagnosticCode) + "\n  " +
                DiagnosticMessages.Format(2575, runtimeArguments, maxBelow, minAbove));
            return;
        }

        var expected = hasRest
            ? minCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : minCount == maxCount
                ? minCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : $"{minCount.ToString(System.Globalization.CultureInfo.InvariantCulture)}-{maxCount.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        var chainCode = hasRest ? 1279 : 1278;
        var span = maxCount < runtimeArguments ? decorator.Expression.Span : decorator.Span;
        Report(
            span,
            diagnosticCode,
            DiagnosticMessages.Format(diagnosticCode) + "\n  " +
            DiagnosticMessages.Format(chainCode, expected, runtimeArguments));
    }

    private void ReportLegacyClassDecoratorNotCallable(DecoratorSyntax decorator, TsType decoratorType)
    {
        ReportDecoratorNotCallable(decorator, decoratorType, 1238);
    }

    private void ReportDecoratorNotCallable(DecoratorSyntax decorator, TsType decoratorType, int diagnosticCode)
    {
        var displayName = FormatLegacyDecoratorCalleeTypeName(decoratorType);
        var message = DiagnosticMessages.Format(diagnosticCode) + "\n" +
            "  This expression is not callable.\n" +
            $"    Type '{displayName}' has no call signatures.";
        Report(decorator.Expression.Span, diagnosticCode, message);
    }

    private static string FormatLegacyDecoratorCalleeTypeName(TsType type)
    {
        var materialized = TypeRelations.Materialize(type);
        return materialized switch
        {
            LiteralType { BaseType: { } baseType } => FormatLegacyDecoratorCalleeTypeName(baseType),
            PrimitiveType { DisplayName: "number" } => "Number",
            PrimitiveType { DisplayName: "string" } => "String",
            PrimitiveType { DisplayName: "boolean" } => "Boolean",
            PrimitiveType { DisplayName: "bigint" } => "BigInt",
            PrimitiveType { DisplayName: "symbol" } => "Symbol",
            _ => materialized.DisplayName,
        };
    }

    private void ReportLegacyClassDecoratorArgumentFailure(
        DecoratorSyntax decorator,
        TsType targetType,
        TsType parameterType,
        RelationFailure failure,
        TextSpan? span = null)
    {
        ReportDecoratorArgumentFailure(decorator, targetType, parameterType, failure, 1238, span);
    }

    private void ReportDecoratorArgumentFailure(
        DecoratorSyntax decorator,
        TsType sourceType,
        TsType targetType,
        RelationFailure failure,
        int diagnosticCode,
        TextSpan? span = null)
    {
        var collapsed = CollapseLegacyDecoratorPropertySignatureFailure(failure, sourceType, targetType);
        string inner;
        if (collapsed.PreferredCode is int preferredCode && preferredCode is 2739 or 2740 or 2741)
        {
            inner = collapsed.Format();
        }
        else
        {
            inner = DiagnosticMessages.Format(2345, sourceType.DisplayName, targetType.DisplayName);
            if (collapsed.Chain.Count > 0)
            {
                inner += "\n" + string.Join("\n", collapsed.Chain);
            }
        }

        var message = DiagnosticMessages.Format(diagnosticCode) + "\n  " +
            inner.Replace("\n", "\n  ", StringComparison.Ordinal);
        Report(span ?? decorator.Expression.Span, diagnosticCode, message);
    }

    private static RelationFailure CollapseLegacyDecoratorPropertySignatureFailure(
        RelationFailure failure,
        TsType sourceType,
        TsType targetType)
    {
        const string propertyPrefix = "  Types of property '";
        if (failure.Chain.Count < 3 ||
            !failure.Chain[0].StartsWith(propertyPrefix, StringComparison.Ordinal) ||
            !failure.Chain[1].StartsWith("    Type '", StringComparison.Ordinal) ||
            !failure.Chain[2].StartsWith("      Type '", StringComparison.Ordinal))
        {
            return failure;
        }

        var firstLine = failure.Chain[0];
        var nameEnd = firstLine.IndexOf('\'', propertyPrefix.Length);
        if (nameEnd <= propertyPrefix.Length)
        {
            return failure;
        }

        var propertyName = firstLine[propertyPrefix.Length..nameEnd];
        var sourceProperty = TypeRelations.Materialize(sourceType) is ObjectType sourceObject
            ? sourceObject.Properties.FirstOrDefault(property => property.Name == propertyName)
            : null;
        var targetProperty = TypeRelations.Materialize(targetType) is ObjectType targetObject
            ? targetObject.Properties.FirstOrDefault(property => property.Name == propertyName)
            : null;
        var sourcePropertyType = sourceProperty is null ? null : TypeRelations.Materialize(sourceProperty.Type);
        var targetPropertyType = targetProperty is null ? null : TypeRelations.Materialize(targetProperty.Type);

        // Provenance: pinned typescript-go internal/checker/relater.go reportError
        // (Types_of_property_0_are_incompatible) and reportRelationError. A property
        // incompatibility caused by a signature return-type mismatch collapses into
        // "The types returned by 'm()' ..." when neither signature has parameters, or
        // "'m(...)'" otherwise.
        string? signatureLabel = null;
        if (sourcePropertyType is FunctionType sourceFunction &&
            targetPropertyType is FunctionType targetFunction)
        {
            signatureLabel = sourceFunction.Parameters.Count == 0 && targetFunction.Parameters.Count == 0
                ? propertyName + "()"
                : propertyName + "(...)";
        }
        else if (sourcePropertyType is ConstructorType sourceConstructor &&
                 targetPropertyType is ConstructorType targetConstructor)
        {
            signatureLabel = sourceConstructor.Parameters.Count == 0 && targetConstructor.Parameters.Count == 0
                ? "new " + propertyName + "()"
                : "new " + propertyName + "(...)";
        }

        if (signatureLabel is null)
        {
            return failure;
        }

        var lines = new List<string>(failure.Chain.Count - 1)
        {
            $"  The types returned by '{signatureLabel}' are incompatible between these types.",
        };
        for (var i = 2; i < failure.Chain.Count; i++)
        {
            var line = failure.Chain[i];
            lines.Add(line.Length >= 2 ? line[2..] : line);
        }

        return new RelationFailure(failure.Message, lines, failure.PreferredCode);
    }

    private void CheckLegacyClassDecoratorReturnType(
        DecoratorSyntax decorator,
        FunctionType signature,
        IReadOnlyDictionary<object, TsType>? mapping,
        TsType expectedClassType)
    {
        var returnType = TypeRelations.Materialize(SubstituteFunctionResultType(signature.ReturnType, mapping));
        if (returnType.IsAny || returnType is ErrorType)
        {
            return;
        }

        var expectedReturnType = new UnionType([PrimitiveType.Void, expectedClassType]);
        if (TypeRelations.TryCheckAssignable(returnType, expectedReturnType, out var failure))
        {
            return;
        }

        var message = DiagnosticMessages.Format(1270, returnType.DisplayName, expectedReturnType.DisplayName);
        if (failure.Chain.Count > 0)
        {
            message += "\n" + string.Join("\n", failure.Chain);
        }

        Report(decorator.Expression.Span, 1270, message);
    }

    private bool TryFindLegacyDecoratedClassDeclaration(
        IReadOnlyList<DecoratorSyntax> decorators,
        out ClassDeclarationSyntax declaration)
    {
        var first = decorators[0];
        foreach (var candidate in _classDeclarationNamespacePaths.Keys)
        {
            if (IsDecoratedClassDeclaration(candidate, decorators, first))
            {
                declaration = candidate;
                return true;
            }
        }

        foreach (var value in _values.Values)
        {
            if (IsDecoratedClassDeclaration(value.ClassDeclaration, decorators, first))
            {
                declaration = value.ClassDeclaration!;
                return true;
            }
        }

        foreach (var scope in _localScopes)
        {
            foreach (var value in scope.Values)
            {
                if (IsDecoratedClassDeclaration(value.ClassDeclaration, decorators, first))
                {
                    declaration = value.ClassDeclaration!;
                    return true;
                }
            }
        }

        foreach (var typeSymbol in _types.Values)
        {
            if (typeSymbol is ClassSymbol classSymbol &&
                IsDecoratedClassDeclaration(classSymbol.Declaration, decorators, first))
            {
                declaration = classSymbol.Declaration;
                return true;
            }
        }

        declaration = null!;
        return false;
    }

    private static bool IsDecoratedClassDeclaration(
        ClassDeclarationSyntax? candidate,
        IReadOnlyList<DecoratorSyntax> decorators,
        DecoratorSyntax first)
    {
        return candidate is not null &&
            (ReferenceEquals(candidate.Decorators, decorators) ||
             candidate.Decorators.Count > 0 && ReferenceEquals(candidate.Decorators[0], first));
    }

    private ValueSymbol? FindLegacyClassValueSymbol(
        ClassDeclarationSyntax declaration,
        IReadOnlyList<string> namespacePath)
    {
        if (declaration.Name is { } name)
        {
            if (TryResolveClassValueSymbol(namespacePath, name.Value, out var scopedValue) &&
                IsClassValueForDeclaration(scopedValue, declaration))
            {
                return scopedValue;
            }

            if (TryLookupValueIncludingGlobals(name.Value, out var lookedUp) &&
                IsClassValueForDeclaration(lookedUp, declaration))
            {
                return lookedUp;
            }

            foreach (var scope in _localScopes)
            {
                if (scope.TryGetValue(name.Value, out var localValue) &&
                    IsClassValueForDeclaration(localValue, declaration))
                {
                    return localValue;
                }
            }
        }

        foreach (var value in _values.Values)
        {
            if (IsClassValueForDeclaration(value, declaration))
            {
                return value;
            }
        }

        foreach (var scope in _localScopes)
        {
            foreach (var value in scope.Values)
            {
                if (IsClassValueForDeclaration(value, declaration))
                {
                    return value;
                }
            }
        }

        return null;
    }

    private ObjectType BuildLegacyClassDecoratorTargetType(
        ClassDeclarationSyntax declaration,
        out ObjectType? returnTargetType)
    {
        var namespacePath = _classDeclarationNamespacePaths.TryGetValue(declaration, out var recordedPath)
            ? recordedPath
            : [];
        var value = FindLegacyClassValueSymbol(declaration, namespacePath);
        if (value is not null && !value.IsTypeResolved)
        {
            ResolveValueSymbolType(value, topLevel: false);
        }

        var classSymbol = value?.DeclarationTypeSymbol as ClassSymbol ??
            ResolveClassSymbol(namespacePath, declaration);
        if (classSymbol is not null && !ReferenceEquals(classSymbol.Declaration, declaration))
        {
            classSymbol = null;
        }

        var className = classSymbol?.Name ?? declaration.Name?.Value ?? "default";
        var instanceType = classSymbol?.Type ??
            value?.DeclarationTypeSymbol?.Type ??
            (TsType)new ClassSymbol(className, declaration, _resolver, namespacePath).Type;
        var environment = instanceType is ObjectType { TypeArguments: { } instanceEnvironment }
            ? instanceEnvironment
            : _resolver.CreateTypeArgumentMap(declaration.TypeParameters);

        var resolvedValueType = value?.Type;
        var baseStaticType = resolvedValueType is null
            ? null
            : TypeRelations.Materialize(resolvedValueType) as ObjectType;
        returnTargetType = baseStaticType;
        IReadOnlyList<TsProperty> staticProperties;
        IReadOnlyList<ConstructorType> constructSignatures;
        IReadOnlyList<FunctionType> callSignatures;
        IReadOnlyList<IndexSignatureType> indexSignatures;
        if (baseStaticType is not null)
        {
            staticProperties = baseStaticType.Properties;
            constructSignatures = baseStaticType.ConstructSignatures;
            callSignatures = baseStaticType.CallSignatures;
            indexSignatures = baseStaticType.IndexSignatures;
        }
        else
        {
            staticProperties = ResolveClassStaticProperties(declaration, environment);
            var constructorSignature = new ConstructorType(
                ResolveClassConstructorParameters(declaration, environment, null),
                instanceType,
                className,
                TypeResolver.GetTypeParameters(environment, declaration.TypeParameters));
            constructSignatures = [constructorSignature];
            callSignatures = [];
            indexSignatures = ResolveClassStaticIndexSignatures(declaration, environment);
        }

        var properties = new List<TsProperty>(staticProperties.Count + 1);
        if (!staticProperties.Any(static property => property.Name == "prototype"))
        {
            // Provenance: pinned typescript-go internal/checker/checker.go getTypeOfSymbol for
            // the class constructor side includes the instance `prototype` property.
            properties.Add(new TsProperty("prototype", instanceType, false, false));
        }

        foreach (var property in staticProperties)
        {
            properties.Add(AdjustLegacyClassDecoratorStaticProperty(property, declaration, environment));
        }

        return new ObjectType(
            baseStaticType?.Name ?? $"typeof {className}",
            () => properties,
            baseStaticType?.TypeArguments ?? environment,
            baseStaticType?.IndexValueType,
            constructSignatures,
            callSignatures,
            baseStaticType?.ArrayElementType,
            baseStaticType?.IsArrayDerived ?? false,
            baseStaticType?.AliasDisplayName,
            indexSignatures)
        {
            IsClassConstructorValue = true,
        };
    }

    private ObjectType BuildClassExpressionDecoratorTargetType(ClassExpressionSyntax expression) =>
        BuildClassExpressionDecoratorTargetType(expression, out _);

    private ObjectType BuildClassExpressionDecoratorTargetType(
        ClassExpressionSyntax expression,
        out ConstructorType constructor)
    {
        var inferredName = expression.Name?.Value ?? InferClassExpressionDecoratorName(expression);
        var className = inferredName ?? "default";
        constructor = _resolver.ResolveClassExpressionConstructor(
            expression,
            CurrentTypeEnvironment,
            inferredName);
        var instanceType = constructor.InstanceType;
        var declaration = new ClassDeclarationSyntax(
            expression.Source,
            expression.Span,
            expression.Modifiers,
            expression.Name,
            expression.TypeParameters,
            expression.HeritageClauses,
            expression.Members);
        var environment = instanceType is ObjectType { TypeArguments: { } instanceEnvironment }
            ? instanceEnvironment
            : _resolver.CreateTypeArgumentMap(expression.TypeParameters, CurrentTypeEnvironment);
        var staticProperties = ResolveClassStaticProperties(declaration, environment);
        var indexSignatures = ResolveClassStaticIndexSignatures(declaration, environment);
        var properties = new List<TsProperty>(staticProperties.Count + 1);
        if (!staticProperties.Any(static property => property.Name == "prototype"))
        {
            properties.Add(new TsProperty("prototype", instanceType, false, false));
        }

        properties.AddRange(staticProperties);
        return new ObjectType(
            $"typeof {className}",
            () => properties,
            environment,
            constructSignatures: [constructor],
            callSignatures: [],
            indexSignatures: indexSignatures)
        {
            IsClassConstructorValue = true,
        };
    }

    private static string? InferClassExpressionDecoratorName(ClassExpressionSyntax expression)
    {
        if (expression.Name is { } named)
        {
            return named.Value;
        }

        var bytes = expression.Source.Bytes;
        var position = expression.HasDecorators && expression.Decorators.Count > 0
            ? expression.Decorators[0].Span.Start
            : expression.Span.Start;
        position = Math.Clamp(position, 0, bytes.Length);
        while (position > 0 && IsAsciiWhitespace(bytes[position - 1]))
        {
            position--;
        }

        if (position == 0 || bytes[position - 1] != (byte)'=')
        {
            return null;
        }

        position--;
        if (position > 0 && bytes[position - 1] is (byte)'=' or (byte)'>' or (byte)'!'
            or (byte)'<' or (byte)'>' or (byte)'+')
        {
            return null;
        }

        while (position > 0 && IsAsciiWhitespace(bytes[position - 1]))
        {
            position--;
        }

        var end = position;
        while (position > 0 && IsAsciiIdentifierPart(bytes[position - 1]))
        {
            position--;
        }

        if (position == end || !IsAsciiIdentifierStart(bytes[position]))
        {
            return null;
        }

        return System.Text.Encoding.UTF8.GetString(bytes[position..end]);
    }

    private static bool IsAsciiWhitespace(byte value) =>
        value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    private TsProperty AdjustLegacyClassDecoratorStaticProperty(
        TsProperty property,
        ClassDeclarationSyntax declaration,
        IReadOnlyDictionary<string, TsType> environment)
    {
        if (property.Type is not FunctionType function)
        {
            return property;
        }

        var method = declaration.Members
            .OfType<MethodDeclarationSyntax>()
            .FirstOrDefault(candidate =>
                (candidate.Modifiers & SyntaxModifiers.Static) != 0 &&
                Unquote(candidate.Name.Value) == property.Name &&
                candidate.ReturnType is null &&
                candidate.Body is not null);
        if (method is null)
        {
            return property;
        }

        var returnType = InferLegacyClassDecoratorMethodReturnType(method, environment);
        return property with
        {
            Type = new FunctionType(
                function.Parameters,
                returnType,
                function.Name,
                function.TypeParameterNames,
                function.TypeParameters,
                function.TypePredicate,
                function.AliasDisplayName),
        };
    }

    private TsType InferLegacyClassDecoratorMethodReturnType(
        MethodDeclarationSyntax method,
        IReadOnlyDictionary<string, TsType> environment)
    {
        if (method.Body is not { } body)
        {
            return PrimitiveType.Any;
        }

        var returnExpressions = new List<ExpressionSyntax>();
        var sawBareReturn = false;
        CollectLegacyDecoratorReturnStatements(body, returnExpressions, ref sawBareReturn);
        if (returnExpressions.Count == 0)
        {
            // Provenance: pinned typescript-go internal/checker/checker.go
            // checkAndAggregateReturnExpressionTypes: a body with no return expressions
            // infers void (unlike ResolveClassStaticProperties' default of any).
            return PrimitiveType.Void;
        }

        TsType? inferred = null;
        foreach (var expression in returnExpressions)
        {
            var returnType = TypeRelations.Materialize(
                WidenType(_resolver.InferSimpleExpressionReturnType(expression, environment)));
            if (returnType.IsAny)
            {
                return PrimitiveType.Any;
            }

            inferred = inferred is null ? returnType : new UnionType([inferred, returnType]);
        }

        if (sawBareReturn)
        {
            inferred = new UnionType([inferred!, PrimitiveType.Undefined]);
        }

        return inferred ?? PrimitiveType.Void;
    }

    private static void CollectLegacyDecoratorReturnStatements(
        StatementSyntax statement,
        List<ExpressionSyntax> returnExpressions,
        ref bool sawBareReturn)
    {
        switch (statement)
        {
            case ReturnStatementSyntax { Expression: { } expression }:
                returnExpressions.Add(expression);
                break;
            case ReturnStatementSyntax:
                sawBareReturn = true;
                break;
            case BlockSyntax block:
                foreach (var child in block.Statements)
                {
                    CollectLegacyDecoratorReturnStatements(child, returnExpressions, ref sawBareReturn);
                }

                break;
            case IfStatementSyntax ifStatement:
                CollectLegacyDecoratorReturnStatements(ifStatement.ThenStatement, returnExpressions, ref sawBareReturn);
                if (ifStatement.ElseStatement is { } elseStatement)
                {
                    CollectLegacyDecoratorReturnStatements(elseStatement, returnExpressions, ref sawBareReturn);
                }

                break;
            case WhileStatementSyntax whileStatement:
                CollectLegacyDecoratorReturnStatements(whileStatement.Statement, returnExpressions, ref sawBareReturn);
                break;
            case DoStatementSyntax doStatement:
                CollectLegacyDecoratorReturnStatements(doStatement.Statement, returnExpressions, ref sawBareReturn);
                break;
            case ForStatementSyntax forStatement:
                CollectLegacyDecoratorReturnStatements(forStatement.Statement, returnExpressions, ref sawBareReturn);
                break;
            case ForInStatementSyntax forInStatement:
                CollectLegacyDecoratorReturnStatements(forInStatement.Statement, returnExpressions, ref sawBareReturn);
                break;
            case ForOfStatementSyntax forOfStatement:
                CollectLegacyDecoratorReturnStatements(forOfStatement.Statement, returnExpressions, ref sawBareReturn);
                break;
            case LabeledStatementSyntax labeledStatement:
                CollectLegacyDecoratorReturnStatements(labeledStatement.Statement, returnExpressions, ref sawBareReturn);
                break;
            case WithStatementSyntax withStatement:
                CollectLegacyDecoratorReturnStatements(withStatement.Statement, returnExpressions, ref sawBareReturn);
                break;
            case TryStatementSyntax tryStatement:
                CollectLegacyDecoratorReturnStatements(tryStatement.TryBlock, returnExpressions, ref sawBareReturn);
                if (tryStatement.CatchClause is { } catchClause)
                {
                    CollectLegacyDecoratorReturnStatements(catchClause.Block, returnExpressions, ref sawBareReturn);
                }

                if (tryStatement.FinallyBlock is { } finallyBlock)
                {
                    CollectLegacyDecoratorReturnStatements(finallyBlock, returnExpressions, ref sawBareReturn);
                }

                break;
            case SwitchStatementSyntax switchStatement:
                foreach (var clause in switchStatement.Clauses)
                {
                    foreach (var child in clause.Statements)
                    {
                        CollectLegacyDecoratorReturnStatements(child, returnExpressions, ref sawBareReturn);
                    }
                }

                break;
        }
    }

    private void CheckLegacyConstructorParameterDecorators(ClassDeclarationSyntax declaration)
    {
        if (Options?.EffectiveExperimentalDecorators != true)
        {
            return;
        }

        if (!TryGetDecoratorClassTypes(declaration, out var instanceType, out var staticType))
        {
            return;
        }

        foreach (var member in declaration.Members)
        {
            IReadOnlyList<ParameterSyntax>? parameters = member switch
            {
                ConstructorDeclarationSyntax constructor => constructor.Parameters,
                MethodDeclarationSyntax method => method.Parameters,
                SetAccessorDeclarationSyntax setter => setter.Parameters,
                _ => null,
            };
            if (parameters is null || parameters.All(static parameter => !parameter.HasDecorators))
            {
                continue;
            }

            var memberHasBody = member switch
            {
                ConstructorDeclarationSyntax constructor => constructor.Body is not null,
                MethodDeclarationSyntax method => method.Body is not null,
                SetAccessorDeclarationSyntax setter => setter.Body is not null,
                _ => false,
            };
            if (!memberHasBody)
            {
                // Provenance: NodeCanBeDecorated rejects parameters whose parent member has no
                // body (overloads, abstract/ambient declarations, interface signatures).
                // Grammar checking already reported one TS1206 per decorated parameter.
                continue;
            }

            var isConstructor = member is ConstructorDeclarationSyntax;
            var isStatic = member switch
            {
                MethodDeclarationSyntax method => (method.Modifiers & SyntaxModifiers.Static) != 0,
                SetAccessorDeclarationSyntax setter => (setter.Modifiers & SyntaxModifiers.Static) != 0,
                _ => false,
            };
            var targetType = isConstructor || isStatic ? staticType : instanceType;
            var name = GetDecoratorMemberName(member);
            var keyType = isConstructor || name is null
                ? PrimitiveType.Undefined
                : ResolveDecoratorMemberKeyType(name);
            var parameterIndex = 0;
            foreach (var parameter in parameters)
            {
                if (parameter.Name is IdentifierNameSyntax { Value: "this" })
                {
                    continue;
                }

                var indexType = new LiteralType(
                    new ExpressionSyntaxValue(parameterIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    PrimitiveType.Number);
                parameterIndex++;
                if (!parameter.HasDecorators)
                {
                    continue;
                }

                foreach (var decorator in parameter.Decorators)
                {
                    CheckDecoratorGrammar(decorator);
                    CheckDecoratorApplication(
                        decorator,
                        1239,
                        [targetType, keyType, indexType],
                        PrimitiveType.Void,
                        legacyVoidReturnDiagnostic: true,
                        static _ => 3);
                }
            }
        }
    }

    private void CheckLegacyMemberDecoratorSignature(
        ClassElementSyntax member,
        TsType instanceType,
        TsType staticType)
    {
        var name = GetDecoratorMemberName(member);
        if (name is null)
        {
            return;
        }

        var isStatic = GetDecoratorMemberIsStatic(member);
        var parentType = isStatic ? staticType : instanceType;
        var keyType = ResolveDecoratorMemberKeyType(name);
        var valueType = ResolveDecoratorMemberValueType(parentType, member, name);
        if (member is PropertyDeclarationSyntax property)
        {
            var isAutoAccessor = (property.Modifiers & SyntaxModifiers.Accessor) != 0;
            var descriptorType = isAutoAccessor
                ? TryInstantiateGlobalDecoratorType("TypedPropertyDescriptor", [valueType]) ?? PrimitiveType.Any
                : null;
            IReadOnlyList<TsType> expectedArguments = isAutoAccessor
                ? [parentType, keyType, descriptorType!]
                : [parentType, keyType];
            TsType expectedReturnType = isAutoAccessor
                ? new UnionType([PrimitiveType.Void, descriptorType!])
                : PrimitiveType.Void;
            foreach (var decorator in property.Decorators)
            {
                CheckDecoratorGrammar(decorator);
                CheckDecoratorApplication(
                    decorator,
                    1240,
                    expectedArguments,
                    expectedReturnType,
                    legacyVoidReturnDiagnostic: !isAutoAccessor,
                    _ => isAutoAccessor ? 3 : 2);
            }

            return;
        }

        if (member is MethodDeclarationSyntax or GetAccessorDeclarationSyntax or SetAccessorDeclarationSyntax)
        {
            var descriptorType = TryInstantiateGlobalDecoratorType("TypedPropertyDescriptor", [valueType]) ??
                PrimitiveType.Any;
            var expectedReturnType = new UnionType([PrimitiveType.Void, descriptorType]);
            foreach (var decorator in member.Decorators)
            {
                CheckDecoratorGrammar(decorator);
                CheckDecoratorApplication(
                    decorator,
                    1241,
                    [parentType, keyType, descriptorType],
                    expectedReturnType,
                    legacyVoidReturnDiagnostic: false,
                    static signature => CountDecoratorParameters(signature) <= 2 ? 2 : 3,
                    deferIdentifierUse: member is GetAccessorDeclarationSyntax or SetAccessorDeclarationSyntax);
            }
        }
    }

    private void CheckLegacyParameterDecorator(DecoratorSyntax decorator, IReadOnlyList<TsType> runtimeArguments)
    {
        var decoratorType = TypeRelations.Materialize(CheckDecoratorExpressionWithOuterFlow(decorator.Expression));
        IReadOnlyList<FunctionType> signatures = decoratorType switch
        {
            FunctionType function => [function],
            ObjectType { CallSignatures.Count: > 0 } callable => callable.CallSignatures,
            _ => [],
        };
        if (signatures.Count == 0)
        {
            return;
        }

        RelationFailure? bestFailure = null;
        var bestFailureParameterCount = -1;
        foreach (var signature in signatures)
        {
            if (TryCheckLegacyParameterDecoratorSignature(
                    signature,
                    runtimeArguments,
                    out var failure,
                    out var matchedArguments))
            {
                return;
            }

            if (failure is not null && matchedArguments > bestFailureParameterCount)
            {
                bestFailure = failure;
                bestFailureParameterCount = matchedArguments;
            }
        }

        // bestFailure.Message carries the argument-level description produced by
        // TypeRelations.TryCheckAssignable; prepend the decorator diagnostic and indent
        // the full relation chain like the pinned checker.
        var inner = (bestFailure ?? RelationFailure.Simple(
            DiagnosticMessages.Format(2554, runtimeArguments.Count, runtimeArguments.Count))).Format();

        var message = DiagnosticMessages.Format(1239) + "\n  " +
            inner.Replace("\n", "\n  ", StringComparison.Ordinal);
        Report(decorator.Expression.Span, 1239, message);
    }

    private static bool TryCheckLegacyParameterDecoratorSignature(
        FunctionType signature,
        IReadOnlyList<TsType> runtimeArguments,
        out RelationFailure? failure,
        out int matchedArguments)
    {
        failure = null;
        matchedArguments = 0;
        var parameters = signature.Parameters
            .Where(static parameter => parameter.Name != "this")
            .ToArray();
        var hasRest = parameters.Length > 0 && parameters[^1].IsRest;
        for (var i = 0; i < runtimeArguments.Count; i++)
        {
            ParameterType? parameter = i < parameters.Length
                ? parameters[i]
                : hasRest ? parameters[^1] : null;
            if (parameter is null)
            {
                matchedArguments = i;
                failure = RelationFailure.Simple(
                    DiagnosticMessages.Format(2554, parameters.Length, runtimeArguments.Count),
                    2554);
                return false;
            }

            var parameterType = parameter.IsRest
                ? GetDecoratorRestParameterTypeAtPosition(parameters, parameter, i, runtimeArguments.Count)
                : TypeRelations.Materialize(parameter.Type);
            if (!TypeRelations.TryCheckAssignable(runtimeArguments[i], parameterType, out var relationFailure))
            {
                failure = new RelationFailure(
                    DiagnosticMessages.Format(2345, runtimeArguments[i].DisplayName, parameterType.DisplayName),
                    relationFailure.Chain,
                    2345);
                matchedArguments = i;
                return false;
            }

            matchedArguments = i + 1;
        }

        return true;
    }

    private static TsType GetDecoratorRestParameterTypeAtPosition(
        IReadOnlyList<ParameterType> parameters,
        ParameterType parameter,
        int argumentIndex,
        int argumentCount)
    {
        var runtimeParameterCount = parameters.Count(static item => item.Name != "this");
        var prefixCount = Math.Max(0, runtimeParameterCount - 1);
        var tupleIndex = argumentIndex - prefixCount;
        if (tupleIndex >= 0 &&
            TryGetDecoratorTupleArgumentType(
                parameter.Type,
                tupleIndex,
                Math.Max(0, argumentCount - prefixCount),
                out var mappedTupleElement))
        {
            return mappedTupleElement;
        }

        if (TryGetRestTupleElementType(parameter.Type, tupleIndex) is { } tupleElement)
        {
            return TypeRelations.Materialize(tupleElement);
        }

        var materialized = TypeRelations.Materialize(parameter.Type);
        return materialized is ArrayType array
            ? TypeRelations.Materialize(array.ElementType)
            : materialized;
    }

    private static bool TryGetDecoratorTupleRemainderFailure(
        IReadOnlyList<ParameterType> rawParameters,
        IReadOnlyList<TsType> arguments,
        out TupleType sourceTuple,
        out TupleType targetTuple,
        out RelationFailure failure) =>
        TryGetDecoratorTupleRemainderFailure(
            rawParameters,
            arguments,
            out sourceTuple,
            out targetTuple,
            out failure,
            out _);

    private static bool TryGetDecoratorTupleRemainderFailure(
        IReadOnlyList<ParameterType> rawParameters,
        IReadOnlyList<TsType> arguments,
        out TupleType sourceTuple,
        out TupleType targetTuple,
        out RelationFailure failure,
        out int? failureArgumentIndex)
    {
        sourceTuple = null!;
        targetTuple = null!;
        failure = null!;
        failureArgumentIndex = null;
        var parameters = rawParameters
            .Where(static parameter => parameter.Name != "this")
            .ToArray();
        if (parameters.Length == 0 || !parameters[^1].IsRest)
        {
            return false;
        }

        var parameterType = TypeRelations.Materialize(parameters[^1].Type);
        if (parameterType is TypeParameterType { Constraint: { } constraint })
        {
            parameterType = TypeRelations.Materialize(constraint);
        }

        if (parameterType is not TupleType tuple)
        {
            return false;
        }

        var restIndex = FindDecoratorTupleVariableRestIndex(tuple);
        if (restIndex < 0 || restIndex == tuple.ElementTypes.Count - 1)
        {
            return false;
        }

        var outerPrefixCount = parameters.Length - 1;
        if (arguments.Count < outerPrefixCount + restIndex)
        {
            return false;
        }

        for (var i = 0; i < outerPrefixCount; i++)
        {
            var prefixType = TypeRelations.Materialize(parameters[i].Type);
            if (!TypeRelations.TryCheckAssignable(arguments[i], prefixType, out _))
            {
                return false;
            }
        }

        for (var i = 0; i < restIndex; i++)
        {
            var prefixType = TypeRelations.Materialize(tuple.ElementTypes[i]);
            if (!TypeRelations.TryCheckAssignable(arguments[outerPrefixCount + i], prefixType, out _))
            {
                return false;
            }
        }

        var remainingArguments = arguments.Skip(outerPrefixCount + restIndex).ToArray();
        var targetElements = tuple.ElementTypes.Skip(restIndex).ToArray();
        var suffixCount = tuple.ElementTypes.Count - restIndex - 1;
        var requiredSuffixCount = 0;
        for (var i = restIndex + 1; i < tuple.ElementTypes.Count; i++)
        {
            if (!tuple.IsOptionalElement(i))
            {
                requiredSuffixCount++;
            }
        }

        var targetOptional = tuple.OptionalElements is { Count: > 0 }
            ? tuple.OptionalElements.Skip(restIndex).ToArray()
            : null;
        var targetDeclared = tuple.DeclaredElementTypes is { Count: > 0 }
            ? tuple.DeclaredElementTypes.Skip(restIndex).ToArray()
            : null;
        var targetRest = tuple.RestElements is { Count: > 0 }
            ? tuple.RestElements.Skip(restIndex).ToArray()
            : new bool[targetElements.Length];
        targetRest[0] = true;
        sourceTuple = new TupleType(remainingArguments);
        targetTuple = new TupleType(
            targetElements,
            isReadonly: false,
            optionalElements: targetOptional,
            declaredElementTypes: targetDeclared,
            restElements: targetRest);
        if (remainingArguments.Length < requiredSuffixCount)
        {
            failure = new RelationFailure(
                DiagnosticMessages.Format(2345, sourceTuple.DisplayName, targetTuple.DisplayName),
                ["  " + DiagnosticMessages.Format(2618, remainingArguments.Length, requiredSuffixCount)],
                2345);
            failureArgumentIndex = remainingArguments.Length == 0
                ? null
                : outerPrefixCount + restIndex;
            return true;
        }

        var restElementType = TypeRelations.Materialize(tuple.ElementTypes[restIndex]);
        if (restElementType is ArrayType restArray)
        {
            restElementType = TypeRelations.Materialize(restArray.ElementType);
        }

        var restAllowedCount = Math.Max(0, remainingArguments.Length - suffixCount);
        for (var i = 0; i < remainingArguments.Length; i++)
        {
            var targetPosition = i < restAllowedCount
                ? 0
                : targetElements.Length - (remainingArguments.Length - i);
            var targetElement = i < restAllowedCount
                ? restElementType
                : TypeRelations.Materialize(targetElements[targetPosition]);
            if (TypeRelations.TryCheckAssignable(remainingArguments[i], targetElement, out var elementFailure))
            {
                continue;
            }

            var chain = new List<string>
            {
                $"  Type at position {i} in source is not compatible with type at position {targetPosition} in target.",
                "    " + elementFailure.Message,
            };
            foreach (var line in elementFailure.Chain)
            {
                chain.Add("  " + line);
            }

            failure = new RelationFailure(elementFailure.Message, chain, elementFailure.PreferredCode);
            failureArgumentIndex = outerPrefixCount + restIndex;
            return true;
        }

        return false;
    }

    // Provenance: pinned typescript-go internal/checker/grammarchecks.go checkGrammarDecorator.
    private void CheckDecoratorGrammar(DecoratorSyntax decorator)
    {
        if (!_grammarCheckedDecorators.Add(decorator))
        {
            return;
        }

        if (decorator.Expression is ParenthesizedExpressionSyntax)
        {
            return;
        }

        var node = decorator.Expression;
        var canHaveCallExpression = true;
        var hasError = false;
        while (true)
        {
            switch (node)
            {
                case NonNullExpressionSyntax nonNull:
                    node = nonNull.Expression;
                    continue;
                case InstantiationExpressionSyntax instantiation:
                    node = instantiation.Expression;
                    continue;
                case CallExpressionSyntax call:
                    if (!canHaveCallExpression || call.IsOptional)
                    {
                        hasError = true;
                    }

                    node = call.Expression;
                    canHaveCallExpression = false;
                    continue;
                case PropertyAccessExpressionSyntax access:
                    if (access.IsOptional)
                    {
                        hasError = true;
                    }

                    node = access.Expression;
                    canHaveCallExpression = false;
                    continue;
                case IdentifierExpressionSyntax:
                    break;
                default:
                    hasError = true;
                    break;
            }

            break;
        }

        if (hasError)
        {
            Report(decorator.Expression.Span, 1497, DiagnosticMessages.Format(1497));
        }
    }

    private static IReadOnlyList<FunctionType> CollectDecoratorCallSignatures(TsType rawType)
    {
        var signatures = new List<FunctionType>();
        var materialized = TypeRelations.Materialize(rawType);
        if (materialized is UnionType union &&
            TryCombineUnionCallableSignatures(union.Types, out var combined))
        {
            signatures.Add(combined);
            return signatures;
        }

        Collect(rawType, signatures, depth: 0);
        return signatures;

        static void Collect(TsType type, List<FunctionType> result, int depth)
        {
            if (depth > 8)
            {
                return;
            }

            switch (TypeRelations.Materialize(type))
            {
                case FunctionType function:
                    result.Add(function);
                    break;
                case ObjectType { CallSignatures.Count: > 0 } callable:
                    result.AddRange(callable.CallSignatures);
                    break;
                case IntersectionType intersection:
                    foreach (var member in intersection.Types)
                    {
                        Collect(member, result, depth + 1);
                    }

                    break;
                case UnionType union:
                    foreach (var member in union.Types)
                    {
                        Collect(member, result, depth + 1);
                    }

                    break;
            }
        }
    }

    private static int CountDecoratorParameters(FunctionType signature) =>
        GetDecoratorParameterCount(signature);

    private static ParameterType? GetDecoratorParameter(IReadOnlyList<ParameterType> parameters, int index)
    {
        if (parameters.Count == 0)
        {
            return null;
        }

        if (index < parameters.Count)
        {
            return parameters[index];
        }

        return parameters[^1].IsRest ? parameters[^1] : null;
    }

    private TsType? TryInstantiateGlobalDecoratorType(string name, IReadOnlyList<TsType> arguments)
    {
        if (!TryLookupGlobalType(name, out var symbol))
        {
            if (string.Equals(name, "TypedPropertyDescriptor", StringComparison.Ordinal))
            {
                // Provenance: pinned typescript-go internal/checker/checker.go
                // newTypedPropertyDescriptorType -> getGlobalTypedPropertyDescriptorType.
                // Record the lazy global resolution only when a checked legacy member
                // decorator actually requests the descriptor type.
                _requiresTypedPropertyDescriptor = true;
            }

            return null;
        }

        return symbol switch
        {
            InterfaceSymbol interfaceSymbol => interfaceSymbol.Instantiate(arguments),
            ClassSymbol classSymbol => classSymbol.Instantiate(arguments),
            TypeAliasSymbol aliasSymbol => aliasSymbol.Instantiate(arguments),
            _ => symbol.Type,
        };
    }

    private void CheckDecoratorApplication(
        DecoratorSyntax decorator,
        int diagnosticCode,
        IReadOnlyList<TsType> effectiveArguments,
        TsType expectedReturnType,
        bool legacyVoidReturnDiagnostic,
        Func<FunctionType, int> getRuntimeArgumentCount,
        bool deferIdentifierUse = false)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go resolveDecorator,
        // checkDecorator, getDecoratorCallSignature and getLegacyDecoratorCallSignature.
        var decoratorType = TypeRelations.Materialize(
            CheckDecoratorExpressionWithOuterFlow(decorator.Expression, deferIdentifierUse));
        if (decoratorType is ErrorType ||
            decoratorType.IsAny ||
            decoratorType is PrimitiveType { DisplayName: "unknown" })
        {
            return;
        }

        var signatures = CollectDecoratorCallSignatures(decoratorType);
        if (signatures.Count == 0)
        {
            ReportDecoratorNotCallable(decorator, decoratorType, diagnosticCode);
            return;
        }

        if (decorator.Expression is not ParenthesizedExpressionSyntax &&
            signatures.All(signature =>
                IsPotentiallyUncalledDecorator(signature, getRuntimeArgumentCount(signature))))
        {
            Report(
                decorator.Span,
                1329,
                DiagnosticMessages.Format(1329, decorator.Expression.Text));
            return;
        }

        var arities = signatures.Select(GetDecoratorArity).ToArray();
        FunctionType? matchedSignature = null;
        IReadOnlyDictionary<object, TsType>? matchedMapping = null;
        RelationFailure? bestFailure = null;
        TsType? bestSourceType = null;
        TsType? bestTargetType = null;
        var bestSpan = default(TextSpan?);
        var hasArityCandidate = false;
        foreach (var signature in signatures)
        {
            var runtimeCount = Math.Clamp(getRuntimeArgumentCount(signature), 0, effectiveArguments.Count);
            var arity = GetDecoratorArity(signature);
            if (runtimeCount < arity.Minimum || (!arity.HasRest && runtimeCount > arity.Maximum))
            {
                continue;
            }

            hasArityCandidate = true;
            IReadOnlyList<TsType> arguments = runtimeCount == effectiveArguments.Count
                ? effectiveArguments
                : effectiveArguments.Take(runtimeCount).ToArray();
            var runtimeParameters = signature.Parameters
                .Where(static parameter => parameter.Name != "this")
                .ToArray();
            if (!TryMatchSignature(
                    signature.TypeParameters,
                    runtimeParameters,
                    arguments,
                    [],
                    inferredTypeArguments: null,
                    out var mapping,
                    out var substitutedParameters,
                    null,
                    null,
                    true))
            {
                continue;
            }

            if (ArgumentsAssignable(substitutedParameters, arguments))
            {
                matchedSignature = signature;
                matchedMapping = mapping;
                break;
            }

            if (bestFailure is null &&
                TryGetDecoratorTupleRemainderFailure(
                    substitutedParameters,
                    arguments,
                    out var remainderSource,
                    out var remainderTarget,
                    out var remainderFailure,
                    out var remainderFailureIndex))
            {
                bestFailure = remainderFailure;
                bestSourceType = remainderSource;
                bestTargetType = remainderTarget;
                bestSpan = remainderFailureIndex is null ? decorator.Span : null;
                continue;
            }

            if (bestFailure is not null)
            {
                continue;
            }

            for (var argumentIndex = 0; argumentIndex < arguments.Count; argumentIndex++)
            {
                var parameter = GetDecoratorParameter(substitutedParameters, argumentIndex);
                if (parameter is null)
                {
                    break;
                }

                var targetType = parameter.IsRest
                    ? GetDecoratorRestParameterTypeAtPosition(substitutedParameters, parameter, argumentIndex, arguments.Count)
                    : TypeRelations.Materialize(parameter.Type);
                if (!TypeRelations.TryCheckAssignable(arguments[argumentIndex], targetType, out var failure))
                {
                    bestFailure = failure;
                    bestSourceType = arguments[argumentIndex];
                    bestTargetType = targetType;
                    bestSpan = null;
                    break;
                }
            }

            if (bestFailure is null && arguments.Count > 0)
            {
                var parameter = GetDecoratorParameter(substitutedParameters, 0);
                if (parameter is not null)
                {
                    var targetType = parameter.IsRest
                        ? GetDecoratorRestParameterTypeAtPosition(substitutedParameters, parameter, 0, arguments.Count)
                        : TypeRelations.Materialize(parameter.Type);
                    bestFailure = RelationFailure.Simple(
                        DiagnosticMessages.Format(2345, arguments[0].DisplayName, targetType.DisplayName),
                        2345);
                    bestSourceType = arguments[0];
                    bestTargetType = targetType;
                    bestSpan = null;
                }
            }
        }

        if (matchedSignature is not null)
        {
            var returnType = TypeRelations.Materialize(
                SubstituteFunctionResultType(matchedSignature.ReturnType, matchedMapping));
            if (returnType.IsAny || returnType is ErrorType)
            {
                return;
            }

            if (legacyVoidReturnDiagnostic)
            {
                if (TypeRelations.TryCheckAssignable(returnType, PrimitiveType.Void, out _))
                {
                    return;
                }

                Report(
                    decorator.Expression.Span,
                    1271,
                    DiagnosticMessages.Format(1271, returnType.DisplayName));
                return;
            }

            if (TypeRelations.TryCheckAssignable(returnType, expectedReturnType, out var returnFailure))
            {
                return;
            }

            var message = DiagnosticMessages.Format(1270, returnType.DisplayName, expectedReturnType.DisplayName);
            if (returnFailure.Chain.Count > 0)
            {
                message += "\n" + string.Join("\n", returnFailure.Chain);
            }

            Report(decorator.Expression.Span, 1270, message);
            return;
        }

        if (!hasArityCandidate)
        {
            ReportDecoratorArityError(decorator, arities, effectiveArguments.Count, diagnosticCode);
            return;
        }

        if (bestFailure is not null && bestSourceType is not null && bestTargetType is not null)
        {
            ReportDecoratorArgumentFailure(
                decorator,
                bestSourceType,
                bestTargetType,
                bestFailure,
                diagnosticCode,
                bestSpan);
            return;
        }

        ReportDecoratorArityError(decorator, arities, effectiveArguments.Count, diagnosticCode);
    }

    private void CheckStandardMemberDecoratorSignatures(
        IReadOnlyList<ClassElementSyntax> members,
        ClassDeclarationSyntax? declaringClass,
        ClassExpressionSyntax? classExpression)
    {
        if (members.Count == 0 || (declaringClass is null && classExpression is null))
        {
            return;
        }

        TsType? instanceType = null;
        TsType? staticType = null;
        ConstructorType? classExpressionConstructor = null;
        foreach (var member in members)
        {
            if (!member.HasDecorators || !IsValidStandardDecoratorMember(member))
            {
                continue;
            }

            var name = GetDecoratorMemberName(member);
            if (name is null)
            {
                continue;
            }

            if (instanceType is null || staticType is null)
            {
                if (declaringClass is not null)
                {
                    if (!TryGetDecoratorClassTypes(declaringClass, out var resolvedInstance, out var resolvedStatic))
                    {
                        continue;
                    }

                    instanceType = resolvedInstance;
                    staticType = resolvedStatic;
                }
                else
                {
                    if (staticType is null || classExpressionConstructor is null)
                    {
                        staticType = BuildClassExpressionDecoratorTargetType(
                            classExpression!,
                            out classExpressionConstructor!);
                    }

                    instanceType = classExpressionConstructor!.InstanceType;
                }
            }

            var isStatic = GetDecoratorMemberIsStatic(member);
            var thisType = isStatic ? staticType : instanceType;
            var parentType = thisType;
            var isPrivate = name is LiteralNameSyntax { Kind: SyntaxKind.PrivateIdentifier };
            var keyType = ResolveDecoratorMemberKeyType(name);
            var valueType = ResolveDecoratorMemberValueType(parentType, member, name);
            var contextInterface = member switch
            {
                MethodDeclarationSyntax => "ClassMethodDecoratorContext",
                GetAccessorDeclarationSyntax => "ClassGetterDecoratorContext",
                SetAccessorDeclarationSyntax => "ClassSetterDecoratorContext",
                PropertyDeclarationSyntax property when (property.Modifiers & SyntaxModifiers.Accessor) != 0 =>
                    "ClassAccessorDecoratorContext",
                PropertyDeclarationSyntax => "ClassFieldDecoratorContext",
                _ => "ClassFieldDecoratorContext",
            };
            var contextBase = TryInstantiateGlobalDecoratorType(contextInterface, [thisType, valueType]);
            TsType contextType;
            if (contextBase is null)
            {
                contextType = PrimitiveType.Any;
            }
            else
            {
                var overrideType = new ObjectType(
                    name: null,
                    propertyResolver: () =>
                    [
                        new TsProperty("name", keyType, IsOptional: false, IsReadonly: true),
                        new TsProperty(
                            "private",
                            CreateDecoratorBooleanLiteral(isPrivate),
                            IsOptional: false,
                            IsReadonly: true),
                        new TsProperty(
                            "static",
                            CreateDecoratorBooleanLiteral(isStatic),
                            IsOptional: false,
                            IsReadonly: true),
                    ]);
                contextType = IntersectionType.CreateNormalized([contextBase, overrideType]);
            }

            TsType targetType;
            TsType nonOptionalReturnType;
            int diagnosticCode;
            if (member is MethodDeclarationSyntax)
            {
                targetType = valueType;
                nonOptionalReturnType = valueType;
                diagnosticCode = 1241;
            }
            else if (member is GetAccessorDeclarationSyntax)
            {
                targetType = new FunctionType([], valueType);
                nonOptionalReturnType = targetType;
                diagnosticCode = 1241;
            }
            else if (member is SetAccessorDeclarationSyntax)
            {
                targetType = new FunctionType(
                    [new ParameterType("value", valueType, isOptional: false, isRest: false)],
                    PrimitiveType.Void);
                nonOptionalReturnType = targetType;
                diagnosticCode = 1241;
            }
            else if (member is PropertyDeclarationSyntax property &&
                     (property.Modifiers & SyntaxModifiers.Accessor) != 0)
            {
                targetType = TryInstantiateGlobalDecoratorType(
                        "ClassAccessorDecoratorTarget",
                        [thisType, valueType])
                    ?? PrimitiveType.Any;
                nonOptionalReturnType = TryInstantiateGlobalDecoratorType(
                        "ClassAccessorDecoratorResult",
                        [thisType, valueType])
                    ?? PrimitiveType.Any;
                diagnosticCode = 1240;
            }
            else
            {
                targetType = PrimitiveType.Undefined;
                nonOptionalReturnType = new FunctionType(
                    [
                        new ParameterType("value", valueType, isOptional: false, isRest: false),
                    ],
                    valueType,
                    thisParameter: new ParameterType("this", thisType, isOptional: false, isRest: false));
                diagnosticCode = 1240;
            }

            var expectedReturnType = new UnionType([PrimitiveType.Void, nonOptionalReturnType]);
            foreach (var decorator in member.Decorators)
            {
                CheckDecoratorGrammar(decorator);
                CheckDecoratorApplication(
                    decorator,
                    diagnosticCode,
                    [targetType, contextType],
                    expectedReturnType,
                    legacyVoidReturnDiagnostic: false,
                    static signature => Math.Min(Math.Max(CountDecoratorParameters(signature), 1), 2),
                    deferIdentifierUse: member is GetAccessorDeclarationSyntax or SetAccessorDeclarationSyntax);
            }
        }
    }

    private static bool IsValidStandardDecoratorMember(ClassElementSyntax member) => member switch
    {
        PropertyDeclarationSyntax property =>
            (property.Modifiers & (SyntaxModifiers.Abstract | SyntaxModifiers.Declare)) == 0,
        MethodDeclarationSyntax method => method.Body is not null,
        GetAccessorDeclarationSyntax getter => getter.Body is not null,
        SetAccessorDeclarationSyntax setter => setter.Body is not null,
        _ => false,
    };

    private static NameSyntax? GetDecoratorMemberName(ClassElementSyntax member) => member switch
    {
        PropertyDeclarationSyntax property => property.Name,
        MethodDeclarationSyntax method => method.Name,
        GetAccessorDeclarationSyntax getter => getter.Name,
        SetAccessorDeclarationSyntax setter => setter.Name,
        _ => null,
    };

    private static bool GetDecoratorMemberIsStatic(ClassElementSyntax member) => member switch
    {
        PropertyDeclarationSyntax property => (property.Modifiers & SyntaxModifiers.Static) != 0,
        MethodDeclarationSyntax method => (method.Modifiers & SyntaxModifiers.Static) != 0,
        GetAccessorDeclarationSyntax getter => (getter.Modifiers & SyntaxModifiers.Static) != 0,
        SetAccessorDeclarationSyntax setter => (setter.Modifiers & SyntaxModifiers.Static) != 0,
        _ => false,
    };

    private bool TryGetDecoratorClassTypes(
        ClassDeclarationSyntax declaration,
        out TsType instanceType,
        out TsType staticType)
    {
        var namespacePath = _classDeclarationNamespacePaths.TryGetValue(declaration, out var recordedPath)
            ? recordedPath
            : [];
        var value = FindLegacyClassValueSymbol(declaration, namespacePath);
        if (value is not null && !value.IsTypeResolved)
        {
            ResolveValueSymbolType(value, topLevel: false);
        }

        var classSymbol = value?.DeclarationTypeSymbol as ClassSymbol ??
            ResolveClassSymbol(namespacePath, declaration);
        if (classSymbol is not null && !ReferenceEquals(classSymbol.Declaration, declaration))
        {
            classSymbol = null;
        }

        var className = classSymbol?.Name ?? declaration.Name?.Value ?? "default";
        instanceType = classSymbol?.Type ??
            value?.DeclarationTypeSymbol?.Type ??
            (TsType)new ClassSymbol(className, declaration, _resolver, namespacePath).Type;
        staticType = BuildLegacyClassDecoratorTargetType(declaration, out _);
        return true;
    }

    private TsType ResolveDecoratorMemberValueType(
        TsType parentType,
        ClassElementSyntax member,
        NameSyntax name)
    {
        var propertyName = Unquote(name.Value);
        if (TypeRelations.Materialize(parentType) is ObjectType objectType &&
            objectType.GetProperty(propertyName) is { } property)
        {
            var propertyType = TypeRelations.Materialize(property.Type);
            if (member is MethodDeclarationSyntax method &&
                method.Body is not null &&
                method.ReturnType is null &&
                propertyType is FunctionType functionType)
            {
                var returnExpressions = new List<ExpressionSyntax>();
                var sawBareReturn = false;
                CollectLegacyDecoratorReturnStatements(method.Body, returnExpressions, ref sawBareReturn);
                if (returnExpressions.Count == 0 && !sawBareReturn)
                {
                    var inferredReturn = (method.Modifiers & SyntaxModifiers.Async) != 0
                        ? TryInstantiateGlobalDecoratorType("Promise", [PrimitiveType.Void]) ?? PrimitiveType.Any
                        : PrimitiveType.Void;
                    return new FunctionType(
                        functionType.Parameters,
                        inferredReturn,
                        functionType.Name,
                        functionType.TypeParameterNames,
                        functionType.TypeParameters,
                        functionType.TypePredicate,
                        functionType.AliasDisplayName,
                        functionType.BivariantParameters);
                }
            }

            return propertyType;
        }

        return member switch
        {
            PropertyDeclarationSyntax { Type: { } propertyType } =>
                TypeRelations.Materialize(_resolver.ResolveType(propertyType, CurrentTypeEnvironment)),
            PropertyDeclarationSyntax { Initializer: { } initializer } =>
                TypeRelations.Materialize(CheckExpression(initializer)),
            GetAccessorDeclarationSyntax { ReturnType: { } returnType } =>
                TypeRelations.Materialize(_resolver.ResolveType(returnType, CurrentTypeEnvironment)),
            SetAccessorDeclarationSyntax { Parameters.Count: > 0 } setter when setter.Parameters[0].Type is { } parameterType =>
                TypeRelations.Materialize(_resolver.ResolveType(parameterType, CurrentTypeEnvironment)),
            _ => PrimitiveType.Any,
        };
    }

    private TsType ResolveDecoratorMemberKeyType(NameSyntax name)
    {
        if (name is ComputedPropertyNameSyntax computed)
        {
            var computedType = TypeRelations.Materialize(CheckExpression(computed.Expression));
            return IsDecoratorSymbolLikeType(computedType) ||
                computedType is LiteralType or TemplateLiteralType or EnumType
                    ? computedType
                    : PrimitiveType.String;
        }

        var keyText = Unquote(name.Value);
        return new LiteralType(
            new ExpressionSyntaxValue(JsStringCodec.Quote(keyText)),
            PrimitiveType.String);
    }

    private static bool IsDecoratorSymbolLikeType(TsType type) => TypeRelations.Materialize(type) switch
    {
        PrimitiveType { DisplayName: "symbol" } => true,
        LiteralType { BaseType.DisplayName: "symbol" } => true,
        _ => false,
    };

    private static LiteralType CreateDecoratorBooleanLiteral(bool value) =>
        new(new ExpressionSyntaxValue(value ? "true" : "false"), PrimitiveType.Boolean);
}
