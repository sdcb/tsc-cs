using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private readonly HashSet<ClassDeclarationSyntax> _checkedClassDecoratorScopes =
        new(ReferenceEqualityComparer.Instance);

    // Provenance: pinned typescript-go internal/checker/checker.go
    // checkResolvedBlockScopedVariable / isBlockScopedNameDeclaredBeforeUse.
    // Class decorators and class member decorators evaluate before the class binding is
    // initialized; direct references (including immediately invoked functions) report TS2449,
    // while deferred references inside non-IIFE functions are allowed.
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
                new HashSet<string>(StringComparer.Ordinal));
        }

        foreach (var member in declaration.Members)
        {
            foreach (var decorator in member.Decorators)
            {
                WalkDecoratorExpression(
                    declaration,
                    decorator.Expression,
                    new HashSet<string>(StringComparer.Ordinal));
            }
        }
    }

    private void CheckDecoratorIdentifierUse(
        ClassDeclarationSyntax currentClass,
        string name,
        TextSpan span,
        IReadOnlySet<string> shadowed)
    {
        if (shadowed.Contains(name) || !TryLookupValueIncludingGlobals(name, out var symbol))
        {
            return;
        }

        var target = symbol.ClassDeclaration ??
            (symbol.DeclarationTypeSymbol as ClassSymbol)?.Declaration;
        if (target is null ||
            !ReferenceEquals(target.Source, _sourceFile.Source) ||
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
    }

    private void WalkDecoratorExpression(
        ClassDeclarationSyntax currentClass,
        ExpressionSyntax expression,
        IReadOnlySet<string> shadowed)
    {
        switch (expression)
        {
            case IdentifierExpressionSyntax identifier:
                CheckDecoratorIdentifierUse(currentClass, identifier.Value, identifier.Span, shadowed);
                return;
            case ParenthesizedExpressionSyntax parenthesized:
                WalkDecoratorExpression(currentClass, parenthesized.Expression, shadowed);
                return;
            case CallExpressionSyntax call:
                var callee = UnwrapParentheses(call.Expression);
                if (callee is ArrowFunctionSyntax arrow)
                {
                    WalkInvokedDecoratorArrow(currentClass, arrow, shadowed);
                }
                else if (callee is FunctionExpressionSyntax functionExpression)
                {
                    WalkInvokedDecoratorFunction(currentClass, functionExpression, shadowed);
                }
                else
                {
                    WalkDecoratorExpression(currentClass, call.Expression, shadowed);
                }

                foreach (var argument in call.Arguments)
                {
                    WalkDecoratorExpression(currentClass, argument, shadowed);
                }

                return;
            case ArrowFunctionSyntax:
            case FunctionExpressionSyntax:
                // Non-IIFE function bodies are deferred until invoked later.
                return;
            case PropertyAccessExpressionSyntax propertyAccess:
                WalkDecoratorExpression(currentClass, propertyAccess.Expression, shadowed);
                return;
            case ElementAccessExpressionSyntax elementAccess:
                WalkDecoratorExpression(currentClass, elementAccess.Expression, shadowed);
                WalkDecoratorExpression(currentClass, elementAccess.ArgumentExpression, shadowed);
                return;
            case NewExpressionSyntax newExpression:
                WalkDecoratorExpression(currentClass, newExpression.Expression, shadowed);
                foreach (var argument in newExpression.Arguments)
                {
                    WalkDecoratorExpression(currentClass, argument, shadowed);
                }

                return;
            case BinaryExpressionSyntax binary:
                WalkDecoratorExpression(currentClass, binary.Left, shadowed);
                WalkDecoratorExpression(currentClass, binary.Right, shadowed);
                return;
            case AssignmentExpressionSyntax assignment:
                WalkDecoratorExpression(currentClass, assignment.Left, shadowed);
                WalkDecoratorExpression(currentClass, assignment.Right, shadowed);
                return;
            case ConditionalExpressionSyntax conditional:
                WalkDecoratorExpression(currentClass, conditional.Condition, shadowed);
                WalkDecoratorExpression(currentClass, conditional.WhenTrue, shadowed);
                WalkDecoratorExpression(currentClass, conditional.WhenFalse, shadowed);
                return;
            case PrefixUnaryExpressionSyntax prefix:
                WalkDecoratorExpression(currentClass, prefix.Operand, shadowed);
                return;
            case PostfixUnaryExpressionSyntax postfix:
                WalkDecoratorExpression(currentClass, postfix.Operand, shadowed);
                return;
            case AsExpressionSyntax asExpression:
                WalkDecoratorExpression(currentClass, asExpression.Expression, shadowed);
                return;
            case TypeAssertionExpressionSyntax typeAssertion:
                WalkDecoratorExpression(currentClass, typeAssertion.Expression, shadowed);
                return;
            case NonNullExpressionSyntax nonNull:
                WalkDecoratorExpression(currentClass, nonNull.Expression, shadowed);
                return;
            case InstantiationExpressionSyntax instantiation:
                WalkDecoratorExpression(currentClass, instantiation.Expression, shadowed);
                return;
            case SpreadElementSyntax spread:
                WalkDecoratorExpression(currentClass, spread.Expression, shadowed);
                return;
            case YieldExpressionSyntax { Expression: { } yielded }:
                WalkDecoratorExpression(currentClass, yielded, shadowed);
                return;
            case ArrayLiteralExpressionSyntax array:
                foreach (var element in array.Elements)
                {
                    WalkDecoratorExpression(currentClass, element, shadowed);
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
                                WalkDecoratorExpression(currentClass, computed.Expression, shadowed);
                            }

                            WalkDecoratorExpression(currentClass, assignment.Initializer, shadowed);
                            break;
                        case ShorthandPropertyAssignmentSyntax shorthand:
                            CheckDecoratorIdentifierUse(
                                currentClass,
                                shorthand.Name.Value,
                                shorthand.Name.Span,
                                shadowed);
                            if (shorthand.Initializer is not null)
                            {
                                WalkDecoratorExpression(currentClass, shorthand.Initializer, shadowed);
                            }

                            break;
                        case SpreadAssignmentSyntax spreadAssignment:
                            WalkDecoratorExpression(currentClass, spreadAssignment.Expression, shadowed);
                            break;
                        case MethodDeclarationSyntax method:
                            if (method.Name is ComputedPropertyNameSyntax methodComputed)
                            {
                                WalkDecoratorExpression(currentClass, methodComputed.Expression, shadowed);
                            }

                            break;
                        case GetAccessorDeclarationSyntax getter:
                            if (getter.Name is ComputedPropertyNameSyntax getterComputed)
                            {
                                WalkDecoratorExpression(currentClass, getterComputed.Expression, shadowed);
                            }

                            break;
                        case SetAccessorDeclarationSyntax setter:
                            if (setter.Name is ComputedPropertyNameSyntax setterComputed)
                            {
                                WalkDecoratorExpression(currentClass, setterComputed.Expression, shadowed);
                            }

                            break;
                    }
                }

                return;
            case TemplateExpressionSyntax template:
                foreach (var span in template.Spans)
                {
                    WalkDecoratorExpression(currentClass, span.Expression, shadowed);
                }

                return;
            case TaggedTemplateExpressionSyntax tagged:
                WalkDecoratorExpression(currentClass, tagged.Tag, shadowed);
                WalkDecoratorExpression(currentClass, tagged.Template, shadowed);
                return;
        }
    }

    private void WalkInvokedDecoratorArrow(
        ClassDeclarationSyntax currentClass,
        ArrowFunctionSyntax arrow,
        IReadOnlySet<string> shadowed)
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
                WalkDecoratorExpression(currentClass, parameter.Initializer, inner);
            }
        }

        if (arrow.Body is ExpressionSyntax bodyExpression)
        {
            WalkDecoratorExpression(currentClass, bodyExpression, inner);
        }
        else if (arrow.Body is BlockSyntax bodyBlock)
        {
            WalkDecoratorBlock(currentClass, bodyBlock, inner);
        }
    }

    private void WalkInvokedDecoratorFunction(
        ClassDeclarationSyntax currentClass,
        FunctionExpressionSyntax expression,
        IReadOnlySet<string> shadowed)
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
            WalkDecoratorBlock(currentClass, declaration.Body, inner);
        }
    }

    private void WalkDecoratorBlock(
        ClassDeclarationSyntax currentClass,
        BlockSyntax block,
        IReadOnlySet<string> shadowed)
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
                    WalkDecoratorBlock(currentClass, nestedBlock, inner);
                    break;
                case VariableStatementSyntax variableStatement:
                    foreach (var declaration in variableStatement.DeclarationList.Declarations)
                    {
                        if (declaration.Initializer is not null)
                        {
                            WalkDecoratorExpression(currentClass, declaration.Initializer, inner);
                        }
                    }

                    break;
                case ExpressionStatementSyntax expressionStatement:
                    WalkDecoratorExpression(currentClass, expressionStatement.Expression, inner);
                    break;
                case ReturnStatementSyntax { Expression: { } returnExpression }:
                    WalkDecoratorExpression(currentClass, returnExpression, inner);
                    break;
                case ThrowStatementSyntax throwStatement:
                    WalkDecoratorExpression(currentClass, throwStatement.Expression, inner);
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
        var decoratorType = TypeRelations.Materialize(CheckExpression(decorator.Expression));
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
