using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private readonly HashSet<ClassDeclarationSyntax> _checkedClassDecoratorScopes =
        new(ReferenceEqualityComparer.Instance);

    private enum DecoratorUseContext
    {
        Class,
        Property,
        MemberOrParameter,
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
            var memberContext = member is PropertyDeclarationSyntax
                ? DecoratorUseContext.Property
                : DecoratorUseContext.MemberOrParameter;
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

        var enumDeclaration = receiverSymbol.EnumDeclaration ??
            (receiverSymbol.DeclarationTypeSymbol as EnumSymbol)?.Declaration;
        if (enumDeclaration is null ||
            !ReferenceEquals(enumDeclaration.Source, _sourceFile.Source) ||
            (enumDeclaration.Modifiers & SyntaxModifiers.Declare) != 0)
        {
            return;
        }

        // Provenance: pinned typescript-go internal/checker/checker.go
        // checkPropertyNotUsedBeforeDeclaration. A property access inside a property
        // decorator runs while the property initializer is being evaluated; referencing an
        // enum member declared later is reported on the accessed property name.
        var propertyName = Unquote(access.Name.Value);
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
    }

    private TsType CheckDecoratorExpressionWithOuterFlow(ExpressionSyntax expression)
    {
        _decoratorOuterFlowDepth++;
        try
        {
            return CheckExpression(expression);
        }
        finally
        {
            _decoratorOuterFlowDepth--;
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
                    CheckDecoratorPropertyUseBeforeInitialization(propertyAccess, shadowed);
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
        var inner = new HashSet<string>(shadowed, StringComparer.Ordinal);
        foreach (var parameter in arrow.Parameters)
        {
            CollectBindingNames(parameter.Name, inner);
        }

        foreach (var parameter in arrow.Parameters)
        {
            if (parameter.Initializer is not null)
            {
                WalkDecoratorExpression(currentClass, parameter.Initializer, inner, context);
            }
        }

        if (arrow.Body is ExpressionSyntax bodyExpression)
        {
            WalkDecoratorExpression(currentClass, bodyExpression, inner, context);
        }
        else if (arrow.Body is BlockSyntax bodyBlock)
        {
            WalkDecoratorBlock(currentClass, bodyBlock, inner, context);
        }
    }

    private void WalkInvokedDecoratorFunction(
        ClassDeclarationSyntax currentClass,
        FunctionExpressionSyntax expression,
        IReadOnlySet<string> shadowed,
        DecoratorUseContext context)
    {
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
            WalkDecoratorBlock(currentClass, declaration.Body, inner, context);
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
                foreach (var decorator in parameter.Decorators)
                {
                    Report(decorator.Span, 1206, DiagnosticMessages.Format(1206));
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

    private void CheckLegacyMethodDecorator(DecoratorSyntax decorator)
    {
        // Provenance: pinned typescript-go internal/checker/checker.go resolveDecorator,
        // isPotentiallyUncalledDecorator and getLegacyDecoratorArgumentCount. Legacy method
        // and accessor decorators accept two runtime arguments when all callable signatures
        // take at most two parameters; otherwise the runtime supplies the descriptor as a third.
        var decoratorType = TypeRelations.Materialize(CheckDecoratorExpressionWithOuterFlow(decorator.Expression));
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
                var key = ((getter.Modifiers & SyntaxModifiers.Static) != 0, Unquote(getter.Name.Value));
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
                var key = ((setter.Modifiers & SyntaxModifiers.Static) != 0, Unquote(setter.Name.Value));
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

    private void CheckClassDecorators(
        IReadOnlyList<DecoratorSyntax> decorators,
        bool isClassExpression = false)
    {
        // Provenance: pinned typescript-go internal/ast/utilities.go NodeCanBeDecorated
        // and internal/checker/grammarchecks.go checkGrammarModifiers. Standard decorators
        // may decorate class expressions; legacy decorators may only decorate declarations.
        if (isClassExpression && Options?.EffectiveExperimentalDecorators == true)
        {
            foreach (var decorator in decorators)
            {
                Report(decorator.Span, 1206, DiagnosticMessages.Format(1206));
            }

            return;
        }

        if (Options?.EffectiveExperimentalDecorators == true)
        {
            CheckLegacyClassDecorators(decorators);
            return;
        }

        foreach (var decorator in decorators)
        {
            var decoratorType = TypeRelations.Materialize(CheckExpression(decorator.Expression));
            IReadOnlyList<FunctionType> signatures = decoratorType switch
            {
                FunctionType function => [function],
                ObjectType { CallSignatures.Count: > 0 } callable => callable.CallSignatures,
                _ => [],
            };
            if (signatures.Count == 0 || signatures.Any(IsClassDecoratorApplicable))
            {
                continue;
            }

            ReportClassDecoratorSignatureError(decorator, signatures[0]);
        }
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
        var parameters = signature.Parameters
            .Where(static parameter => parameter.Name != "this")
            .ToArray();
        var hasRest = parameters.Any(static parameter => parameter.IsRest);
        var minimum = parameters.Count(static parameter => !parameter.IsRest && !parameter.IsOptional);
        var maximum = hasRest ? int.MaxValue : parameters.Length;
        // Standard decorators clamp the candidate argument count to one or two arguments
        // when checking whether a callable signature can be used as a decorator.
        var effectiveArguments = Math.Min(Math.Max(parameters.Length, 1), 2);
        return (minimum, maximum, hasRest, effectiveArguments);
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

            IReadOnlyList<FunctionType> signatures = decoratorExpressionType switch
            {
                FunctionType function => [function],
                ObjectType { CallSignatures.Count: > 0 } callable => callable.CallSignatures,
                _ => [],
            };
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
            TsType? bestParameterType = null;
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
                        out var substitutedParameters))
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

                var parameter = substitutedParameters[0];
                var parameterType = parameter.IsRest
                    ? GetDecoratorRestParameterType(parameter.Type)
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
                    bestParameterType = parameterType;
                }
            }

            if (matchedSignature is null)
            {
                if (bestFailure is not null && bestParameterType is not null)
                {
                    ReportLegacyClassDecoratorArgumentFailure(
                        decorator,
                        targetType,
                        bestParameterType,
                        bestFailure);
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
                1238,
                DiagnosticMessages.Format(1238) + "\n  " +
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
            1238,
            DiagnosticMessages.Format(1238) + "\n  " +
            DiagnosticMessages.Format(chainCode, expected, runtimeArguments));
    }

    private void ReportLegacyClassDecoratorNotCallable(DecoratorSyntax decorator, TsType decoratorType)
    {
        var displayName = FormatLegacyDecoratorCalleeTypeName(decoratorType);
        var message = DiagnosticMessages.Format(1238) + "\n" +
            "  This expression is not callable.\n" +
            $"    Type '{displayName}' has no call signatures.";
        Report(decorator.Expression.Span, 1238, message);
    }

    private static string FormatLegacyDecoratorCalleeTypeName(TsType type)
    {
        var materialized = TypeRelations.Materialize(type);
        return materialized switch
        {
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
        RelationFailure failure)
    {
        var collapsed = CollapseLegacyDecoratorPropertySignatureFailure(failure, targetType, parameterType);
        string inner;
        if (collapsed.PreferredCode is int preferredCode && preferredCode is 2739 or 2740 or 2741)
        {
            inner = collapsed.Format();
        }
        else
        {
            inner = DiagnosticMessages.Format(2345, targetType.DisplayName, parameterType.DisplayName);
            if (collapsed.Chain.Count > 0)
            {
                inner += "\n" + string.Join("\n", collapsed.Chain);
            }
        }

        var message = DiagnosticMessages.Format(1238) + "\n  " +
            inner.Replace("\n", "\n  ", StringComparison.Ordinal);
        Report(decorator.Expression.Span, 1238, message);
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
            (TsType)new ClassSymbol(className, declaration, _resolver).Type;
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
            indexSignatures);
    }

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

        TsType targetType = PrimitiveType.Object;
        if (declaration.Name is { } className &&
            _values.TryGetValue(className.Value, out var classValue))
        {
            if (!classValue.IsTypeResolved)
            {
                ResolveValueSymbolType(classValue, topLevel: false);
            }

            targetType = TypeRelations.Materialize(classValue.Type);
        }

        var runtimeArguments = new TsType[]
        {
            targetType,
            PrimitiveType.Undefined,
            PrimitiveType.Number,
        };
        foreach (var constructor in declaration.Members.OfType<ConstructorDeclarationSyntax>())
        {
            foreach (var parameter in constructor.Parameters)
            {
                if (!parameter.HasDecorators)
                {
                    continue;
                }

                foreach (var decorator in parameter.Decorators)
                {
                    CheckLegacyParameterDecorator(decorator, runtimeArguments);
                }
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
                ? GetDecoratorRestParameterType(parameter.Type)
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

    private static TsType GetDecoratorRestParameterType(TsType type)
    {
        var materialized = TypeRelations.Materialize(type);
        return materialized switch
        {
            ArrayType array => TypeRelations.Materialize(array.ElementType),
            TupleType tuple when tuple.ElementTypes.Count > 0 => TypeRelations.Materialize(tuple.ElementTypes[^1]),
            _ => materialized,
        };
    }
}
