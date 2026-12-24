using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private abstract record ObjectRestAssignmentTarget;

    private sealed record ObjectRestAssignmentExpressionTarget(ExpressionSyntax Expression) : ObjectRestAssignmentTarget;

    private sealed record ObjectRestAssignmentIdentifierTarget(IdentifierNameSyntax Identifier) : ObjectRestAssignmentTarget;

    private sealed record ObjectRestAssignmentObjectGroup(
        ObjectLiteralExpressionSyntax Pattern,
        IReadOnlyList<ObjectLiteralElementSyntax> Properties) : ObjectRestAssignmentTarget;

    private abstract record ObjectRestAssignmentArrayGroupItem;

    private sealed record ObjectRestAssignmentOriginalArrayItem(ExpressionSyntax Element) : ObjectRestAssignmentArrayGroupItem;

    private sealed record ObjectRestAssignmentGeneratedArrayItem(string Name) : ObjectRestAssignmentArrayGroupItem;

    private sealed record ObjectRestAssignmentArrayGroup(
        ArrayLiteralExpressionSyntax Pattern,
        IReadOnlyList<ObjectRestAssignmentArrayGroupItem> Items) : ObjectRestAssignmentTarget;

    private abstract record ObjectRestAssignmentStep;

    private sealed record ObjectRestAssignmentTempStep(string Name, ObjectRestValue Value) : ObjectRestAssignmentStep;

    private sealed record ObjectRestAssignmentTargetStep(
        ObjectRestAssignmentTarget Target,
        ObjectRestValue Value) : ObjectRestAssignmentStep;

    private sealed record ObjectRestAssignmentResultStep(ObjectRestValue Value) : ObjectRestAssignmentStep;

    private sealed record ObjectRestAssignmentPlan(IReadOnlyList<ObjectRestAssignmentStep> Steps);

    private Dictionary<AssignmentExpressionSyntax, ObjectRestAssignmentPlan>? _objectRestAssignmentPlansStorage;
    private Dictionary<VariableDeclarationSyntax, IReadOnlyList<ObjectRestBindingDeclaration>>? _objectRestExportedVariablePlansStorage;
    private bool _objectRestExportedVariablesPlanned;
    private HashSet<BlockSyntax>? _objectRestAssignmentPlannedBlocksStorage;
    private Dictionary<BlockSyntax, List<string>>? _objectRestHoistedTempsByBlockStorage;
    private HashSet<ArrowFunctionSyntax>? _objectRestAssignmentPlannedArrowsStorage;
    private Dictionary<ArrowFunctionSyntax, List<string>>? _objectRestHoistedTempsByArrowStorage;
    private List<string>? _objectRestFileHoistedTempNamesStorage;
    private Dictionary<AssignmentExpressionSyntax, ObjectRestAssignmentPlan> _objectRestAssignmentPlans => _objectRestAssignmentPlansStorage ??= [];
    private Dictionary<VariableDeclarationSyntax, IReadOnlyList<ObjectRestBindingDeclaration>> _objectRestExportedVariablePlans => _objectRestExportedVariablePlansStorage ??= [];
    private HashSet<BlockSyntax> _objectRestAssignmentPlannedBlocks => _objectRestAssignmentPlannedBlocksStorage ??= [];
    private Dictionary<BlockSyntax, List<string>> _objectRestHoistedTempsByBlock => _objectRestHoistedTempsByBlockStorage ??= [];
    private HashSet<ArrowFunctionSyntax> _objectRestAssignmentPlannedArrows => _objectRestAssignmentPlannedArrowsStorage ??= [];
    private Dictionary<ArrowFunctionSyntax, List<string>> _objectRestHoistedTempsByArrow => _objectRestHoistedTempsByArrowStorage ??= [];
    private List<string> _objectRestFileHoistedTempNames => _objectRestFileHoistedTempNamesStorage ??= [];
    private bool _objectRestFileAssignmentsPlanned;

    private sealed class ObjectRestAssignmentFlattener(
        JavaScriptEmitter emitter,
        ObjectRestTempScope scope,
        List<string> hoistedTempNames)
    {
        private readonly JavaScriptEmitter _emitter = emitter;
        private readonly ObjectRestTempScope _scope = scope;
        private readonly List<string> _hoistedTempNames = hoistedTempNames;
        private readonly List<ObjectRestAssignmentStep> _steps = [];

        public ObjectRestAssignmentPlan Flatten(AssignmentExpressionSyntax assignment, bool needsValue)
        {
            var left = assignment.Left;
            ObjectRestValue value = new ObjectRestSourceValue(assignment.Right);
            if ((assignment.Right is IdentifierExpressionSyntax identifier &&
                 (AssignmentPatternAssignsToName(left, identifier.Value) ||
                  AssignmentPatternContainsNonLiteralComputedName(left))) ||
                needsValue)
            {
                value = EnsureIdentifier(
                    value,
                    reuseIdentifierExpressions: !(assignment.Right is IdentifierExpressionSyntax rightIdentifier &&
                        (AssignmentPatternAssignsToName(left, rightIdentifier.Value) ||
                         AssignmentPatternContainsNonLiteralComputedName(left))));
            }

            FlattenTarget(left, value);
            if (needsValue)
            {
                _steps.Add(new ObjectRestAssignmentResultStep(value));
            }

            return new ObjectRestAssignmentPlan(_steps.ToArray());
        }

        private void FlattenTarget(ExpressionSyntax target, ObjectRestValue value)
        {
            switch (target)
            {
                case ObjectLiteralExpressionSyntax objectPattern:
                    FlattenObjectPattern(objectPattern, value);
                    break;
                case ArrayLiteralExpressionSyntax arrayPattern:
                    FlattenArrayPattern(arrayPattern, value);
                    break;
                case IdentifierNameSyntax identifier:
                    _steps.Add(new ObjectRestAssignmentTargetStep(
                        new ObjectRestAssignmentIdentifierTarget(identifier), value));
                    break;
                default:
                    _steps.Add(new ObjectRestAssignmentTargetStep(
                        new ObjectRestAssignmentExpressionTarget(target), value));
                    break;
            }
        }

        private void FlattenAssignmentElement(
            ExpressionSyntax target,
            ExpressionSyntax? fallback,
            ObjectRestValue? value,
            bool skipInitializer)
        {
            if (!skipInitializer && fallback is not null)
            {
                if (value is not null)
                {
                    value = CreateDefaultValueCheck(
                        value,
                        fallback,
                        target is ObjectLiteralExpressionSyntax or ArrayLiteralExpressionSyntax ||
                        target is AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken });
                }
                else
                {
                    value = new ObjectRestSourceValue(fallback);
                }
            }
            else if (value is null)
            {
                value = ObjectRestUndefinedValue.Instance;
            }

            if (target is AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } nestedDefault)
            {
                FlattenAssignmentElement(nestedDefault.Left, nestedDefault.Right, value, skipInitializer: false);
                return;
            }

            FlattenTarget(target, value);
        }

        private void FlattenObjectPattern(ObjectLiteralExpressionSyntax pattern, ObjectRestValue value)
        {
            var properties = pattern.Properties;
            var count = properties.Count;
            if (count != 1)
            {
                value = EnsureIdentifier(value, reuseIdentifierExpressions: count != 0);
            }

            var pendingProperties = new List<ObjectLiteralElementSyntax>();
            var computedKeys = new List<ObjectRestKey>();
            for (var index = 0; index < count; index++)
            {
                var property = properties[index];
                if (property is not SpreadAssignmentSyntax)
                {
                    var propertyName = GetAssignmentPropertyName(property);
                    var target = GetAssignmentTarget(property);
                    var fallback = GetAssignmentFallback(property);
                    var isDynamicComputed = propertyName is ComputedPropertyNameSyntax computed &&
                        !TryGetStaticLiteralKey(computed.Expression, out _);
                    var containsNestedRest = TargetContainsObjectRest(target);
                    if (!containsNestedRest && !isDynamicComputed)
                    {
                        pendingProperties.Add(property);
                        continue;
                    }

                    FlushObjectGroup(pattern, pendingProperties, value);
                    var propertyValue = CreatePropertyAccess(value, propertyName, computedKeys);
                    FlattenAssignmentElement(target, fallback, propertyValue, skipInitializer: false);
                    continue;
                }

                if (index != count - 1)
                {
                    FlushObjectGroup(pattern, pendingProperties, value);
                    _steps.Add(new ObjectRestAssignmentTargetStep(
                        new ObjectRestAssignmentExpressionTarget(pattern), value));
                    return;
                }

                FlushObjectGroup(pattern, pendingProperties, value);
                var keys = CreateRestKeys(properties, count - 1, computedKeys);
                var helper = new ObjectRestHelperValue(value, keys);
                FlattenTarget(((SpreadAssignmentSyntax)property).Expression, helper);
            }

            FlushObjectGroup(pattern, pendingProperties, value);
        }

        private void FlushObjectGroup(
            ObjectLiteralExpressionSyntax pattern,
            List<ObjectLiteralElementSyntax> pendingProperties,
            ObjectRestValue value)
        {
            if (pendingProperties.Count == 0)
            {
                return;
            }

            _steps.Add(new ObjectRestAssignmentTargetStep(
                new ObjectRestAssignmentObjectGroup(pattern, pendingProperties.ToArray()),
                value));
            pendingProperties.Clear();
        }

        private ObjectRestValue CreatePropertyAccess(
            ObjectRestValue value,
            NameSyntax propertyName,
            List<ObjectRestKey> computedKeys)
        {
            if (propertyName is ComputedPropertyNameSyntax computed)
            {
                if (TryGetStaticLiteralKey(computed.Expression, out _))
                {
                    return new ObjectRestElementValue(value, new ObjectRestSourceValue(computed.Expression));
                }

                var keyValue = EnsureIdentifier(new ObjectRestSourceValue(computed.Expression), reuseIdentifierExpressions: false);
                var keyName = ((ObjectRestNameValue)keyValue).Name;
                computedKeys.Add(new ObjectRestComputedKey(keyName));
                return new ObjectRestElementValue(value, new ObjectRestNameValue(keyName));
            }

            if (propertyName is LiteralNameSyntax literalName)
            {
                return new ObjectRestElementValue(value, new ObjectRestRawValue(GetLiteralNameIndexText(literalName)));
            }

            return new ObjectRestMemberValue(value, propertyName.Value);
        }

        private IReadOnlyList<ObjectRestKey> CreateRestKeys(
            IReadOnlyList<ObjectLiteralElementSyntax> properties,
            int restIndex,
            List<ObjectRestKey> computedKeys)
        {
            var keys = new List<ObjectRestKey>(restIndex);
            var computedOffset = 0;
            for (var index = 0; index < restIndex; index++)
            {
                var propertyName = GetAssignmentPropertyName(properties[index]);
                if (propertyName is ComputedPropertyNameSyntax computed)
                {
                    if (TryGetStaticLiteralKey(computed.Expression, out var staticKey))
                    {
                        keys.Add(computed.Expression is LiteralExpressionSyntax { Kind: SyntaxKind.NoSubstitutionTemplateLiteral }
                            ? new ObjectRestRawStaticKey(computed.Expression.Source.ToString(computed.Expression.Span))
                            : new ObjectRestStaticKey(staticKey));
                    }
                    else
                    {
                        keys.Add(computedKeys[computedOffset++]);
                    }
                }
                else
                {
                    keys.Add(new ObjectRestStaticKey(GetStaticPropertyKeyText(propertyName)));
                }
            }

            return keys;
        }

        private void FlattenArrayPattern(ArrayLiteralExpressionSyntax pattern, ObjectRestValue value)
        {
            var elements = pattern.Elements;
            if (!elements.Any(ElementTargetContainsObjectRest))
            {
                _steps.Add(new ObjectRestAssignmentTargetStep(
                    new ObjectRestAssignmentExpressionTarget(pattern), value));
                return;
            }

            var allOmitted = elements.All(static element => element is OmittedExpressionSyntax);
            if (elements.Count == 0)
            {
                value = EnsureIdentifier(value, reuseIdentifierExpressions: false);
            }
            else if (allOmitted)
            {
                value = EnsureIdentifier(value, reuseIdentifierExpressions: true);
            }

            var items = new List<ObjectRestAssignmentArrayGroupItem>(elements.Count);
            var deferred = new List<(ExpressionSyntax Target, ExpressionSyntax? Fallback, string TempName)>();
            var hasTransformedPrior = false;
            foreach (var element in elements)
            {
                GetAssignmentArrayElement(element, out var target, out var fallback);
                var containsObjectRest = target is not null && TargetContainsObjectRest(target);
                var mustSplit = containsObjectRest ||
                    (hasTransformedPrior && !IsSimpleAssignmentArrayElement(element));
                if (mustSplit && element is not SpreadElementSyntax && target is not null)
                {
                    hasTransformedPrior = true;
                    var temp = AllocateHoistedArrayTarget();
                    items.Add(new ObjectRestAssignmentGeneratedArrayItem(temp));
                    deferred.Add((target, fallback, temp));
                }
                else
                {
                    items.Add(new ObjectRestAssignmentOriginalArrayItem(element));
                }
            }

            _steps.Add(new ObjectRestAssignmentTargetStep(
                new ObjectRestAssignmentArrayGroup(pattern, items), value));

            foreach (var (target, fallback, tempName) in deferred)
            {
                FlattenAssignmentElement(target, fallback, new ObjectRestNameValue(tempName), skipInitializer: false);
            }
        }

        private string AllocateHoistedArrayTarget()
        {
            var temp = _emitter.AllocateObjectRestTempName(_scope);
            _hoistedTempNames.Add(temp);
            return temp;
        }

        private ObjectRestValue EnsureIdentifier(ObjectRestValue value, bool reuseIdentifierExpressions)
        {
            if (reuseIdentifierExpressions && IsReusableRestIdentifier(value))
            {
                return value;
            }

            var temp = _emitter.AllocateObjectRestTempName(_scope);
            _hoistedTempNames.Add(temp);
            _steps.Add(new ObjectRestAssignmentTempStep(temp, value));
            return new ObjectRestNameValue(temp);
        }

        private ObjectRestValue CreateDefaultValueCheck(
            ObjectRestValue value,
            ExpressionSyntax fallback,
            bool targetIsPattern)
        {
            value = EnsureIdentifier(value, reuseIdentifierExpressions: true);
            ObjectRestValue result = new ObjectRestDefaultValue(value, fallback);
            if (targetIsPattern && !IsSimpleCopiableExpression(fallback))
            {
                result = EnsureIdentifier(result, reuseIdentifierExpressions: false);
            }

            return result;
        }
    }

    private sealed class ObjectRestAssignmentPlanner(
        JavaScriptEmitter emitter,
        ObjectRestTempScope scope,
        List<string> hoistedTempNames)
    {
        private readonly JavaScriptEmitter _emitter = emitter;
        private readonly ObjectRestTempScope _scope = scope;
        private readonly List<string> _hoistedTempNames = hoistedTempNames;

        public void PlanStatements(IReadOnlyList<StatementSyntax> statements)
        {
            foreach (var statement in statements)
            {
                PlanStatement(statement);
            }
        }

        public void PlanExpression(ExpressionSyntax? expression, bool needsValue)
        {
            if (expression is null)
            {
                return;
            }

            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    PlanExpression(parenthesized.Expression, needsValue);
                    break;
                case AssignmentExpressionSyntax assignment:
                    if (IsObjectRestDestructuringAssignment(assignment))
                    {
                        if (!_emitter._objectRestAssignmentPlans.ContainsKey(assignment))
                        {
                            var flattener = new ObjectRestAssignmentFlattener(
                                _emitter,
                                _scope,
                                _hoistedTempNames);
                            _emitter._objectRestAssignmentPlans[assignment] = flattener.Flatten(assignment, needsValue);
                        }

                        PlanExpression(assignment.Right, needsValue: true);
                    }
                    else
                    {
                        PlanExpression(assignment.Right, needsValue: true);
                    }

                    break;
                case BinaryExpressionSyntax { OperatorToken: SyntaxKind.CommaToken } comma:
                    PlanExpression(comma.Left, needsValue: false);
                    PlanExpression(comma.Right, needsValue);
                    break;
                case BinaryExpressionSyntax binary:
                    PlanExpression(binary.Left, needsValue: true);
                    PlanExpression(binary.Right, needsValue: true);
                    break;
                case ConditionalExpressionSyntax conditional:
                    PlanExpression(conditional.Condition, needsValue: true);
                    PlanExpression(conditional.WhenTrue, needsValue: true);
                    PlanExpression(conditional.WhenFalse, needsValue: true);
                    break;
                case ObjectLiteralExpressionSyntax objectLiteral:
                    foreach (var property in objectLiteral.Properties)
                    {
                        switch (property)
                        {
                            case PropertyAssignmentSyntax assignmentProperty:
                                PlanExpression(assignmentProperty.Initializer, needsValue: true);
                                break;
                            case ShorthandPropertyAssignmentSyntax shorthand:
                                PlanExpression(shorthand.Initializer, needsValue: true);
                                break;
                            case SpreadAssignmentSyntax spread:
                                PlanExpression(spread.Expression, needsValue: true);
                                break;
                        }
                    }

                    break;
                case ArrayLiteralExpressionSyntax arrayLiteral:
                    foreach (var element in arrayLiteral.Elements)
                    {
                        PlanExpression(element, needsValue: true);
                    }

                    break;
                case PrefixUnaryExpressionSyntax prefix:
                    PlanExpression(prefix.Operand, needsValue: true);
                    break;
                case PostfixUnaryExpressionSyntax postfix:
                    PlanExpression(postfix.Operand, needsValue: true);
                    break;
                case PropertyAccessExpressionSyntax access:
                    PlanExpression(access.Expression, needsValue: true);
                    break;
                case ElementAccessExpressionSyntax elementAccess:
                    PlanExpression(elementAccess.Expression, needsValue: true);
                    PlanExpression(elementAccess.ArgumentExpression, needsValue: true);
                    break;
                case CallExpressionSyntax call:
                    PlanExpression(call.Expression, needsValue: true);
                    foreach (var argument in call.Arguments)
                    {
                        PlanExpression(argument, needsValue: true);
                    }

                    break;
                case NewExpressionSyntax newExpression:
                    PlanExpression(newExpression.Expression, needsValue: true);
                    foreach (var argument in newExpression.Arguments)
                    {
                        PlanExpression(argument, needsValue: true);
                    }

                    break;
                case SpreadElementSyntax spreadElement:
                    PlanExpression(spreadElement.Expression, needsValue: true);
                    break;
                case AsExpressionSyntax asExpression:
                    PlanExpression(asExpression.Expression, needsValue);
                    break;
                case TypeAssertionExpressionSyntax typeAssertion:
                    PlanExpression(typeAssertion.Expression, needsValue);
                    break;
                case NonNullExpressionSyntax nonNull:
                    PlanExpression(nonNull.Expression, needsValue);
                    break;
                case InstantiationExpressionSyntax instantiation:
                    PlanExpression(instantiation.Expression, needsValue: true);
                    break;
                case TemplateExpressionSyntax template:
                    foreach (var span in template.Spans)
                    {
                        PlanExpression(span.Expression, needsValue: true);
                    }

                    break;
                case TaggedTemplateExpressionSyntax tagged:
                    PlanExpression(tagged.Tag, needsValue: true);
                    PlanExpression(tagged.Template, needsValue: true);
                    break;
                case YieldExpressionSyntax yieldExpression:
                    PlanExpression(yieldExpression.Expression, needsValue: true);
                    break;
                case JsxElementSyntax jsxElement:
                    PlanExpression(jsxElement.OpeningElement.TagName, needsValue: true);
                    PlanJsxAttributes(jsxElement.OpeningElement.Attributes);
                    foreach (var child in jsxElement.Children)
                    {
                        PlanExpression(child, needsValue: true);
                    }

                    break;
                case JsxSelfClosingElementSyntax jsxSelfClosing:
                    PlanExpression(jsxSelfClosing.TagName, needsValue: true);
                    PlanJsxAttributes(jsxSelfClosing.Attributes);
                    break;
                case JsxFragmentSyntax jsxFragment:
                    foreach (var child in jsxFragment.Children)
                    {
                        PlanExpression(child, needsValue: true);
                    }

                    break;
                case JsxExpressionSyntax jsxExpression:
                    PlanExpression(jsxExpression.Expression, needsValue: true);
                    break;
            }
        }

        private void PlanJsxAttributes(JsxAttributesSyntax attributes)
        {
            foreach (var property in attributes.Properties)
            {
                switch (property)
                {
                    case JsxAttributeSyntax attribute:
                        PlanExpression(attribute.Initializer, needsValue: true);
                        break;
                    case JsxSpreadAttributeSyntax spread:
                        PlanExpression(spread.Expression, needsValue: true);
                        break;
                }
            }
        }

        private void PlanStatement(StatementSyntax statement)
        {
            switch (statement)
            {
                case BlockSyntax block:
                    PlanStatements(block.Statements);
                    break;
                case VariableStatementSyntax variable:
                    if ((variable.Modifiers & SyntaxModifiers.Declare) == 0)
                    {
                        foreach (var declaration in variable.DeclarationList.Declarations)
                        {
                            PlanExpression(declaration.Initializer, needsValue: true);
                        }
                    }

                    break;
                case ExpressionStatementSyntax expression:
                    PlanExpression(expression.Expression, needsValue: false);
                    break;
                case ReturnStatementSyntax returnStatement:
                    PlanExpression(returnStatement.Expression, needsValue: true);
                    break;
                case ThrowStatementSyntax throwStatement:
                    PlanExpression(throwStatement.Expression, needsValue: true);
                    break;
                case IfStatementSyntax ifStatement:
                    PlanExpression(ifStatement.Condition, needsValue: true);
                    PlanStatement(ifStatement.ThenStatement);
                    if (ifStatement.ElseStatement is not null)
                    {
                        PlanStatement(ifStatement.ElseStatement);
                    }

                    break;
                case WhileStatementSyntax whileStatement:
                    PlanExpression(whileStatement.Condition, needsValue: true);
                    PlanStatement(whileStatement.Statement);
                    break;
                case DoStatementSyntax doStatement:
                    PlanStatement(doStatement.Statement);
                    PlanExpression(doStatement.Condition, needsValue: true);
                    break;
                case ForStatementSyntax forStatement:
                    if (forStatement.InitializerDeclaration is { } forInitializer)
                    {
                        foreach (var declaration in forInitializer.Declarations)
                        {
                            PlanExpression(declaration.Initializer, needsValue: true);
                        }
                    }

                    PlanExpression(forStatement.InitializerExpression, needsValue: false);
                    PlanExpression(forStatement.Condition, needsValue: true);
                    PlanExpression(forStatement.Incrementor, needsValue: false);
                    PlanStatement(forStatement.Statement);
                    break;
                case ForInStatementSyntax forIn:
                    PlanExpression(forIn.InitializerExpression, needsValue: false);
                    PlanExpression(forIn.Expression, needsValue: true);
                    PlanStatement(forIn.Statement);
                    break;
                case ForOfStatementSyntax forOf:
                    PlanExpression(forOf.InitializerExpression, needsValue: false);
                    PlanExpression(forOf.Expression, needsValue: true);
                    PlanStatement(forOf.Statement);
                    break;
                case SwitchStatementSyntax switchStatement:
                    PlanExpression(switchStatement.Expression, needsValue: true);
                    foreach (var clause in switchStatement.Clauses)
                    {
                        if (clause is CaseClauseSyntax caseClause)
                        {
                            PlanExpression(caseClause.Expression, needsValue: true);
                        }

                        PlanStatements(clause.Statements);
                    }

                    break;
                case TryStatementSyntax tryStatement:
                    PlanStatement(tryStatement.TryBlock);
                    if (tryStatement.CatchClause is { } catchClause)
                    {
                        PlanStatement(catchClause.Block);
                    }

                    if (tryStatement.FinallyBlock is not null)
                    {
                        PlanStatement(tryStatement.FinallyBlock);
                    }

                    break;
                case LabeledStatementSyntax labeled:
                    PlanStatement(labeled.Statement);
                    break;
                case WithStatementSyntax withStatement:
                    PlanExpression(withStatement.Expression, needsValue: true);
                    PlanStatement(withStatement.Statement);
                    break;
                case ExportAssignmentSyntax exportAssignment:
                    PlanExpression(exportAssignment.Expression, needsValue: true);
                    break;
                case ModuleDeclarationSyntax { ModuleBlock: { } moduleBlock }:
                    PlanStatements(moduleBlock.Statements);
                    break;
            }
        }
    }

    private static bool IsObjectRestDestructuringAssignment(AssignmentExpressionSyntax assignment) =>
        assignment.OperatorToken == SyntaxKind.EqualsToken &&
        assignment.Left is ObjectLiteralExpressionSyntax or ArrayLiteralExpressionSyntax &&
        AssignmentPatternContainsObjectRest(assignment.Left);

    private static NameSyntax GetAssignmentPropertyName(ObjectLiteralElementSyntax property) => property switch
    {
        PropertyAssignmentSyntax assignment => assignment.Name,
        ShorthandPropertyAssignmentSyntax shorthand => shorthand.Name,
        _ => throw new InvalidOperationException("Property does not have a destructuring key."),
    };

    private static ExpressionSyntax GetAssignmentTarget(ObjectLiteralElementSyntax property) => property switch
    {
        PropertyAssignmentSyntax { Initializer: AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignment } => assignment.Left,
        PropertyAssignmentSyntax assignment => assignment.Initializer,
        ShorthandPropertyAssignmentSyntax shorthand => shorthand.Name,
        _ => throw new InvalidOperationException("Property does not have a destructuring target."),
    };

    private static ExpressionSyntax? GetAssignmentFallback(ObjectLiteralElementSyntax property) => property switch
    {
        PropertyAssignmentSyntax { Initializer: AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignment } => assignment.Right,
        ShorthandPropertyAssignmentSyntax shorthand => shorthand.Initializer,
        _ => null,
    };

    private static bool TargetContainsObjectRest(ExpressionSyntax target) => target switch
    {
        AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignment =>
            TargetContainsObjectRest(assignment.Left),
        ObjectLiteralExpressionSyntax or ArrayLiteralExpressionSyntax =>
            AssignmentPatternContainsObjectRest(target),
        ParenthesizedExpressionSyntax parenthesized => TargetContainsObjectRest(parenthesized.Expression),
        _ => false,
    };

    private static bool ElementTargetContainsObjectRest(ExpressionSyntax element) => element switch
    {
        OmittedExpressionSyntax or SpreadElementSyntax => false,
        AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignment =>
            TargetContainsObjectRest(assignment.Left),
        _ => TargetContainsObjectRest(element),
    };

    private static void GetAssignmentArrayElement(
        ExpressionSyntax element,
        out ExpressionSyntax? target,
        out ExpressionSyntax? fallback)
    {
        switch (element)
        {
            case OmittedExpressionSyntax:
            case SpreadElementSyntax:
                target = null;
                fallback = null;
                break;
            case AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignment:
                target = assignment.Left;
                fallback = assignment.Right;
                break;
            default:
                target = element;
                fallback = null;
                break;
        }
    }

    private static bool IsSimpleAssignmentArrayElement(ExpressionSyntax element)
    {
        switch (element)
        {
            case OmittedExpressionSyntax:
                return true;
            case SpreadElementSyntax spread:
                return spread.Expression is IdentifierExpressionSyntax;
            case AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignment:
                return assignment.Left is IdentifierExpressionSyntax &&
                    assignment.Right is null or LiteralExpressionSyntax or ThisExpressionSyntax;
            default:
                return element is IdentifierExpressionSyntax;
        }
    }

    private static bool AssignmentPatternAssignsToName(ExpressionSyntax pattern, string name)
    {
        switch (pattern)
        {
            case IdentifierExpressionSyntax identifier:
                return identifier.Value == name;
            case IdentifierNameSyntax identifierName:
                return identifierName.Value == name;
            case ObjectLiteralExpressionSyntax objectPattern:
                foreach (var property in objectPattern.Properties)
                {
                    if (property is SpreadAssignmentSyntax spread)
                    {
                        if (AssignmentPatternAssignsToName(spread.Expression, name)) return true;
                    }
                    else if (AssignmentPatternAssignsToName(GetAssignmentTarget(property), name))
                    {
                        return true;
                    }
                }

                return false;
            case ArrayLiteralExpressionSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    if (element is SpreadElementSyntax spread)
                    {
                        if (AssignmentPatternAssignsToName(spread.Expression, name)) return true;
                    }
                    else if (element is AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignment)
                    {
                        if (AssignmentPatternAssignsToName(assignment.Left, name)) return true;
                    }
                    else if (element is not OmittedExpressionSyntax && AssignmentPatternAssignsToName(element, name))
                    {
                        return true;
                    }
                }

                return false;
            case AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignment:
                return AssignmentPatternAssignsToName(assignment.Left, name);
            case ParenthesizedExpressionSyntax parenthesized:
                return AssignmentPatternAssignsToName(parenthesized.Expression, name);
            default:
                return false;
        }
    }

    private static bool AssignmentPatternContainsNonLiteralComputedName(ExpressionSyntax pattern)
    {
        switch (pattern)
        {
            case ObjectLiteralExpressionSyntax objectPattern:
                foreach (var property in objectPattern.Properties)
                {
                    if (property is SpreadAssignmentSyntax spread)
                    {
                        if (AssignmentPatternContainsNonLiteralComputedName(spread.Expression)) return true;
                        continue;
                    }

                    var propertyName = GetAssignmentPropertyName(property);
                    if (propertyName is ComputedPropertyNameSyntax computed &&
                        !TryGetStaticLiteralKey(computed.Expression, out _))
                    {
                        return true;
                    }

                    if (AssignmentPatternContainsNonLiteralComputedName(GetAssignmentTarget(property)))
                    {
                        return true;
                    }
                }

                return false;
            case ArrayLiteralExpressionSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    if (element is SpreadElementSyntax spread)
                    {
                        if (AssignmentPatternContainsNonLiteralComputedName(spread.Expression)) return true;
                    }
                    else if (element is AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignment)
                    {
                        if (AssignmentPatternContainsNonLiteralComputedName(assignment.Left)) return true;
                    }
                    else if (element is not OmittedExpressionSyntax && AssignmentPatternContainsNonLiteralComputedName(element))
                    {
                        return true;
                    }
                }

                return false;
            case AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignment:
                return AssignmentPatternContainsNonLiteralComputedName(assignment.Left);
            case ParenthesizedExpressionSyntax parenthesized:
                return AssignmentPatternContainsNonLiteralComputedName(parenthesized.Expression);
            default:
                return false;
        }
    }

    private void PrepareObjectRestAssignmentsForSourceFile(SourceFileSyntax sourceFile)
    {
        if (!_objectRestTransformActive || _objectRestFileAssignmentsPlanned)
        {
            return;
        }

        _objectRestFileAssignmentsPlanned = true;
        PrepareObjectRestExportedVariables(sourceFile);
        var planner = new ObjectRestAssignmentPlanner(this, _objectRestFileScope ??= new ObjectRestTempScope(), _objectRestFileHoistedTempNames);
        planner.PlanStatements(sourceFile.Statements);
    }

    private void PrepareObjectRestExportedVariables(SourceFileSyntax sourceFile)
    {
        if (!_objectRestTransformActive || _objectRestExportedVariablesPlanned)
        {
            return;
        }

        _objectRestExportedVariablesPlanned = true;
        foreach (var statement in sourceFile.Statements)
        {
            if (statement is not VariableStatementSyntax variable ||
                (variable.Modifiers & SyntaxModifiers.Export) == 0 ||
                (variable.Modifiers & SyntaxModifiers.Declare) != 0)
            {
                continue;
            }

            foreach (var declaration in variable.DeclarationList.Declarations)
            {
                if (declaration.Name is not (ObjectBindingPatternSyntax or ArrayBindingPatternSyntax) ||
                    !NameContainsObjectRest(declaration.Name))
                {
                    continue;
                }

                var flattener = new ObjectRestBindingFlattener(
                    this,
                    _objectRestFileScope ??= new ObjectRestTempScope(),
                    ObjectRestFlattenLevel.ObjectRest,
                    hoistTemps: true,
                    onHoistTemp: _objectRestFileHoistedTempNames.Add);
                _objectRestExportedVariablePlans[declaration] =
                    flattener.FlattenVariableDeclaration(declaration);
            }
        }
    }

    private static IEnumerable<string> EnumerateObjectRestExportedPlanNames(
        IReadOnlyList<ObjectRestBindingDeclaration> declarations)
    {
        foreach (var declaration in declarations)
        {
            foreach (var name in EnumerateObjectRestTargetNames(declaration.Target))
            {
                yield return name;
            }
        }
    }

    private static IEnumerable<string> EnumerateObjectRestTargetNames(ObjectRestBindingTarget target)
    {
        switch (target)
        {
            case ObjectRestGeneratedBindingTarget:
                yield break;
            case ObjectRestNameBindingTarget named:
                foreach (var name in EnumerateBindingNames(named.Name))
                {
                    yield return name;
                }

                break;
            case ObjectRestObjectGroupBindingTarget group:
                foreach (var element in group.Elements)
                {
                    foreach (var name in EnumerateBindingNames(element.Name))
                    {
                        yield return name;
                    }
                }

                break;
            case ObjectRestArrayGroupBindingTarget arrayGroup:
                foreach (var item in arrayGroup.Items)
                {
                    if (item is not ObjectRestOriginalArrayItem original ||
                        DeclaredBindingPattern.IsOmittedArrayElement(original.Element))
                    {
                        continue;
                    }

                    foreach (var name in EnumerateBindingNames(original.Element.Name))
                    {
                        yield return name;
                    }
                }

                break;
        }
    }

    private void PrepareObjectRestAssignmentsForBlock(BlockSyntax block)
    {
        if (!_objectRestTransformActive || !_objectRestAssignmentPlannedBlocks.Add(block))
        {
            return;
        }

        var hoisted = new List<string>();
        var planner = new ObjectRestAssignmentPlanner(this, CurrentObjectRestScope(), hoisted);
        planner.PlanStatements(block.Statements);
        if (hoisted.Count > 0)
        {
            _objectRestHoistedTempsByBlock[block] = hoisted;
        }
    }

    private void PrepareObjectRestAssignmentsForArrow(ArrowFunctionSyntax arrow, ExpressionSyntax expression)
    {
        if (!_objectRestTransformActive || !_objectRestAssignmentPlannedArrows.Add(arrow))
        {
            return;
        }

        if (!_objectRestScopesByArrow.TryGetValue(arrow, out var scope))
        {
            scope = new ObjectRestTempScope();
            _objectRestScopesByArrow[arrow] = scope;
        }

        var hoisted = new List<string>();
        var planner = new ObjectRestAssignmentPlanner(this, scope, hoisted);
        planner.PlanExpression(expression, needsValue: true);
        if (hoisted.Count > 0)
        {
            _objectRestHoistedTempsByArrow[arrow] = hoisted;
        }
    }

    private void EmitObjectRestHoistedTempDeclaration(IReadOnlyList<string>? names, bool singleLine = false)
    {
        if (names is null || names.Count == 0)
        {
            return;
        }

        _writer.Write("var ");
        for (var index = 0; index < names.Count; index++)
        {
            if (index > 0)
            {
                _writer.Write(", ");
            }

            _writer.Write(names[index]);
        }

        if (singleLine)
        {
            _writer.Write("; ");
        }
        else
        {
            _writer.WriteLine(";");
        }
    }

    private List<string>? GetObjectRestHoistedTemps(BlockSyntax block) =>
        _objectRestHoistedTempsByBlockStorage is { } temps && temps.TryGetValue(block, out var names) ? names : null;

    private void EmitObjectRestFileHoistedTemps()
    {
        if (_objectRestFileHoistedTempNamesStorage is { Count: > 0 } names)
        {
            EmitObjectRestHoistedTempDeclaration(names);
        }
    }

    private void WriteObjectRestAssignment(AssignmentExpressionSyntax assignment, bool needsValue)
    {
        if (!_objectRestAssignmentPlans.TryGetValue(assignment, out var plan))
        {
            var hoisted = new List<string>();
            var flattener = new ObjectRestAssignmentFlattener(this, CurrentObjectRestScope(), hoisted);
            plan = flattener.Flatten(assignment, needsValue);
            if (hoisted.Count > 0)
            {
                WriteUnplannedObjectRestAssignmentWithLocals(hoisted, plan);
                return;
            }

            _objectRestAssignmentPlans[assignment] = plan;
        }

        WriteObjectRestAssignmentPlan(plan);
    }

    private void WriteUnplannedObjectRestAssignmentWithLocals(
        IReadOnlyList<string> localNames,
        ObjectRestAssignmentPlan plan)
    {
        // Class field initializers and synthetic decorator wrappers are emitted outside
        // the ordinary statement planner. Keep their semantics correct by binding the
        // hoisted temporaries to an immediately invoked arrow instead of referencing
        // undeclared variables in strict mode.
        _writer.Write("((");
        for (var index = 0; index < localNames.Count; index++)
        {
            if (index > 0)
            {
                _writer.Write(", ");
            }

            _writer.Write(localNames[index]);
        }

        _writer.Write(") => (");
        WriteObjectRestAssignmentPlan(plan);
        _writer.Write("))(");
        for (var index = 0; index < localNames.Count; index++)
        {
            if (index > 0)
            {
                _writer.Write(", ");
            }

            _writer.Write("void 0");
        }

        _writer.Write(')');
    }

    private void WriteObjectRestAssignmentPlan(ObjectRestAssignmentPlan plan)
    {
        for (var index = 0; index < plan.Steps.Count; index++)
        {
            if (index > 0)
            {
                _writer.Write(", ");
            }

            WriteObjectRestAssignmentStep(plan.Steps[index]);
        }
    }

    private void WriteObjectRestAssignmentStep(ObjectRestAssignmentStep step)
    {
        switch (step)
        {
            case ObjectRestAssignmentTempStep tempStep:
                _writer.Write(tempStep.Name);
                _writer.Write(" = ");
                WriteObjectRestValue(tempStep.Value, ObjectRestValueContext.AssignmentInitializer);
                break;
            case ObjectRestAssignmentTargetStep targetStep:
                WriteObjectRestAssignmentTarget(targetStep.Target);
                _writer.Write(" = ");
                WriteObjectRestValue(targetStep.Value, ObjectRestValueContext.AssignmentInitializer);
                break;
            case ObjectRestAssignmentResultStep resultStep:
                WriteObjectRestValue(resultStep.Value, ObjectRestValueContext.Expression);
                break;
        }
    }

    private void WriteObjectRestAssignmentTarget(ObjectRestAssignmentTarget target)
    {
        switch (target)
        {
            case ObjectRestAssignmentIdentifierTarget identifier:
                WriteIdentifier(identifier.Identifier);
                break;
            case ObjectRestAssignmentExpressionTarget expression:
                WriteExpression(expression.Expression);
                break;
            case ObjectRestAssignmentObjectGroup group:
                WriteObjectRestAssignmentObjectGroup(group);
                break;
            case ObjectRestAssignmentArrayGroup arrayGroup:
                WriteObjectRestAssignmentArrayGroup(arrayGroup);
                break;
        }
    }

    private void WriteObjectRestAssignmentObjectGroup(ObjectRestAssignmentObjectGroup group)
    {
        if (group.Properties.Count == 0)
        {
            _writer.Write("{}");
            return;
        }

        _writer.Write("{ ");
        for (var index = 0; index < group.Properties.Count; index++)
        {
            if (index > 0)
            {
                _writer.Write(", ");
            }

            var property = group.Properties[index];
            EnterNode(property);
            switch (property)
            {
                case PropertyAssignmentSyntax assignment:
                    WriteObjectLiteralPropertyName(assignment.Name);
                    _writer.Write(": ");
                    WriteExpression(assignment.Initializer);
                    break;
                case ShorthandPropertyAssignmentSyntax shorthand:
                    WriteIdentifier(shorthand.Name);
                    if (shorthand.Initializer is not null)
                    {
                        _writer.Write(" = ");
                        WriteExpression(shorthand.Initializer);
                    }

                    break;
            }

            ExitNode(property);
        }

        _writer.Write(" }");
    }

    private void WriteObjectRestAssignmentArrayGroup(ObjectRestAssignmentArrayGroup group)
    {
        _writer.Write('[');
        for (var index = 0; index < group.Items.Count; index++)
        {
            if (index > 0)
            {
                _writer.Write(", ");
            }

            switch (group.Items[index])
            {
                case ObjectRestAssignmentGeneratedArrayItem generated:
                    _writer.Write(generated.Name);
                    break;
                case ObjectRestAssignmentOriginalArrayItem original:
                    WriteExpression(original.Element);
                    break;
            }
        }

        _writer.Write(']');
    }

    private void EmitCommonJsExportedObjectRestDeclaration(
        IReadOnlyList<ObjectRestBindingDeclaration> declarations)
    {
        if (declarations.Count == 0)
        {
            return;
        }

        var parenthesize = declarations[0].Target is ObjectRestObjectGroupBindingTarget ||
            declarations[0].Target is ObjectRestNameBindingTarget { Name: ObjectBindingPatternSyntax };
        if (parenthesize)
        {
            _writer.Write('(');
        }

        for (var index = 0; index < declarations.Count; index++)
        {
            if (index > 0)
            {
                _writer.Write(", ");
            }

            WriteObjectRestCjsExportBindingTarget(declarations[index].Target);
            _writer.Write(" = ");
            WriteObjectRestValue(declarations[index].Value, ObjectRestValueContext.AssignmentInitializer);
        }

        if (parenthesize)
        {
            _writer.Write(')');
        }

        _writer.WriteLine(";");
    }

    private void EmitCommonJsExportedObjectRestStatement(
        IReadOnlyList<VariableDeclarationSyntax> declarations)
    {
        var parenthesize = false;
        if (TryGetObjectRestExportedVariablePlan(declarations[0], out var firstPlan) &&
            firstPlan.Count > 0)
        {
            parenthesize = firstPlan[0].Target is ObjectRestObjectGroupBindingTarget ||
                firstPlan[0].Target is ObjectRestNameBindingTarget { Name: ObjectBindingPatternSyntax };
        }
        if (parenthesize)
        {
            _writer.Write('(');
        }

        var wroteAny = false;
        foreach (var declaration in declarations)
        {
            if (TryGetObjectRestExportedVariablePlan(declaration, out var plan))
            {
                foreach (var flatDeclaration in plan)
                {
                    if (wroteAny)
                    {
                        _writer.Write(", ");
                    }

                    WriteObjectRestCjsExportBindingTarget(flatDeclaration.Target);
                    _writer.Write(" = ");
                    WriteObjectRestValue(flatDeclaration.Value, ObjectRestValueContext.AssignmentInitializer);
                    wroteAny = true;
                }
            }
            else if (declaration.Name is IdentifierNameSyntax identifier && declaration.Initializer is not null)
            {
                if (wroteAny)
                {
                    _writer.Write(", ");
                }

                _writer.Write(GetExportAccess(new CjsExportName(identifier.Value, false)));
                _writer.Write(" = ");
                WriteExpression(declaration.Initializer);
                wroteAny = true;
            }
        }

        if (parenthesize)
        {
            _writer.Write(')');
        }

        _writer.WriteLine(";");
    }

    private bool TryGetObjectRestExportedVariablePlan(
        VariableDeclarationSyntax declaration,
        out IReadOnlyList<ObjectRestBindingDeclaration> plan)
    {
        if (_objectRestExportedVariablePlansStorage is { } plans &&
            plans.TryGetValue(declaration, out plan!))
        {
            return true;
        }

        plan = null!;
        return false;
    }

    private bool ContainsObjectRestExportedVariablePlan(VariableDeclarationSyntax declaration) =>
        _objectRestExportedVariablePlansStorage?.ContainsKey(declaration) == true;

    private void WriteObjectRestCjsExportBindingTarget(ObjectRestBindingTarget target)
    {
        switch (target)
        {
            case ObjectRestGeneratedBindingTarget generated:
                _writer.Write(generated.Name);
                break;
            case ObjectRestNameBindingTarget named:
                WriteObjectRestCjsExportBindingName(named.Name);
                break;
            case ObjectRestObjectGroupBindingTarget group:
                WriteObjectRestCjsExportObjectGroup(group);
                break;
            case ObjectRestArrayGroupBindingTarget arrayGroup:
                WriteObjectRestCjsExportArrayGroup(arrayGroup);
                break;
        }
    }

    private void WriteObjectRestCjsExportBindingName(NameSyntax name)
    {
        switch (name)
        {
            case IdentifierNameSyntax identifier:
                _writer.Write(GetExportAccess(new CjsExportName(identifier.Value, false)));
                break;
            case ObjectBindingPatternSyntax objectPattern:
                if (objectPattern.Elements.Count == 0)
                {
                    _writer.Write("{}");
                    break;
                }

                _writer.Write("{ ");
                for (var index = 0; index < objectPattern.Elements.Count; index++)
                {
                    if (index > 0)
                    {
                        _writer.Write(", ");
                    }

                    var element = objectPattern.Elements[index];
                    if (element.IsRest)
                    {
                        _writer.Write("...");
                        WriteObjectRestCjsExportBindingName(element.Name);
                        continue;
                    }

                    var propertyName = element.PropertyName ?? element.Name;
                    if (element.PropertyName is null && element.Name is IdentifierNameSyntax)
                    {
                        EmitBindingName(propertyName);
                        _writer.Write(": ");
                        WriteObjectRestCjsExportBindingName(element.Name);
                    }
                    else
                    {
                        if (element.PropertyName is not null)
                        {
                            EmitBindingName(element.PropertyName);
                            _writer.Write(": ");
                        }

                        WriteObjectRestCjsExportBindingName(element.Name);
                    }

                    if (element.Initializer is not null)
                    {
                        _writer.Write(" = ");
                        WriteExpression(element.Initializer);
                    }
                }

                _writer.Write(" }");
                break;
            case ArrayBindingPatternSyntax arrayPattern:
                _writer.Write('[');
                for (var index = 0; index < arrayPattern.Elements.Count; index++)
                {
                    if (index > 0)
                    {
                        _writer.Write(", ");
                    }

                    var element = arrayPattern.Elements[index];
                    if (element.IsRest)
                    {
                        _writer.Write("...");
                    }

                    if (DeclaredBindingPattern.IsOmittedArrayElement(element))
                    {
                        continue;
                    }

                    WriteObjectRestCjsExportBindingName(element.Name);
                    if (element.Initializer is not null)
                    {
                        _writer.Write(" = ");
                        WriteExpression(element.Initializer);
                    }
                }

                _writer.Write(']');
                break;
            default:
                EmitBindingName(name);
                break;
        }
    }

    private void WriteObjectRestCjsExportObjectGroup(ObjectRestObjectGroupBindingTarget group)
    {
        if (group.Elements.Count == 0)
        {
            _writer.Write("{}");
            return;
        }

        _writer.Write("{ ");
        for (var index = 0; index < group.Elements.Count; index++)
        {
            if (index > 0)
            {
                _writer.Write(", ");
            }

            var element = group.Elements[index];
            if (element.IsRest)
            {
                _writer.Write("...");
                WriteObjectRestCjsExportBindingName(element.Name);
                continue;
            }

            var propertyName = element.PropertyName ?? element.Name;
            if (element.PropertyName is null && element.Name is IdentifierNameSyntax)
            {
                EmitBindingName(propertyName);
                _writer.Write(": ");
                WriteObjectRestCjsExportBindingName(element.Name);
            }
            else
            {
                if (element.PropertyName is not null)
                {
                    EmitBindingName(element.PropertyName);
                    _writer.Write(": ");
                }

                WriteObjectRestCjsExportBindingName(element.Name);
            }

            if (element.Initializer is not null)
            {
                _writer.Write(" = ");
                WriteExpression(element.Initializer);
            }
        }

        _writer.Write(" }");
    }

    private void WriteObjectRestCjsExportArrayGroup(ObjectRestArrayGroupBindingTarget group)
    {
        _writer.Write('[');
        for (var index = 0; index < group.Items.Count; index++)
        {
            if (index > 0)
            {
                _writer.Write(", ");
            }

            switch (group.Items[index])
            {
                case ObjectRestGeneratedArrayItem generated:
                    _writer.Write(generated.Name);
                    break;
                case ObjectRestOriginalArrayItem original:
                    var element = original.Element;
                    if (element.IsRest)
                    {
                        _writer.Write("...");
                    }

                    if (!DeclaredBindingPattern.IsOmittedArrayElement(element))
                    {
                        WriteObjectRestCjsExportBindingName(element.Name);
                        if (element.Initializer is not null)
                        {
                            _writer.Write(" = ");
                            WriteExpression(element.Initializer);
                        }
                    }

                    break;
            }
        }

        _writer.Write(']');
    }
}
