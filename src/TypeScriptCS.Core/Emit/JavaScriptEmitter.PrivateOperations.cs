using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private static readonly object ClassStaticPrivateOperationScope = new();

    private sealed record PrivateOperationPlan(
        string PrivateName,
        string? ReceiverTempName,
        string? ResultTempName,
        string? OperationTempName,
        bool IsPrefix,
        string Operator);

    private sealed record PrivateDestructuringTargetPlan(
        PropertyAccessExpressionSyntax Target,
        string ReceiverTempName,
        string ValueParamName);

    private sealed record PrivateDestructuringPlan(
        IReadOnlyList<PrivateDestructuringTargetPlan> Targets);

    private Dictionary<SyntaxNode, PrivateOperationPlan>? _privateOperationPlansStorage;
    private Dictionary<AssignmentExpressionSyntax, PrivateDestructuringPlan>? _privateDestructuringPlansStorage;
    private Dictionary<object, List<string>>? _scopedPrivateTempDeclarationsStorage;
    private HashSet<object>? _plannedPrivateOperationScopesStorage;
    private HashSet<object>? _plannedPrivateParameterScopesStorage;
    private List<string>? _privateOperationHoistedTempSink;
    private Dictionary<SyntaxNode, PrivateOperationPlan> _privateOperationPlans =>
        _privateOperationPlansStorage ??= new(ReferenceEqualityComparer.Instance);
    private Dictionary<AssignmentExpressionSyntax, PrivateDestructuringPlan> _privateDestructuringPlans =>
        _privateDestructuringPlansStorage ??= new(ReferenceEqualityComparer.Instance);
    private Dictionary<object, List<string>> _scopedPrivateTempDeclarations =>
        _scopedPrivateTempDeclarationsStorage ??= new(ReferenceEqualityComparer.Instance);
    private HashSet<object> _plannedPrivateOperationScopes =>
        _plannedPrivateOperationScopesStorage ??= new(ReferenceEqualityComparer.Instance);
    private HashSet<object> _plannedPrivateParameterScopes =>
        _plannedPrivateParameterScopesStorage ??= new(ReferenceEqualityComparer.Instance);

    private void ResetPrivateOperationFeatures()
    {
        _privateOperationPlansStorage?.Clear();
        _privateDestructuringPlansStorage?.Clear();
        _scopedPrivateTempDeclarationsStorage?.Clear();
        _plannedPrivateOperationScopesStorage?.Clear();
        _plannedPrivateParameterScopesStorage?.Clear();
        _privateOperationHoistedTempSink = null;
    }

    private void PreparePrivateOperationParameterHoistsForScope(
        object scopeKey,
        IReadOnlyList<ParameterSyntax> parameters)
    {
        if (_currentClassPlan?.TransformPrivate != true ||
            (_currentClassPlan.PrivateFields.Count == 0 && _currentClassPlan.PrivateAccesses.Count == 0) ||
            parameters.Count == 0 ||
            !_plannedPrivateParameterScopes.Add(scopeKey))
        {
            return;
        }

        RecordLegacyParameterList(scopeKey, parameters);
        ReserveObjectRestParameterTempNames(parameters);
        var reservation = ReserveBindingPatternParameterNames(scopeKey, parameters);
        var previousScope = _currentLegacyTempScope;
        var previousParameterInitializer = _planningParameterInitializer;
        _currentLegacyTempScope = scopeKey;
        _planningParameterInitializer = true;
        try
        {
            foreach (var parameter in parameters)
            {
                if (parameter.Initializer is not null)
                {
                    PlanPrivateOperationExpression(scopeKey, parameter.Initializer);
                }

                PlanPrivateOperationBindingName(scopeKey, parameter.Name);
            }
        }
        finally
        {
            _currentLegacyTempScope = previousScope;
            _planningParameterInitializer = previousParameterInitializer;
        }

        CommitOrRollbackParameterReservation(reservation, scopeKey);
        FinalizeHoistedParameterPlansForScope(scopeKey, parameters);
    }

    private void PreparePrivateOperationConstructorParametersInline(
        object scopeKey,
        IReadOnlyList<ParameterSyntax> parameters)
    {
        if (_currentClassPlan?.TransformPrivate != true ||
            (_currentClassPlan.PrivateFields.Count == 0 && _currentClassPlan.PrivateAccesses.Count == 0) ||
            parameters.Count == 0 ||
            !_plannedPrivateParameterScopes.Add(scopeKey))
        {
            return;
        }

        foreach (var parameter in parameters)
        {
            if (parameter.Initializer is not null)
            {
                PlanPrivateOperationExpression(ClassStaticPrivateOperationScope, parameter.Initializer);
            }

            PlanPrivateOperationBindingName(ClassStaticPrivateOperationScope, parameter.Name);
        }
    }

    private void PlanPrivateOperationBindingName(object scopeKey, NameSyntax name)
    {
        switch (name)
        {
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    PlanPrivateOperationBindingName(scopeKey, element.Name);
                    if (element.Initializer is not null)
                    {
                        PlanPrivateOperationExpression(scopeKey, element.Initializer);
                    }
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    PlanPrivateOperationBindingName(scopeKey, element.Name);
                    if (element.Initializer is not null)
                    {
                        PlanPrivateOperationExpression(scopeKey, element.Initializer);
                    }
                }

                break;
        }
    }

    private void PreparePrivateOperationTempsForScope(
        object scopeKey,
        IReadOnlyList<PropertyDeclarationSyntax>? leadingFieldInitializers,
        IReadOnlyList<StatementSyntax>? statements)
    {
        if (_currentClassPlan?.TransformPrivate != true ||
            !_plannedPrivateOperationScopes.Add(scopeKey))
        {
            return;
        }

        if (leadingFieldInitializers is not null)
        {
            foreach (var field in leadingFieldInitializers)
            {
                if (field.Initializer is not null)
                {
                    PlanPrivateOperationExpression(scopeKey, field.Initializer);
                }
            }
        }

        if (statements is not null)
        {
            foreach (var statement in statements)
            {
                PlanPrivateOperationStatement(scopeKey, statement);
            }
        }
    }

    private void PreparePrivateOperationTempsForSyntheticConstructor(
        SyntaxNode classNode,
        IReadOnlyList<(PropertyDeclarationSyntax Field, bool IsPrivate)> initializers)
    {
        if (_currentClassPlan?.TransformPrivate != true ||
            !_plannedPrivateOperationScopes.Add(classNode))
        {
            return;
        }

        foreach (var (field, _) in initializers)
        {
            if (field.Initializer is not null)
            {
                PlanPrivateOperationExpression(classNode, field.Initializer);
            }
        }
    }

    private void PreparePrivateOperationTempsForConstructor(
        BlockSyntax body,
        IReadOnlyList<(PropertyDeclarationSyntax Field, bool IsPrivate)> initializers)
    {
        if (_currentClassPlan?.TransformPrivate != true ||
            !_plannedPrivateOperationScopes.Add(body))
        {
            return;
        }

        foreach (var (field, _) in initializers)
        {
            if (field.Initializer is not null)
            {
                PlanPrivateOperationExpression(body, field.Initializer);
            }
        }

        foreach (var statement in body.Statements)
        {
            PlanPrivateOperationStatement(body, statement);
        }
    }

    private void PreparePrivateOperationTempsForArrow(ArrowFunctionSyntax arrow, ExpressionSyntax expression)
    {
        if (_currentClassPlan?.TransformPrivate != true ||
            !_plannedPrivateOperationScopes.Add(arrow))
        {
            return;
        }

        PlanPrivateOperationExpression(arrow, expression);
    }

    private void PreparePrivateOperationTempsForClassStaticInitializers(
        ClassFieldPlan plan,
        IReadOnlyList<ClassElementSyntax> members)
    {
        if (!plan.TransformPrivate)
        {
            return;
        }

        var previousPlan = _currentClassPlan;
        var previousReplaceThis = _replaceThisWith;
        _currentClassPlan = plan;
        _replaceThisWith = plan.ConstructorTempName ?? plan.ClassName;
        try
        {
            foreach (var member in members)
            {
                if (member is not PropertyDeclarationSyntax property ||
                    !IsStaticProperty(property) ||
                    (property.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) != 0 ||
                    property.Initializer is null)
                {
                    continue;
                }

                PlanPrivateOperationExpression(ClassStaticPrivateOperationScope, property.Initializer);
            }
        }
        finally
        {
            _currentClassPlan = previousPlan;
            _replaceThisWith = previousReplaceThis;
        }
    }

    private void PlanPrivateOperationStatement(object scopeKey, StatementSyntax statement)
    {
        switch (statement)
        {
            case BlockSyntax block:
                foreach (var child in block.Statements)
                {
                    PlanPrivateOperationStatement(scopeKey, child);
                }

                break;
            case ExpressionStatementSyntax expression:
                PlanDiscardedPrivateOperationExpression(scopeKey, expression.Expression);
                break;
            case ReturnStatementSyntax { Expression: not null } returnStatement:
                PlanPrivateOperationExpression(scopeKey, returnStatement.Expression);
                break;
            case ThrowStatementSyntax throwStatement:
                PlanPrivateOperationExpression(scopeKey, throwStatement.Expression);
                break;
            case VariableStatementSyntax variable:
                foreach (var declaration in variable.DeclarationList.Declarations)
                {
                    if (declaration.Initializer is not null)
                    {
                        PlanPrivateOperationExpression(scopeKey, declaration.Initializer);
                    }
                }

                break;
            case IfStatementSyntax ifStatement:
                PlanPrivateOperationExpression(scopeKey, ifStatement.Condition);
                PlanPrivateOperationStatement(scopeKey, ifStatement.ThenStatement);
                if (ifStatement.ElseStatement is not null)
                {
                    PlanPrivateOperationStatement(scopeKey, ifStatement.ElseStatement);
                }

                break;
            case WhileStatementSyntax whileStatement:
                PlanPrivateOperationExpression(scopeKey, whileStatement.Condition);
                PlanPrivateOperationStatement(scopeKey, whileStatement.Statement);
                break;
            case DoStatementSyntax doStatement:
                PlanPrivateOperationStatement(scopeKey, doStatement.Statement);
                PlanPrivateOperationExpression(scopeKey, doStatement.Condition);
                break;
            case ForStatementSyntax forStatement:
                if (forStatement.InitializerDeclaration is not null)
                {
                    foreach (var declaration in forStatement.InitializerDeclaration.Declarations)
                    {
                        if (declaration.Initializer is not null)
                        {
                            PlanPrivateOperationExpression(scopeKey, declaration.Initializer);
                        }
                    }
                }
                else if (forStatement.InitializerExpression is not null)
                {
                    PlanDiscardedPrivateOperationExpression(scopeKey, forStatement.InitializerExpression);
                }

                if (forStatement.Condition is not null)
                {
                    PlanPrivateOperationExpression(scopeKey, forStatement.Condition);
                }

                if (forStatement.Incrementor is not null)
                {
                    PlanDiscardedPrivateOperationExpression(scopeKey, forStatement.Incrementor);
                }

                PlanPrivateOperationStatement(scopeKey, forStatement.Statement);
                break;
            case ForInStatementSyntax forInStatement:
                PlanPrivateOperationForInOrOfInitializer(
                    scopeKey,
                    forInStatement.InitializerDeclaration,
                    forInStatement.InitializerExpression);
                PlanPrivateOperationExpression(scopeKey, forInStatement.Expression);
                PlanPrivateOperationStatement(scopeKey, forInStatement.Statement);
                break;
            case ForOfStatementSyntax forOfStatement:
                PlanPrivateOperationForInOrOfInitializer(
                    scopeKey,
                    forOfStatement.InitializerDeclaration,
                    forOfStatement.InitializerExpression);
                PlanPrivateOperationExpression(scopeKey, forOfStatement.Expression);
                PlanPrivateOperationStatement(scopeKey, forOfStatement.Statement);
                break;
            case TryStatementSyntax tryStatement:
                PlanPrivateOperationStatement(scopeKey, tryStatement.TryBlock);
                if (tryStatement.CatchClause is not null)
                {
                    PlanPrivateOperationStatement(scopeKey, tryStatement.CatchClause.Block);
                }

                if (tryStatement.FinallyBlock is not null)
                {
                    PlanPrivateOperationStatement(scopeKey, tryStatement.FinallyBlock);
                }

                break;
            case SwitchStatementSyntax switchStatement:
                PlanPrivateOperationExpression(scopeKey, switchStatement.Expression);
                foreach (var clause in switchStatement.Clauses)
                {
                    if (clause is CaseClauseSyntax caseClause)
                    {
                        PlanPrivateOperationExpression(scopeKey, caseClause.Expression);
                    }

                    foreach (var child in clause.Statements)
                    {
                        PlanPrivateOperationStatement(scopeKey, child);
                    }
                }

                break;
            case LabeledStatementSyntax labeled:
                PlanPrivateOperationStatement(scopeKey, labeled.Statement);
                break;
            case WithStatementSyntax withStatement:
                PlanPrivateOperationExpression(scopeKey, withStatement.Expression);
                PlanPrivateOperationStatement(scopeKey, withStatement.Statement);
                break;
            case FunctionDeclarationSyntax or ClassDeclarationSyntax:
                break;
        }
    }

    private void PlanPrivateOperationForInOrOfInitializer(
        object scopeKey,
        VariableDeclarationListSyntax? declarationList,
        ExpressionSyntax? expression)
    {
        if (declarationList is not null)
        {
            foreach (var declaration in declarationList.Declarations)
            {
                if (declaration.Initializer is not null)
                {
                    PlanPrivateOperationExpression(scopeKey, declaration.Initializer);
                }
            }
        }
        else if (expression is not null)
        {
            PlanPrivateOperationExpression(scopeKey, expression);
        }
    }

    private void PlanDiscardedPrivateOperationExpression(object scopeKey, ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        switch (expression)
        {
            case PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken } prefix:
                PlanPrivateOperationUpdate(scopeKey, prefix, prefix.Operand, discarded: true);
                return;
            case PostfixUnaryExpressionSyntax { OperatorToken: SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken } postfix:
                PlanPrivateOperationUpdate(scopeKey, postfix, postfix.Operand, discarded: true);
                return;
            default:
                PlanPrivateOperationExpression(scopeKey, expression);
                return;
        }
    }

    private void PlanPrivateOperationExpression(object scopeKey, ExpressionSyntax expression)
    {
        switch (expression)
        {
            case PrefixUnaryExpressionSyntax prefix:
                if (prefix.OperatorToken is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken)
                {
                    PlanPrivateOperationUpdate(scopeKey, prefix, prefix.Operand, discarded: false);
                }
                else
                {
                    PlanPrivateOperationExpression(scopeKey, prefix.Operand);
                }

                break;
            case PostfixUnaryExpressionSyntax postfix:
                if (postfix.OperatorToken is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken)
                {
                    PlanPrivateOperationUpdate(scopeKey, postfix, postfix.Operand, discarded: false);
                }
                else
                {
                    PlanPrivateOperationExpression(scopeKey, postfix.Operand);
                }

                break;
            case AssignmentExpressionSyntax assignment:
                PlanPrivateOperationAssignment(scopeKey, assignment);
                break;
            case PropertyAccessExpressionSyntax access:
                PlanPrivateOperationExpression(scopeKey, access.Expression);
                break;
            case ElementAccessExpressionSyntax element:
                PlanPrivateOperationExpression(scopeKey, element.Expression);
                PlanPrivateOperationExpression(scopeKey, element.ArgumentExpression);
                break;
            case CallExpressionSyntax call:
                PlanPrivateOperationExpression(scopeKey, call.Expression);
                foreach (var argument in call.Arguments)
                {
                    PlanPrivateOperationExpression(scopeKey, argument);
                }

                break;
            case NewExpressionSyntax newExpression:
                PlanPrivateOperationExpression(scopeKey, newExpression.Expression);
                foreach (var argument in newExpression.Arguments)
                {
                    PlanPrivateOperationExpression(scopeKey, argument);
                }

                break;
            case BinaryExpressionSyntax binary:
                PlanPrivateOperationExpression(scopeKey, binary.Left);
                PlanPrivateOperationExpression(scopeKey, binary.Right);
                break;
            case ConditionalExpressionSyntax conditional:
                PlanPrivateOperationExpression(scopeKey, conditional.Condition);
                PlanPrivateOperationExpression(scopeKey, conditional.WhenTrue);
                PlanPrivateOperationExpression(scopeKey, conditional.WhenFalse);
                break;
            case ParenthesizedExpressionSyntax parenthesized:
                PlanPrivateOperationExpression(scopeKey, parenthesized.Expression);
                break;
            case ArrayLiteralExpressionSyntax array:
                foreach (var element in array.Elements)
                {
                    PlanPrivateOperationExpression(scopeKey, element);
                }

                break;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax assignment:
                            PlanPrivateOperationExpression(scopeKey, assignment.Initializer);
                            break;
                        case ShorthandPropertyAssignmentSyntax { Initializer: not null } shorthand:
                            PlanPrivateOperationExpression(scopeKey, shorthand.Initializer);
                            break;
                        case SpreadAssignmentSyntax spread:
                            PlanPrivateOperationExpression(scopeKey, spread.Expression);
                            break;
                    }
                }

                break;
            case SpreadElementSyntax spread:
                PlanPrivateOperationExpression(scopeKey, spread.Expression);
                break;
            case AsExpressionSyntax asExpression:
                PlanPrivateOperationExpression(scopeKey, asExpression.Expression);
                break;
            case TypeAssertionExpressionSyntax assertion:
                PlanPrivateOperationExpression(scopeKey, assertion.Expression);
                break;
            case NonNullExpressionSyntax nonNull:
                PlanPrivateOperationExpression(scopeKey, nonNull.Expression);
                break;
            case TemplateExpressionSyntax template:
                foreach (var span in template.Spans)
                {
                    PlanPrivateOperationExpression(scopeKey, span.Expression);
                }

                break;
            case TaggedTemplateExpressionSyntax tagged:
                PlanPrivateOperationExpression(scopeKey, tagged.Tag);
                PlanPrivateOperationExpression(scopeKey, tagged.Template);
                break;
            case ArrowFunctionSyntax or FunctionExpressionSyntax or ClassExpressionSyntax:
                break;
        }
    }

    private void PlanPrivateOperationAssignment(object scopeKey, AssignmentExpressionSyntax assignment)
    {
        var left = UnwrapPrivateAssignmentTarget(assignment.Left);
        var operatorText = assignment.OperatorToken.GetText();
        if (operatorText == "=" &&
            left is ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax &&
            _currentClassPlan is { TransformPrivate: true } destructuringPlan)
        {
            var targets = new List<PropertyAccessExpressionSyntax>();
            var plannedExpressions = new List<ExpressionSyntax>();
            CollectPrivateDestructuringReferences(left, destructuringPlan, targets, plannedExpressions);
            if (targets.Count > 0)
            {
                foreach (var plannedExpression in plannedExpressions)
                {
                    PlanPrivateOperationExpression(scopeKey, plannedExpression);
                }

                var targetPlans = new List<PrivateDestructuringTargetPlan>(targets.Count);
                foreach (var target in targets)
                {
                    PlanPrivateOperationExpression(scopeKey, target.Expression);
                    var receiverTempName = AllocatePrivateOperationTemp(scopeKey);
                    var valueParamName = AllocateLegacyTempName(scopeKey);
                    targetPlans.Add(new PrivateDestructuringTargetPlan(
                        target,
                        receiverTempName,
                        valueParamName));
                }

                PlanPrivateOperationExpression(scopeKey, assignment.Right);
                _privateDestructuringPlans[assignment] = new PrivateDestructuringPlan(targetPlans);
                return;
            }
        }

        if (left is PropertyAccessExpressionSyntax access &&
            _currentClassPlan is { TransformPrivate: true } plan &&
            IsPrivateOperationTarget(plan, access))
        {
            PlanPrivateOperationExpression(scopeKey, access.Expression);
            PlanPrivateOperationExpression(scopeKey, assignment.Right);
            if (operatorText != "=" && IsPrivateClassicCompoundOperator(operatorText))
            {
                var receiverTemp = IsPrivateReceiverInlineable(access.Expression)
                    ? null
                    : AllocatePrivateOperationTemp(scopeKey);
                _privateOperationPlans[assignment] = new PrivateOperationPlan(
                    access.Name.Value,
                    receiverTemp,
                    ResultTempName: null,
                    OperationTempName: null,
                    IsPrefix: false,
                    operatorText[..^1]);
            }

            return;
        }

        PlanPrivateOperationExpression(scopeKey, left);
        PlanPrivateOperationExpression(scopeKey, assignment.Right);
    }

    private void PlanPrivateOperationUpdate(
        object scopeKey,
        ExpressionSyntax node,
        ExpressionSyntax operand,
        bool discarded)
    {
        var unwrapped = UnwrapPrivateAssignmentTarget(operand);
        if (unwrapped is not PropertyAccessExpressionSyntax access ||
            _currentClassPlan is not { TransformPrivate: true } plan ||
            !IsPrivateOperationTarget(plan, access))
        {
            PlanPrivateOperationExpression(scopeKey, operand);
            return;
        }

        PlanPrivateOperationExpression(scopeKey, access.Expression);
        var receiverTemp = IsPrivateReceiverInlineable(access.Expression)
            ? null
            : AllocatePrivateOperationTemp(scopeKey);
        var isPrefix = node is PrefixUnaryExpressionSyntax;
        var resultTemp = !isPrefix && !discarded
            ? AllocatePrivateOperationTemp(scopeKey)
            : null;
        var operationTemp = AllocatePrivateOperationTemp(scopeKey);
        var operatorText = isPrefix
            ? ((PrefixUnaryExpressionSyntax)node).OperatorToken.GetText()
            : ((PostfixUnaryExpressionSyntax)node).OperatorToken.GetText();
        _privateOperationPlans[node] = new PrivateOperationPlan(
            access.Name.Value,
            receiverTemp,
            resultTemp,
            operationTemp,
            isPrefix,
            operatorText);
    }

    private static bool IsPrivateOperationTarget(ClassFieldPlan plan, PropertyAccessExpressionSyntax access)
    {
        if (!IsPrivateName(access.Name))
        {
            return false;
        }

        if (plan.PrivateFields.ContainsKey(access.Name.Value))
        {
            return true;
        }

        return plan.PrivateAccesses.TryGetValue(access.Name.Value, out var accessInfo) &&
               !accessInfo.IsMethod &&
               accessInfo.GetterName is not null &&
               accessInfo.SetterName is not null;
    }

    private static void CollectPrivateDestructuringReferences(
        ExpressionSyntax target,
        ClassFieldPlan plan,
        List<PropertyAccessExpressionSyntax>? targets,
        List<ExpressionSyntax>? expressions)
    {
        target = UnwrapPrivateAssignmentTarget(target);

        if (target is PropertyAccessExpressionSyntax access)
        {
            if (IsPrivateOperationTarget(plan, access))
            {
                targets?.Add(access);
            }
            else
            {
                expressions?.Add(access.Expression);
            }

            return;
        }

        if (target is AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } defaultAssignment)
        {
            CollectPrivateDestructuringReferences(defaultAssignment.Left, plan, targets, expressions);
            expressions?.Add(defaultAssignment.Right);
            return;
        }

        if (target is BinaryExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } defaultBinary)
        {
            CollectPrivateDestructuringReferences(defaultBinary.Left, plan, targets, expressions);
            expressions?.Add(defaultBinary.Right);
            return;
        }

        switch (target)
        {
            case ArrayLiteralExpressionSyntax array:
                foreach (var element in array.Elements)
                {
                    if (element is OmittedExpressionSyntax)
                    {
                        continue;
                    }

                    CollectPrivateDestructuringReferences(
                        element is SpreadElementSyntax spread ? spread.Expression : element,
                        plan,
                        targets,
                        expressions);
                }

                break;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax assignment:
                            CollectPrivateDestructuringReferences(
                                assignment.Initializer,
                                plan,
                                targets,
                                expressions);
                            break;
                        case ShorthandPropertyAssignmentSyntax { Initializer: not null } shorthand:
                            CollectPrivateDestructuringReferences(
                                shorthand.Initializer,
                                plan,
                                targets,
                                expressions);
                            break;
                        case SpreadAssignmentSyntax spread:
                            CollectPrivateDestructuringReferences(
                                spread.Expression,
                                plan,
                                targets,
                                expressions);
                            break;
                    }
                }

                break;
            default:
                expressions?.Add(target);
                break;
        }
    }

    private static bool IsPrivateClassicCompoundOperator(string operatorText) => operatorText is
        "+=" or "-=" or "*=" or "/=" or "%=" or "**=" or "<<=" or ">>=" or ">>>=" or "&=" or "|=" or "^=";

    // Mirrors transformers.IsSimpleInlineableExpression in the pinned oracle:
    // identifiers are excluded so they can be cached in a receiver temp.
    private bool IsPrivateReceiverInlineable(ExpressionSyntax receiver) =>
        receiver is not IdentifierExpressionSyntax &&
        !(receiver is ThisExpressionSyntax && _replaceThisWith is not null) &&
        IsSimpleCopiableExpression(receiver);

    private string AllocatePrivateOperationTemp(object scopeKey)
    {
        if (ReferenceEquals(scopeKey, ClassStaticPrivateOperationScope))
        {
            if (_privateOperationHoistedTempSink is { } sink)
            {
                var hoistedName = AllocateHoistedPrivateTempName(sink);
                sink.Add(hoistedName);
                return hoistedName;
            }

            var regularHoistedName = AllocateTempName();
            _hoistedTempDeclarations.Add(regularHoistedName);
            return regularHoistedName;
        }

        var name = AllocateLegacyTempName(scopeKey);
        if (!_scopedPrivateTempDeclarations.TryGetValue(scopeKey, out var names))
        {
            names = [];
            _scopedPrivateTempDeclarations[scopeKey] = names;
        }

        names.Add(name);
        return name;
    }

    private string AllocateHoistedPrivateTempName(List<string> sink)
    {
        while (true)
        {
            var index = _nextTempIndex++;
            if (IsReservedTempSlot(index))
            {
                continue;
            }

            var name = FormatTempVariableName(index);
            if (sink.Contains(name, StringComparer.Ordinal) ||
                _reservedIdentifiersStorage?.Contains(name) == true)
            {
                continue;
            }

            return name;
        }
    }

    private void EmitPrivateOperationTempDeclarationsForScope(object scopeKey, bool singleLine)
    {
        if (_scopedPrivateTempDeclarationsStorage is not null &&
            _scopedPrivateTempDeclarationsStorage.TryGetValue(scopeKey, out var names) &&
            names.Count > 0)
        {
            WriteTempDeclarationGroupInline(names, singleLine);
        }
    }

    private IReadOnlyList<string>? GetPrivateOperationTempDeclarationsForScope(object scopeKey) =>
        _scopedPrivateTempDeclarationsStorage is not null &&
        _scopedPrivateTempDeclarationsStorage.TryGetValue(scopeKey, out var names)
            ? names
            : null;

    private bool HasPrivateOperationTemps(object scopeKey) =>
        _scopedPrivateTempDeclarationsStorage is not null &&
        _scopedPrivateTempDeclarationsStorage.TryGetValue(scopeKey, out var names) &&
        names.Count > 0;

    private bool TryWritePrivateOperationUpdate(
        ExpressionSyntax node,
        bool parenthesizeResult = true)
    {
        if (_currentClassPlan?.TransformPrivate != true ||
            _privateOperationPlansStorage is null ||
            !_privateOperationPlansStorage.TryGetValue(node, out var plan) ||
            plan.OperationTempName is null)
        {
            return false;
        }

        var access = FindPrivateOperationAccess(node, plan);
        if (access is null)
        {
            return false;
        }

        var hasResult = plan.ResultTempName is not null;
        var wrapResult = hasResult && parenthesizeResult;
        if (wrapResult)
        {
            _writer.Write('(');
        }

        WritePrivateOperationSetCall(access, plan, () =>
        {
            _writer.Write('(');
            _writer.Write(plan.OperationTempName);
            _writer.Write(" = ");
            WritePrivateOperationGet(access, plan.ReceiverTempName);
            _writer.Write(", ");
            if (plan.ResultTempName is not null)
            {
                _writer.Write(plan.ResultTempName);
                _writer.Write(" = ");
            }

            if (plan.IsPrefix)
            {
                _writer.Write(plan.Operator);
            }

            _writer.Write(plan.OperationTempName);
            if (!plan.IsPrefix)
            {
                _writer.Write(plan.Operator);
                _writer.Write(", ");
                _writer.Write(plan.OperationTempName);
            }

            _writer.Write(')');
        });

        if (hasResult)
        {
            _writer.Write(", ");
            _writer.Write(plan.ResultTempName!);
            if (wrapResult)
            {
                _writer.Write(')');
            }
        }

        return true;
    }

    private bool TryWritePrivateOperationCompoundAssignment(AssignmentExpressionSyntax assignment)
    {
        if (_currentClassPlan?.TransformPrivate != true ||
            _privateOperationPlansStorage is null ||
            !_privateOperationPlansStorage.TryGetValue(assignment, out var plan) ||
            assignment.Right is null)
        {
            return false;
        }

        var access = UnwrapPrivateAssignmentTarget(assignment.Left) as PropertyAccessExpressionSyntax;

        if (access is null)
        {
            return false;
        }

        WritePrivateOperationSetCall(access, plan, () =>
        {
            if (plan.Operator == "**" && !IsTargetAtLeast(2016))
            {
                _writer.Write("Math.pow(");
                WritePrivateOperationGet(access, plan.ReceiverTempName);
                _writer.Write(", ");
                WriteExpression(assignment.Right);
                _writer.Write(')');
                return;
            }

            WritePrivateOperationGet(access, plan.ReceiverTempName);
            _writer.Write(' ');
            _writer.Write(plan.Operator);
            _writer.Write(' ');
            WriteExpression(assignment.Right);
        });
        return true;
    }

    private PropertyAccessExpressionSyntax? FindPrivateOperationAccess(
        ExpressionSyntax node,
        PrivateOperationPlan plan)
    {
        var operand = node switch
        {
            PrefixUnaryExpressionSyntax prefix => prefix.Operand,
            PostfixUnaryExpressionSyntax postfix => postfix.Operand,
            _ => null,
        };
        if (operand is null)
        {
            return null;
        }

        operand = UnwrapPrivateAssignmentTarget(operand);
        return operand is PropertyAccessExpressionSyntax access &&
               IsPrivateName(access.Name) &&
               access.Name.Value == plan.PrivateName
            ? access
            : null;
    }

    private static ExpressionSyntax UnwrapPrivateAssignmentTarget(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    expression = parenthesized.Expression;
                    continue;
                case NonNullExpressionSyntax nonNull:
                    expression = nonNull.Expression;
                    continue;
                case AsExpressionSyntax asAssertion:
                    expression = asAssertion.Expression;
                    continue;
                case TypeAssertionExpressionSyntax typeAssertion:
                    expression = typeAssertion.Expression;
                    continue;
                default:
                    return expression;
            }
        }
    }

    private void WritePrivateOperationGet(PropertyAccessExpressionSyntax access, string? receiverTempName)
    {
        WriteHelperReference(EmitHelperKind.ClassPrivateFieldGet);
        _writer.Write('(');
        WritePrivateOperationReceiver(access, receiverTempName);
        _writer.Write(", ");

        if (_currentClassPlan!.PrivateFields.TryGetValue(access.Name.Value, out var field))
        {
            if (field.IsStatic)
            {
                WritePrivateStaticState();
                _writer.Write(", \"f\", ");
                _writer.Write(field.VariableName);
            }
            else
            {
                _writer.Write(field.VariableName);
                _writer.Write(", \"f\"");
            }
        }
        else
        {
            var info = _currentClassPlan.PrivateAccesses[access.Name.Value];
            WritePrivateAccessState(info);
            _writer.Write(", \"a\", ");
            _writer.Write(info.GetterName!);
        }

        _writer.Write(')');
    }

    private void WritePrivateOperationSetCall(
        PropertyAccessExpressionSyntax access,
        PrivateOperationPlan plan,
        Action writeValue)
    {
        WriteHelperReference(EmitHelperKind.ClassPrivateFieldSet);
        _writer.Write('(');
        if (plan.ReceiverTempName is not null)
        {
            _writer.Write(plan.ReceiverTempName);
            _writer.Write(" = ");
        }

        WriteExpression(access.Expression);
        _writer.Write(", ");

        if (_currentClassPlan!.PrivateFields.TryGetValue(access.Name.Value, out var field))
        {
            if (field.IsStatic)
            {
                WritePrivateStaticState();
                _writer.Write(", ");
                writeValue();
                _writer.Write(", \"f\", ");
                _writer.Write(field.VariableName);
            }
            else
            {
                _writer.Write(field.VariableName);
                _writer.Write(", ");
                writeValue();
                _writer.Write(", \"f\"");
            }
        }
        else
        {
            var info = _currentClassPlan.PrivateAccesses[access.Name.Value];
            WritePrivateAccessState(info);
            _writer.Write(", ");
            writeValue();
            _writer.Write(", \"a\", ");
            _writer.Write(info.SetterName!);
        }

        _writer.Write(')');
    }

    private void WritePrivateOperationReceiver(PropertyAccessExpressionSyntax access, string? receiverTempName)
    {
        if (receiverTempName is not null)
        {
            _writer.Write(receiverTempName);
        }
        else
        {
            WriteExpression(access.Expression);
        }
    }

    private void WritePrivateStaticState()
    {
        _writer.Write(_currentClassPlan!.ConstructorTempName ?? _currentClassPlan.ClassName ?? "void 0");
    }
}
