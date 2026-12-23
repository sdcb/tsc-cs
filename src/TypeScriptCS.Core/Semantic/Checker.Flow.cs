using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private const char FlowPathSeparator = '\u001F';
    private const string OptionalFlowPathProperty = "$optional";

    private readonly Dictionary<TsType, ValueSymbol> _flowThisSymbols = new(ReferenceEqualityComparer.Instance);

    private readonly ValueSymbol _optionalFlowSymbol = new("$optional", default)
    {
        Type = PrimitiveType.Any,
        IsTypeResolved = true,
    };

    private sealed class DestructuredBindingGroup(TsType sourceType)
    {
        public TsType SourceType { get; } = sourceType;

        public List<DestructuredBindingAlias> Aliases { get; } = [];
    }

    private sealed class DestructuredBindingAlias(
        DestructuredBindingGroup group,
        ValueSymbol symbol,
        string propertyPath,
        bool isConst)
    {
        public DestructuredBindingGroup Group { get; } = group;

        public ValueSymbol Symbol { get; } = symbol;

        public string PropertyPath { get; } = propertyPath;

        public bool IsConst { get; } = isConst;
    }

    private readonly Dictionary<ValueSymbol, DestructuredBindingAlias> _destructuredBindingAliases = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ValueSymbol, ExpressionSyntax> _narrowingConditionAliases = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ValueSymbol> _activeNarrowingConditionAliases = new(ReferenceEqualityComparer.Instance);

    private sealed class FlowState
    {
        public Dictionary<ValueSymbol, bool> Assigned { get; } = new(ReferenceEqualityComparer.Instance);

        public Dictionary<ValueSymbol, TsType> Narrowed { get; } = new(ReferenceEqualityComparer.Instance);

        public Dictionary<FlowPath, TsType> Paths { get; } = new();

        public bool IsUnreachable { get; set; }

        public FlowState Clone()
        {
            var clone = new FlowState { IsUnreachable = IsUnreachable };
            foreach (var pair in Assigned)
            {
                clone.Assigned[pair.Key] = pair.Value;
            }

            foreach (var pair in Narrowed)
            {
                clone.Narrowed[pair.Key] = pair.Value;
            }

            foreach (var pair in Paths)
            {
                if (pair.Key.Property == OptionalFlowPathProperty)
                {
                    continue;
                }

                clone.Paths[pair.Key] = pair.Value;
            }

            return clone;
        }
    }

    private readonly record struct FlowPath(ValueSymbol Root, string? Property);

    private sealed class FlowResult
    {
        public List<FlowState> Normals { get; } = [];

        public List<FlowState> Breaks { get; } = [];

        public List<FlowState> Continues { get; } = [];

        public List<FlowState> Terminating { get; } = [];

        public static FlowResult FallThrough(FlowState state) => new() { Normals = { state } };

        public static FlowResult Terminate(FlowState state) => new() { Terminating = { state } };

        public void AddBranches(FlowResult other)
        {
            Normals.AddRange(other.Normals);
            Breaks.AddRange(other.Breaks);
            Continues.AddRange(other.Continues);
            Terminating.AddRange(other.Terminating);
        }
    }

    private FlowState? MergeStates(IEnumerable<FlowState> states)
    {
        var list = states.Where(static state => !state.IsUnreachable).ToArray();
        if (list.Length == 0)
        {
            return null;
        }

        var merged = list[0].Clone();
        for (var i = 1; i < list.Length; i++)
        {
            var other = list[i];
            var assignedSymbols = new List<ValueSymbol>(merged.Assigned.Keys);
            foreach (var symbol in other.Assigned.Keys)
            {
                if (!assignedSymbols.Any(existing => ReferenceEquals(existing, symbol)))
                {
                    assignedSymbols.Add(symbol);
                }
            }

            foreach (var symbol in assignedSymbols)
            {
                var leftAssigned = merged.Assigned.TryGetValue(symbol, out var leftValue) && leftValue;
                var rightAssigned = other.Assigned.TryGetValue(symbol, out var rightValue) && rightValue;
                merged.Assigned[symbol] = leftAssigned && rightAssigned;
            }

            var narrowedSymbols = new List<ValueSymbol>(merged.Narrowed.Keys);
            foreach (var symbol in other.Narrowed.Keys)
            {
                if (!narrowedSymbols.Any(existing => ReferenceEquals(existing, symbol)))
                {
                    narrowedSymbols.Add(symbol);
                }
            }

            foreach (var symbol in narrowedSymbols)
            {
                var hasLeft = merged.Narrowed.TryGetValue(symbol, out var leftType);
                var hasRight = other.Narrowed.TryGetValue(symbol, out var rightType);
                if (hasLeft && hasRight && FlowTypesMatch(leftType!, rightType!))
                {
                    merged.Narrowed[symbol] = leftType!;
                    continue;
                }

                if (hasLeft && hasRight &&
                    TypeRelations.Materialize(leftType!) is TypeParameterType leftParameter &&
                    TypeRelations.Materialize(rightType!) is TypeParameterType rightParameter &&
                    ReferenceEquals(leftParameter.Identity, rightParameter.Identity))
                {
                    if (leftParameter.Constraint is not null && rightParameter.Constraint is not null)
                    {
                        var combined = new UnionType([leftParameter.Constraint, rightParameter.Constraint]);
                        if (FlowTypesMatch(combined, symbol.Type))
                        {
                            merged.Narrowed.Remove(symbol);
                        }
                        else
                        {
                            merged.Narrowed[symbol] = leftParameter.Narrow(combined);
                        }
                    }
                    else
                    {
                        merged.Narrowed.Remove(symbol);
                    }

                    continue;
                }

                if (hasLeft && hasRight && symbol.Type is not PrimitiveType { IsAny: true })
                {
                    var union = new UnionType([leftType!, rightType!]);
                    if (!FlowTypesMatch(union, symbol.Type))
                    {
                        merged.Narrowed[symbol] = union;
                    }
                    else
                    {
                        merged.Narrowed.Remove(symbol);
                    }

                    continue;
                }

                merged.Narrowed.Remove(symbol);
            }

            foreach (var path in merged.Paths.Keys.ToArray())
            {
                if (!other.Paths.TryGetValue(path, out var rightPathType))
                {
                    merged.Paths.Remove(path);
                    continue;
                }

                var leftPathType = merged.Paths[path];
                if (FlowTypesMatch(leftPathType, rightPathType))
                {
                    continue;
                }

                var combinedPathType = new UnionType([leftPathType, rightPathType]);
                var rootType = GetFlowType(merged, path.Root);
                var originalPathType = path.Property is null
                    ? rootType
                    : GetPropertyPathTypeForNarrowing(rootType, path.Property, out _);
                if (FlowTypesMatch(combinedPathType, originalPathType))
                {
                    merged.Paths.Remove(path);
                }
                else
                {
                    merged.Paths[path] = combinedPathType;
                }
            }
        }

        return merged;
    }

    private FlowResult CheckTryStatement(TryStatementSyntax tryStatement)
    {
        var tryEntry = _flow.Clone();
        var tryResult = CheckStatement(tryStatement.TryBlock);
        var result = new FlowResult();
        result.AddBranches(tryResult);

        if (tryStatement.CatchClause is { } catchClause)
        {
            // A catch may be entered after any prefix of the try block. Starting from the
            // merged entry and visible normal state stays conservative while accounting for
            // catch returns/throws when deciding whether the function has a normal exit.
            _flow = MergeStates([tryEntry, .. tryResult.Normals]) ?? tryEntry.Clone();
            _localScopes.Push(new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
            try
            {
                if (catchClause.VariableDeclaration is { } catchVariable)
                {
                    var catchType = catchVariable.Type is not null
                        ? _resolver.ResolveType(catchVariable.Type, CurrentTypeEnvironment)
                        : StrictNullChecks ? PrimitiveType.Unknown : PrimitiveType.Any;
                    BindParameterPattern(
                        catchVariable.Name,
                        catchType,
                        _localScopes.Peek(),
                        _flow);
                }

                var catchResult = CheckStatement(catchClause.Block);
                result.AddBranches(catchResult);
            }
            finally
            {
                _localScopes.Pop();
            }
        }

        if (tryStatement.FinallyBlock is { } finallyBlock)
        {
            var pendingExits = result.Normals
                .Concat(result.Terminating)
                .Concat(result.Breaks)
                .Concat(result.Continues)
                .ToArray();
            _flow = MergeStates(pendingExits) ?? tryEntry.Clone();
            var finallyResult = CheckStatement(finallyBlock);
            if (finallyResult.Normals.Count == 0)
            {
                // An unconditional return/throw/break in finally replaces the pending exit.
                result = finallyResult;
            }
            else
            {
                result.Terminating.AddRange(finallyResult.Terminating);
                result.Breaks.AddRange(finallyResult.Breaks);
                result.Continues.AddRange(finallyResult.Continues);
            }
        }

        _flow = MergeStates(result.Normals) ?? new FlowState { IsUnreachable = true };
        return result;
    }

    private TsType GetFlowType(ValueSymbol symbol)
    {
        return GetFlowType(_flow, symbol);
    }

    private TsType GetFlowType(FlowState state, ValueSymbol symbol)
    {
        if (state.Narrowed.TryGetValue(symbol, out var narrowed))
        {
            return narrowed;
        }

        if (symbol.IsEvolvingAny && (!state.Assigned.TryGetValue(symbol, out var assigned) || !assigned))
        {
            return StrictNullChecks ? PrimitiveType.Undefined : PrimitiveType.Any;
        }

        return symbol.Type;
    }

    private void SetFlowType(FlowState state, ValueSymbol symbol, TsType type)
    {
        if (type is DeferredType)
        {
            type = TypeRelations.Materialize(type);
        }

        if (type is PrimitiveType { IsNever: true })
        {
            state.Narrowed[symbol] = type;
            return;
        }

        if (FlowTypesMatch(type, symbol.Type))
        {
            state.Narrowed.Remove(symbol);
        }
        else
        {
            state.Narrowed[symbol] = type;
        }
    }

    private static bool FlowTypesMatch(TsType left, TsType right)
    {
        left = TypeRelations.Materialize(left);
        right = TypeRelations.Materialize(right);
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is TypeParameterType leftParameter && right is TypeParameterType rightParameter)
        {
            if (!ReferenceEquals(leftParameter.Identity, rightParameter.Identity))
            {
                return false;
            }

            if (leftParameter.Constraint is null || rightParameter.Constraint is null)
            {
                return leftParameter.Constraint is null && rightParameter.Constraint is null;
            }

            return FlowTypesMatch(leftParameter.Constraint, rightParameter.Constraint);
        }

        return left.DisplayName == right.DisplayName;
    }

    private FlowState NarrowState(FlowState state, ExpressionSyntax condition, bool whenTrue)
    {
        if (whenTrue)
        {
            ReportSyntacticTruthiness(condition);
        }

        var narrowed = state.Clone();
        ApplyNarrowing(narrowed, condition, whenTrue);
        return narrowed;
    }

    [Flags]
    private enum SyntacticTruthiness
    {
        Sometimes = 0,
        Always = 1 << 0,
        Never = 1 << 1,
    }

    private void ReportSyntacticTruthiness(ExpressionSyntax expression)
    {
        var semantics = GetSyntacticTruthiness(expression);
        if (semantics == SyntacticTruthiness.Always)
        {
            Report(expression.Span, 2872, DiagnosticMessages.Format(2872));
        }
        else if (semantics == SyntacticTruthiness.Never)
        {
            Report(expression.Span, 2873, DiagnosticMessages.Format(2873));
        }
    }

    private SyntacticTruthiness GetSyntacticTruthiness(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    expression = parenthesized.Expression;
                    continue;
                case AsExpressionSyntax assertion:
                    expression = assertion.Expression;
                    continue;
                case TypeAssertionExpressionSyntax assertion:
                    expression = assertion.Expression;
                    continue;
                case NonNullExpressionSyntax nonNull:
                    expression = nonNull.Expression;
                    continue;
                case InstantiationExpressionSyntax instantiation:
                    expression = instantiation.Expression;
                    continue;
            }

            break;
        }

        switch (expression)
        {
            case LiteralExpressionSyntax literal:
                switch (literal.Kind)
                {
                    case SyntaxKind.NumericLiteralExpression:
                        return literal.Text is "0" or "1" ? SyntacticTruthiness.Sometimes : SyntacticTruthiness.Always;
                    case SyntaxKind.BigIntLiteralExpression:
                        return SyntacticTruthiness.Always;
                    case SyntaxKind.StringLiteralExpression:
                    case SyntaxKind.NoSubstitutionTemplateLiteral:
                        return literal.CookedValue.Length == 0 ? SyntacticTruthiness.Never : SyntacticTruthiness.Always;
                    case SyntaxKind.NullLiteralExpression:
                        return SyntacticTruthiness.Never;
                    default:
                        return SyntacticTruthiness.Sometimes;
                }
            case ArrayLiteralExpressionSyntax or ArrowFunctionSyntax or ClassExpressionSyntax or FunctionExpressionSyntax:
            case ObjectLiteralExpressionSyntax or RegularExpressionLiteralSyntax or JsxElementSyntax or JsxSelfClosingElementSyntax:
                return SyntacticTruthiness.Always;
            case PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.VoidKeyword }:
                return SyntacticTruthiness.Never;
            case ConditionalExpressionSyntax conditional:
                return GetSyntacticTruthiness(conditional.WhenTrue) | GetSyntacticTruthiness(conditional.WhenFalse);
            case IdentifierExpressionSyntax identifier when identifier.Value == "undefined" &&
                TryLookupValueIncludingGlobals(identifier.Value, out var symbol) &&
                TypeRelations.Materialize(symbol.Type) is PrimitiveType { DisplayName: "undefined" }:
                return SyntacticTruthiness.Never;
            default:
                return SyntacticTruthiness.Sometimes;
        }
    }

    private FlowState NarrowToNullish(FlowState state, ExpressionSyntax expression)
    {
        var narrowed = state.Clone();
        if (TryGetStructuralFlowPath(expression, out var path) && path.Root is not null)
        {
            NarrowFlowPath(narrowed, path, KeepNullish);
        }

        return narrowed;
    }

    private FlowState NarrowToNonNullish(FlowState state, ExpressionSyntax expression)
    {
        var narrowed = state.Clone();
        if (TryGetStructuralFlowPath(expression, out var path) && path.Root is not null)
        {
            NarrowFlowPath(narrowed, path, RemoveNullish);
        }

        return narrowed;
    }

    private static TsType KeepNullish(TsType type)
    {
        type = TypeRelations.Materialize(type);
        if (type is UnionType union)
        {
            var kept = union.Types.Where(IsNullishType).ToArray();
            return kept.Length switch
            {
                0 => PrimitiveType.Never,
                1 => kept[0],
                _ => new UnionType(kept),
            };
        }

        return IsNullishType(type) ? type : PrimitiveType.Never;
    }

    private void ApplyNarrowing(FlowState state, ExpressionSyntax condition, bool whenTrue)
    {
        while (condition is ParenthesizedExpressionSyntax parenthesized)
        {
            condition = parenthesized.Expression;
        }

        if (condition is PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.ExclamationToken } negated)
        {
            ApplyNarrowing(state, negated.Operand, !whenTrue);
            return;
        }

        if (whenTrue &&
            condition is IdentifierExpressionSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out var aliasSymbol) &&
            _narrowingConditionAliases.TryGetValue(aliasSymbol, out var aliasedCondition) &&
            _activeNarrowingConditionAliases.Add(aliasSymbol))
        {
            try
            {
                ApplyNarrowing(state, aliasedCondition, true);
            }
            finally
            {
                _activeNarrowingConditionAliases.Remove(aliasSymbol);
            }
        }

        if (condition is CallExpressionSyntax predicateCall &&
            TryGetTypePredicateCall(state, predicateCall, out var predicateArgument, out var assertedType))
        {
            if (TryGetStructuralFlowPath(predicateArgument, out var predicatePath) && predicatePath.Root is not null)
            {
                NarrowFlowPath(state, predicatePath, type => NarrowTypeForTypePredicate(type, assertedType, whenTrue));
            }

            return;
        }

        if (condition is BinaryExpressionSyntax binary)
        {
            switch (binary.OperatorToken)
            {
                case SyntaxKind.AmpersandAmpersandToken:
                    if (whenTrue)
                    {
                        ApplyNarrowing(state, binary.Left, true);
                        ApplyNarrowing(state, binary.Right, true);
                    }

                    return;
                case SyntaxKind.BarBarToken:
                    if (!whenTrue)
                    {
                        ApplyNarrowing(state, binary.Left, false);
                        ApplyNarrowing(state, binary.Right, false);
                    }

                    return;
                case SyntaxKind.QuestionQuestionToken:
                    ApplyNarrowingToPath(state, binary.Left, NarrowTypeForTruthy, truthy: whenTrue);
                    return;
                case SyntaxKind.InKeyword:
                    ApplyInNarrowing(state, binary, whenTrue);
                    return;
                case SyntaxKind.InstanceOfKeyword:
                    ApplyInstanceofNarrowing(state, binary, whenTrue);
                    return;
                case SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.ExclamationEqualsEqualsToken or
                    SyntaxKind.EqualsEqualsToken or SyntaxKind.ExclamationEqualsToken:
                    ApplyEqualityNarrowing(state, binary, whenTrue);
                    return;
            }
        }

        if (TryApplyOptionalChainNarrowing(state, condition, whenTrue))
        {
            return;
        }

        ApplyNarrowingToPath(state, condition, NarrowTypeForTruthy, truthy: whenTrue);
    }

    private bool TryApplyOptionalChainNarrowing(FlowState state, ExpressionSyntax expression, bool whenTrue)
    {
        expression = UnwrapParentheses(expression);
        if (expression is not (PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax) ||
            !TryFindFirstOptionalAccess(expression, out var receiver))
        {
            return false;
        }

        if (!whenTrue)
        {
            if (!TryGetFlowExpressionType(state, receiver, out var receiverType) || ContainsNullish(receiverType))
            {
                return true;
            }

            if (TryGetStructuralFlowPath(expression, out var falsyPath) && falsyPath.Root is not null)
            {
                NarrowFlowPath(state, falsyPath, type => NarrowTypeForTruthy(type, truthy: false));
            }

            return true;
        }

        NarrowOptionalChainReceivers(state, expression);
        if (TryGetStructuralFlowPath(expression, out var truthyPath) && truthyPath.Root is not null)
        {
            NarrowFlowPath(state, truthyPath, type => NarrowTypeForTruthy(type, truthy: true));
        }

        return true;
    }

    private void NarrowOptionalChainReceivers(FlowState state, ExpressionSyntax expression)
    {
        while (TryFindFirstOptionalAccess(expression, out var receiver))
        {
            if (TryGetStructuralFlowPath(receiver, out var receiverPath) && receiverPath.Root is not null)
            {
                NarrowFlowPath(state, receiverPath, RemoveNullish);
            }

            expression = receiver;
        }
    }

    private static bool TryFindFirstOptionalAccess(
        ExpressionSyntax expression,
        out ExpressionSyntax receiver)
    {
        expression = UnwrapParentheses(expression);
        switch (expression)
        {
            case PropertyAccessExpressionSyntax access:
                if (access.IsOptional)
                {
                    receiver = access.Expression;
                    return true;
                }

                return TryFindFirstOptionalAccess(access.Expression, out receiver);
            case ElementAccessExpressionSyntax element:
                if (element.IsOptional)
                {
                    receiver = element.Expression;
                    return true;
                }

                return TryFindFirstOptionalAccess(element.Expression, out receiver);
            default:
                receiver = null!;
                return false;
        }
    }

    private bool TryGetFlowExpressionType(FlowState state, ExpressionSyntax expression, out TsType type)
    {
        if (TryGetStructuralFlowPath(expression, out var path) && path.Root is not null)
        {
            var rootType = GetFlowType(state, path.Root);
            if (path.Property is null)
            {
                type = rootType;
                return true;
            }

            type = GetPropertyPathTypeForNarrowing(rootType, path.Property, out var exists);
            return exists;
        }

        type = null!;
        return false;
    }

    private static bool ContainsNullish(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            PrimitiveType { DisplayName: "null" or "undefined" } => true,
            UnionType union => union.Types.Any(ContainsNullish),
            TypeParameterType { Constraint: not null } parameter => ContainsNullish(parameter.Constraint),
            _ => false,
        };
    }

    private void ApplyEqualityNarrowing(FlowState state, BinaryExpressionSyntax binary, bool conditionTrue)
    {
        var isEquality = binary.OperatorToken is SyntaxKind.EqualsEqualsEqualsToken or SyntaxKind.EqualsEqualsToken;
        var equal = conditionTrue == isEquality;
        if (TryUnwrapTypeof(binary.Left, out var typeofOperand))
        {
            if (TryGetTypeofLiteral(binary.Right, out var kind))
            {
                ApplyNarrowingToPath(state, typeofOperand, (type, keep) => NarrowTypeForTypeof(type, kind, keep), equal);
            }

            return;
        }

        if (TryUnwrapTypeof(binary.Right, out typeofOperand))
        {
            if (TryGetTypeofLiteral(binary.Left, out var kind))
            {
                ApplyNarrowingToPath(state, typeofOperand, (type, keep) => NarrowTypeForTypeof(type, kind, keep), equal);
            }

            return;
        }

        var loose = binary.OperatorToken is SyntaxKind.EqualsEqualsToken or SyntaxKind.ExclamationEqualsToken;
        var leftIsValue = TryEvalComparisonValue(binary.Left, out var leftValue);
        var rightIsValue = TryEvalComparisonValue(binary.Right, out var rightValue);
        if (leftIsValue && !rightIsValue)
        {
            ApplyNarrowingToPath(state, binary.Right, (type, keep) => NarrowTypeForEquality(type, leftValue, keep, loose), equal);
            if (!equal && IsNullishType(leftValue))
            {
                NarrowOptionalChainReceivers(state, binary.Right);
            }

            return;
        }

        if (rightIsValue && !leftIsValue)
        {
            ApplyNarrowingToPath(state, binary.Left, (type, keep) => NarrowTypeForEquality(type, rightValue, keep, loose), equal);
            if (!equal && IsNullishType(rightValue))
            {
                NarrowOptionalChainReceivers(state, binary.Left);
            }
        }
    }

    private void ApplyInstanceofNarrowing(FlowState state, BinaryExpressionSyntax binary, bool conditionTrue)
    {
        if (!TryGetInstanceofTargetType(state, binary.Right, out var instanceType))
        {
            return;
        }

        instanceType = TypeRelations.Materialize(instanceType);
        if (!IsUsableInstanceofTarget(instanceType) ||
            !conditionTrue && !CanNarrowInstanceofFalseBranch(instanceType))
        {
            return;
        }

        ApplyNarrowingToPath(
            state,
            binary.Left,
            (type, keep) => NarrowTypeForInstanceof(type, instanceType, keep),
            conditionTrue);
    }

    private bool TryGetInstanceofTargetType(FlowState state, ExpressionSyntax expression, out TsType instanceType)
    {
        expression = UnwrapParentheses(expression);
        TsType? constructorType;
        if (expression is IdentifierExpressionSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out var symbol))
        {
            if (!symbol.IsTypeResolved)
            {
                ResolveValueSymbolType(symbol, topLevel: false);
            }

            constructorType = symbol.Type;
        }
        else
        {
            // The condition was already checked normally. Reuse the expression checker for
            // qualified constructors while keeping flow and diagnostics untouched by this probe.
            var previousFlow = _flow;
            _flow = state.Clone();
            _diagnosticSuppressionDepth++;
            try
            {
                constructorType = CheckExpression(expression);
            }
            finally
            {
                _diagnosticSuppressionDepth--;
                _flow = previousFlow;
            }
        }

        return TryGetInstanceofInstanceType(constructorType, out instanceType);
    }

    // Mirrors getInstanceType in the pinned typescript-go flow checker: prefer the constructor's
    // prototype instance type and otherwise use the return types of its construct signatures.
    private static bool TryGetInstanceofInstanceType(TsType rawConstructor, out TsType instanceType)
    {
        var constructorType = TypeRelations.Materialize(rawConstructor);
        switch (constructorType)
        {
            case ConstructorType constructor:
                instanceType = GetErasedConstructorInstanceType(constructor);
                return IsUsableInstanceofTarget(instanceType);

            case ObjectType constructorObject:
                var prototype = constructorObject.Properties.FirstOrDefault(static property => property.Name == "prototype");
                if (prototype is not null)
                {
                    var prototypeType = TypeRelations.Materialize(prototype.Type);
                    if (IsUsableInstanceofTarget(prototypeType))
                    {
                        instanceType = prototypeType;
                        return true;
                    }
                }

                var constructed = constructorObject.ConstructSignatures
                    .Select(GetErasedConstructorInstanceType)
                    .Where(IsUsableInstanceofTarget)
                    .ToArray();
                if (constructed.Length > 0)
                {
                    instanceType = CombineFlowTypes(constructed);
                    return true;
                }

                break;

            case TypeParameterType { Constraint: not null } constrained:
                return TryGetInstanceofInstanceType(constrained.Constraint, out instanceType);

            case UnionType constructorUnion:
                var constructedParts = new List<TsType>(constructorUnion.Types.Count);
                foreach (var member in constructorUnion.Types)
                {
                    if (!TryGetInstanceofInstanceType(member, out var memberInstance))
                    {
                        instanceType = null!;
                        return false;
                    }

                    constructedParts.Add(memberInstance);
                }

                if (constructedParts.Count > 0)
                {
                    instanceType = CombineFlowTypes(constructedParts);
                    return true;
                }

                break;
        }

        instanceType = null!;
        return false;
    }

    private static TsType GetErasedConstructorInstanceType(ConstructorType constructor)
    {
        if (constructor.TypeParameters.Count == 0)
        {
            return constructor.InstanceType;
        }

        var substitutions = new Dictionary<object, TsType>(constructor.TypeParameters.Count);
        foreach (var parameter in constructor.TypeParameters)
        {
            substitutions[parameter.Identity] = PrimitiveType.Any;
        }

        return TypeRelations.Substitute(constructor.InstanceType, substitutions);
    }

    private static bool IsUsableInstanceofTarget(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            ErrorType or DeferredType => false,
            PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "unknown" or "never" } => false,
            TypeParameterType { Constraint: not null } constrained => IsUsableInstanceofTarget(constrained.Constraint),
            TypeParameterType => false,
            UnionType union => union.Types.Count > 0 && union.Types.All(IsUsableInstanceofTarget),
            IntersectionType intersection => intersection.Types.Count > 0 && intersection.Types.Any(IsUsableInstanceofTarget),
            _ => type.IsObjectLike,
        };
    }

    private static bool CanNarrowInstanceofFalseBranch(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            ObjectType obj => obj.Name is not null || obj.AliasDisplayName is not null ||
                obj.Properties.Count > 0 || obj.IndexSignatures.Count > 0 ||
                obj.CallSignatures.Count > 0 || obj.ConstructSignatures.Count > 0,
            ArrayType or TupleType or FunctionType => true,
            TypeParameterType { Constraint: not null } constrained => CanNarrowInstanceofFalseBranch(constrained.Constraint),
            _ => false,
        };
    }

    // Mirrors narrowTypeByInstanceof in the pinned typescript-go flow checker: keep the most
    // specific directly related union constituent in the true branch, and exclude constituents
    // derived from the instance type in the false branch. Class identity comes first so a base
    // class or an equally shaped class is not structurally misclassified as a subclass.
    private static TsType NarrowTypeForInstanceof(TsType rawType, TsType rawInstanceType, bool whenTrue)
    {
        var type = TypeRelations.Materialize(rawType);
        var instanceType = TypeRelations.Materialize(rawInstanceType);
        if (!IsUsableInstanceofTarget(instanceType) || type is ErrorType or DeferredType)
        {
            return type;
        }

        if (type is PrimitiveType { DisplayName: "never" })
        {
            return type;
        }

        if (type.IsAny)
        {
            if (!whenTrue || IsGlobalObjectOrFunctionInstance(instanceType))
            {
                return type;
            }

            return instanceType;
        }

        if (type is PrimitiveType { DisplayName: "unknown" })
        {
            return whenTrue ? instanceType : type;
        }

        if (type is UnionType union)
        {
            if (!whenTrue)
            {
                var remaining = new List<TsType>();
                foreach (var member in union.Types)
                {
                    var narrowedMember = NarrowTypeForInstanceof(member, instanceType, whenTrue: false);
                    if (!narrowedMember.IsNever)
                    {
                        remaining.Add(narrowedMember);
                    }
                }

                return CombineFlowTypes(remaining);
            }

            var matched = new List<TsType>();
            var parameterFallback = new List<TsType>();
            foreach (var member in union.Types)
            {
                if (member is UnionType)
                {
                    var narrowedMember = NarrowTypeForInstanceof(member, instanceType, whenTrue: true);
                    if (!narrowedMember.IsNever)
                    {
                        matched.Add(narrowedMember);
                    }

                    continue;
                }

                switch (GetInstanceofRelation(member, instanceType))
                {
                    case InstanceofRelation.MemberDerivedFromTarget:
                        matched.Add(member);
                        break;
                    case InstanceofRelation.TargetDerivedFromMember:
                    case InstanceofRelation.Equivalent:
                        matched.Add(instanceType);
                        break;
                    default:
                        if (member is TypeParameterType)
                        {
                            var narrowedMember = NarrowTypeForInstanceof(member, instanceType, whenTrue: true);
                            if (!narrowedMember.IsNever)
                            {
                                parameterFallback.Add(narrowedMember);
                            }
                        }

                        break;
                }
            }

            return matched.Count > 0
                ? CombineFlowTypes(matched)
                : parameterFallback.Count > 0
                    ? CombineFlowTypes(parameterFallback)
                    : PrimitiveType.Never;
        }

        if (type is TypeParameterType parameter)
        {
            if (parameter.Constraint is not null)
            {
                var narrowedConstraint = NarrowTypeForInstanceof(parameter.Constraint, instanceType, whenTrue);
                if (narrowedConstraint is PrimitiveType { IsNever: true })
                {
                    return PrimitiveType.Never;
                }

                return FlowTypesMatch(narrowedConstraint, parameter.Constraint)
                    ? type
                    : parameter.Narrow(narrowedConstraint);
            }

            return whenTrue ? new IntersectionType([type, instanceType]) : type;
        }

        var relation = GetInstanceofRelation(type, instanceType);
        if (!whenTrue)
        {
            return relation == InstanceofRelation.MemberDerivedFromTarget ? PrimitiveType.Never : type;
        }

        return relation switch
        {
            InstanceofRelation.MemberDerivedFromTarget => type,
            InstanceofRelation.TargetDerivedFromMember or InstanceofRelation.Equivalent => instanceType,
            _ => new IntersectionType([type, instanceType]),
        };
    }

    private enum InstanceofRelation
    {
        Unrelated,
        MemberDerivedFromTarget,
        TargetDerivedFromMember,
        Equivalent,
    }

    private static InstanceofRelation GetInstanceofRelation(TsType rawMember, TsType rawTarget)
    {
        var member = TypeRelations.Materialize(rawMember);
        var target = TypeRelations.Materialize(rawTarget);
        var memberBaseName = GetInstanceofBaseName(member);
        var targetBaseName = GetInstanceofBaseName(target);
        if (memberBaseName is not null &&
            string.Equals(memberBaseName, targetBaseName, StringComparison.Ordinal))
        {
            // Generic instantiations of the same class are all instances of that constructor.
            return InstanceofRelation.MemberDerivedFromTarget;
        }

        var memberToTarget = TypeRelations.IsAssignableTo(member, target);
        var targetToMember = TypeRelations.IsAssignableTo(target, member);
        if (memberToTarget && !targetToMember)
        {
            return InstanceofRelation.MemberDerivedFromTarget;
        }

        if (targetToMember && !memberToTarget)
        {
            return InstanceofRelation.TargetDerivedFromMember;
        }

        return memberToTarget ? InstanceofRelation.Equivalent : InstanceofRelation.Unrelated;
    }

    private static string? GetInstanceofBaseName(TsType type) =>
        TypeRelations.Materialize(type) switch
        {
            ObjectType { Name: { } name } => GetGenericBaseName(name),
            ObjectType { AliasDisplayName: { } alias } => GetGenericBaseName(alias),
            _ => null,
        };

    private static string GetGenericBaseName(string name)
    {
        var genericStart = name.IndexOf('<');
        return genericStart < 0 ? name : name[..genericStart];
    }

    private static bool IsGlobalObjectOrFunctionInstance(TsType type) =>
        TypeRelations.Materialize(type) is ObjectType { Name: "Object" or "Function" };

    private static TsType CombineFlowTypes(IReadOnlyList<TsType> types) => types.Count switch
    {
        0 => PrimitiveType.Never,
        1 => types[0],
        _ => new UnionType(types),
    };

    private void ApplySwitchCaseNarrowing(FlowState state, ExpressionSyntax discriminant, TsType caseValue, bool equal)
    {
        ApplyNarrowingToPath(
            state,
            discriminant,
            (type, keep) => NarrowTypeForEquality(type, caseValue, keep, loose: false),
            equal);
    }

    private bool TryEvalComparisonValue(ExpressionSyntax expression, out TsType value)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        switch (expression)
        {
            case LiteralExpressionSyntax literal:
                value = ResolveLiteral(literal);
                return true;
            case IdentifierExpressionSyntax identifier when identifier.Value == "undefined":
                value = PrimitiveType.Undefined;
                return true;
            case IdentifierExpressionSyntax identifier when identifier.Value == "null":
                value = PrimitiveType.Null;
                return true;
            case IdentifierExpressionSyntax identifier when TryLookupValueIncludingGlobals(identifier.Value, out var symbol) &&
                symbol.IsConst && symbol.VariableDeclaration?.Initializer is { } initializer:
                if (initializer is LiteralExpressionSyntax literalInitializer)
                {
                    value = ResolveLiteral(literalInitializer);
                    return true;
                }

                break;
        }

        value = PrimitiveType.Any;
        return false;
    }

    private static bool TryUnwrapTypeof(ExpressionSyntax expression, out ExpressionSyntax operand)
    {
        if (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            return TryUnwrapTypeof(parenthesized.Expression, out operand);
        }

        if (expression is PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.TypeOfKeyword } typeOf)
        {
            operand = typeOf.Operand;
            return true;
        }

        operand = expression;
        return false;
    }

    private static bool TryGetTypeofLiteral(ExpressionSyntax expression, out string kind)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is LiteralExpressionSyntax { Kind: SyntaxKind.StringLiteralExpression } literal)
        {
            kind = TypeOperations.Unquote(literal.Text ?? string.Empty);
            return true;
        }

        kind = string.Empty;
        return false;
    }

    private void ApplyNarrowingToPath(
        FlowState state,
        ExpressionSyntax expression,
        Func<TsType, bool, TsType> narrow,
        bool truthy)
    {
        if (TryGetStructuralFlowPath(expression, out var path) && path is { Root: not null } targetPath)
        {
            NarrowFlowPath(state, targetPath, type => narrow(type, truthy));
            return;
        }

        if (TryGetDiscriminantTarget(expression, out var discriminantPath))
        {
            NarrowByDiscriminant(state, discriminantPath, type => narrow(type, truthy));
        }
    }

    private void NarrowFlowPath(FlowState state, FlowPath path, Func<TsType, TsType> narrow)
    {
        if (path.Property is null)
        {
            var current = GetFlowType(state, path.Root);
            if (StrictNullChecks &&
                state.Assigned.TryGetValue(path.Root, out var assigned) &&
                !assigned &&
                !ContainsUndefined(narrow(AddOptionalUndefined(current))))
            {
                state.Assigned[path.Root] = true;
            }

            var narrowed = narrow(current);
            SetFlowType(state, path.Root, narrowed);
            PropagateDestructuredBindingAliasNarrowing(state, path.Root, narrowed);
            return;
        }

        var rootType = state.Narrowed.TryGetValue(path.Root, out var narrowedRoot) ? narrowedRoot : path.Root.Type;
        var effectiveRootType = TypeRelations.Materialize(rootType);
        if (effectiveRootType is TypeParameterType { Constraint: not null } parameterRoot)
        {
            effectiveRootType = TypeRelations.Materialize(parameterRoot.Constraint);
        }

        if (effectiveRootType is UnionType rootUnion)
        {
            var kept = new List<TsType>();
            var narrowedPaths = new List<TsType>();
            foreach (var constituent in FlattenUnionMembers(rootUnion))
            {
                var propertyType = GetPropertyPathTypeForNarrowing(constituent, path.Property, out var hasProperty);
                if (!hasProperty)
                {
                    if (path.Property.Contains(FlowPathSeparator))
                    {
                        return;
                    }

                    var missingNarrowed = narrow(PrimitiveType.Undefined);
                    if (missingNarrowed is not PrimitiveType { IsNever: true })
                    {
                        kept.Add(constituent);
                        narrowedPaths.Add(missingNarrowed);
                    }

                    continue;
                }

                var narrowedProperty = narrow(propertyType);
                if (narrowedProperty is not PrimitiveType { IsNever: true })
                {
                    kept.Add(constituent);
                    narrowedPaths.Add(narrowedProperty);
                }
            }

            TsType result = kept.Count switch
            {
                0 => PrimitiveType.Never,
                1 => kept[0],
                _ => new UnionType(kept),
            };
            SetFlowType(state, path.Root, result);
            if (narrowedPaths.Count > 0)
            {
                state.Paths[path] = narrowedPaths.Count == 1
                    ? narrowedPaths[0]
                    : new UnionType(narrowedPaths);
            }
            else
            {
                state.Paths[path] = PrimitiveType.Never;
            }

            return;
        }

        if (effectiveRootType is DeferredType)
        {
            return;
        }

        TsType currentPathType;
        bool exists;
        if (state.Paths.TryGetValue(path, out var narrowedPath))
        {
            currentPathType = narrowedPath;
            exists = true;
        }
        else
        {
            currentPathType = GetPropertyPathTypeForNarrowing(effectiveRootType, path.Property, out exists);
        }
        if (!exists && rootType is not UnionType)
        {
            currentPathType = PrimitiveType.Undefined;
        }

        var nextPathType = narrow(currentPathType);
        if (nextPathType is PrimitiveType { IsNever: true } && rootType is PrimitiveType { IsAny: true })
        {
            return;
        }

        state.Paths[path] = nextPathType;
    }

    private void NarrowByDiscriminant(FlowState state, FlowPath path, Func<TsType, TsType> narrow)
    {
        NarrowFlowPath(state, path, narrow);
    }

    private DestructuredBindingGroup? CreateDestructuredBindingGroup(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type is UnionType && FlattenUnionMembers(type).Skip(1).Any()
            ? new DestructuredBindingGroup(type)
            : null;
    }

    private void RegisterDestructuredBindingAlias(
        DestructuredBindingGroup? group,
        ValueSymbol symbol,
        string propertyPath,
        bool isConst)
    {
        if (group is null)
        {
            return;
        }

        var alias = new DestructuredBindingAlias(group, symbol, propertyPath, isConst);
        group.Aliases.Add(alias);
        _destructuredBindingAliases[symbol] = alias;
    }

    private void RecordNarrowingConditionAlias(ValueSymbol symbol, ExpressionSyntax? initializer, bool isConst)
    {
        if (!isConst || initializer is null || !IsNarrowingConditionAliasExpression(initializer))
        {
            return;
        }

        _narrowingConditionAliases[symbol] = initializer;
    }

    private static bool IsNarrowingConditionAliasExpression(ExpressionSyntax expression)
    {
        expression = UnwrapParentheses(expression);
        return expression switch
        {
            IdentifierExpressionSyntax => true,
            PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.ExclamationToken } negated =>
                IsNarrowingConditionAliasExpression(negated.Operand),
            BinaryExpressionSyntax binary when binary.OperatorToken is
                SyntaxKind.AmpersandAmpersandToken or SyntaxKind.BarBarToken =>
                IsNarrowingConditionAliasExpression(binary.Left) &&
                IsNarrowingConditionAliasExpression(binary.Right),
            _ => false,
        };
    }

    private void PropagateDestructuredBindingAliasNarrowing(
        FlowState state,
        ValueSymbol sourceSymbol,
        TsType narrowedType)
    {
        if (!_destructuredBindingAliases.TryGetValue(sourceSymbol, out var sourceAlias) ||
            !sourceAlias.IsConst)
        {
            return;
        }

        var branches = FlattenUnionMembers(sourceAlias.Group.SourceType).ToArray();
        if (branches.Length < 2)
        {
            return;
        }

        var keptBranches = new List<TsType>();
        foreach (var branch in branches)
        {
            var branchPathType = GetPropertyPathTypeForNarrowing(branch, sourceAlias.PropertyPath, out var exists);
            if (exists && FlowTypesOverlap(branchPathType, narrowedType))
            {
                keptBranches.Add(branch);
            }
        }

        if (keptBranches.Count == 0 || keptBranches.Count == branches.Length)
        {
            return;
        }

        foreach (var alias in sourceAlias.Group.Aliases)
        {
            if (!alias.IsConst || ReferenceEquals(alias.Symbol, sourceSymbol))
            {
                continue;
            }

            var narrowedParts = new List<TsType>();
            foreach (var branch in keptBranches)
            {
                var part = GetPropertyPathTypeForNarrowing(branch, alias.PropertyPath, out var exists);
                if (exists)
                {
                    narrowedParts.Add(part);
                }
            }

            var aliasType = narrowedParts.Count == 0
                ? PrimitiveType.Never
                : narrowedParts.Count == 1
                    ? narrowedParts[0]
                    : new UnionType(narrowedParts);
            SetFlowType(state, alias.Symbol, aliasType);
        }
    }

    private static bool FlowTypesOverlap(TsType rawLeft, TsType rawRight)
    {
        var left = TypeRelations.Materialize(rawLeft);
        var right = TypeRelations.Materialize(rawRight);
        if (left.IsAny || right.IsAny ||
            left is PrimitiveType { DisplayName: "unknown" } ||
            right is PrimitiveType { DisplayName: "unknown" })
        {
            return true;
        }

        if (left is UnionType leftUnion)
        {
            return leftUnion.Types.Any(member => FlowTypesOverlap(member, right));
        }

        if (right is UnionType rightUnion)
        {
            return rightUnion.Types.Any(member => FlowTypesOverlap(left, member));
        }

        return TypeRelations.IsAssignableTo(left, right) || TypeRelations.IsAssignableTo(right, left);
    }

    private TsType GetPropertyTypeForNarrowing(TsType type, string propertyName, out bool exists)
    {
        type = TypeRelations.Materialize(type);
        switch (type)
        {
            case ObjectType obj:
                var property = obj.Properties.FirstOrDefault(item => item.Name == propertyName);
                if (property is not null)
                {
                    exists = true;
                    return property.IsOptional ? new UnionType([property.Type, PrimitiveType.Undefined]) : property.Type;
                }

                if (obj.GetIndexValueType(PrimitiveType.String) is { } indexType)
                {
                    exists = true;
                    return indexType;
                }

                exists = false;
                return PrimitiveType.Undefined;
            case TypeParameterType { Constraint: not null } parameter:
                return GetPropertyTypeForNarrowing(parameter.Constraint, propertyName, out exists);
            case ArrayType array when propertyName == "length":
                exists = true;
                return PrimitiveType.Number;
            case ArrayType array:
                exists = true;
                return PrimitiveType.Any;
            case TupleType tuple when propertyName == "length":
                exists = true;
                return tuple.OptionalElements is null &&
                    (tuple.ElementTypes.Count == 0 || tuple.ElementTypes[^1] is not ArrayType)
                    ? NumericLiteralType(tuple.ElementTypes.Count)
                    : PrimitiveType.Number;
            case TupleType tuple:
                if (int.TryParse(propertyName, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var position) &&
                    position >= 0 && position < tuple.ElementTypes.Count)
                {
                    exists = true;
                    return tuple.ElementTypes[position];
                }

                exists = true;
                return tuple.ElementTypes.Count == 0 ? PrimitiveType.Undefined : new UnionType(tuple.ElementTypes);
            case PrimitiveType { IsAny: true }:
                exists = true;
                return PrimitiveType.Any;
            case PrimitiveType { DisplayName: "string" } when propertyName == "length":
                exists = true;
                return PrimitiveType.Number;
            case PrimitiveType { DisplayName: "string" }:
                exists = true;
                return PrimitiveType.Any;
            case PrimitiveType { DisplayName: "null" or "undefined" }:
                exists = false;
                return PrimitiveType.Undefined;
            case IntersectionType intersection:
                var intersectionParts = new List<TsType>();
                foreach (var member in intersection.Types)
                {
                    var memberType = GetPropertyTypeForNarrowing(member, propertyName, out var memberHasProperty);
                    if (memberHasProperty)
                    {
                        intersectionParts.Add(memberType);
                    }
                }

                exists = intersectionParts.Count > 0;
                if (!exists)
                {
                    return PrimitiveType.Undefined;
                }

                var meaningfulParts = intersectionParts
                    .Where(static member => TypeRelations.Materialize(member) is not PrimitiveType { DisplayName: "unknown" })
                    .ToArray();
                if (meaningfulParts.Length == 0)
                {
                    return PrimitiveType.Unknown;
                }

                if (meaningfulParts.Any(static member => TypeRelations.Materialize(member).IsAny))
                {
                    return PrimitiveType.Any;
                }

                return meaningfulParts.Length == 1
                    ? meaningfulParts[0]
                    : meaningfulParts.All(member => FlowTypesMatch(member, meaningfulParts[0]))
                        ? meaningfulParts[0]
                        : new IntersectionType(meaningfulParts);
            case UnionType union:
                var parts = new List<TsType>();
                var sawProperty = false;
                foreach (var member in union.Types)
                {
                    if (member is PrimitiveType { DisplayName: "null" or "undefined" })
                    {
                        continue;
                    }

                    var memberType = GetPropertyTypeForNarrowing(member, propertyName, out var memberHasProperty);
                    if (memberHasProperty)
                    {
                        sawProperty = true;
                        parts.Add(memberType);
                    }
                }

                exists = sawProperty;
                return sawProperty ? new UnionType(parts) : PrimitiveType.Undefined;
            default:
                exists = false;
                return PrimitiveType.Undefined;
        }
    }

    private TsType GetPropertyPathTypeForNarrowing(TsType type, string propertyPath, out bool exists)
    {
        if (!propertyPath.Contains(FlowPathSeparator))
        {
            return GetPropertyTypeForNarrowing(type, propertyPath, out exists);
        }

        var current = type;
        foreach (var segment in propertyPath.Split(FlowPathSeparator))
        {
            current = GetPropertyTypeForNarrowing(current, segment, out var segmentExists);
            if (!segmentExists)
            {
                exists = false;
                return PrimitiveType.Undefined;
            }
        }

        exists = true;
        return current;
    }

    private void ApplyInNarrowing(FlowState state, BinaryExpressionSyntax binary, bool whenTrue)
    {
        if (!TryEvalPropertyKey(binary.Left, out var propertyName) ||
            !TryGetStructuralFlowPath(binary.Right, out var path) ||
            path.Root is null)
        {
            return;
        }

        if (path.Property is null)
        {
            SetFlowType(state, path.Root, NarrowTypeForIn(GetFlowType(state, path.Root), propertyName, whenTrue));
            return;
        }

        NarrowFlowPath(state, path, type => NarrowTypeForIn(type, propertyName, whenTrue));
    }

    private static TsType NarrowTypeForIn(TsType rawType, string propertyName, bool whenTrue)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "unknown" } or DeferredType)
        {
            return type;
        }

        if (type is TypeParameterType { Constraint: not null } constrained)
        {
            var narrowedConstraint = NarrowTypeForIn(constrained.Constraint, propertyName, whenTrue);
            return narrowedConstraint is PrimitiveType { IsNever: true }
                ? PrimitiveType.Never
                : constrained.Narrow(narrowedConstraint);
        }

        if (type is UnionType union)
        {
            var kept = union.Types
                .Select(member => (Member: member, Narrowed: NarrowTypeForIn(member, propertyName, whenTrue)))
                .Where(pair => pair.Narrowed is not PrimitiveType { IsNever: true })
                .Select(static pair => pair.Narrowed)
                .ToArray();
            return kept.Length == 0 ? PrimitiveType.Never : kept.Length == 1 ? kept[0] : new UnionType(kept);
        }

        if (type is not ObjectType obj)
        {
            return whenTrue ? PrimitiveType.Never : type;
        }

        var property = obj.Properties.FirstOrDefault(candidate => candidate.Name == propertyName);
        var hasProperty = property is not null || obj.GetIndexValueType(PrimitiveType.String) is not null;
        if (whenTrue)
        {
            return hasProperty ? type : PrimitiveType.Never;
        }

        return property is { IsOptional: false } ? PrimitiveType.Never : type;
    }

    private bool TryGetTypePredicateCall(FlowState state, CallExpressionSyntax call, out ExpressionSyntax argument, out TsType assertedType)
    {
        argument = null!;
        assertedType = null!;
        if (call.Arguments.Count == 0)
        {
            return false;
        }

        TsType? calleeType = null;
        if (call.Expression is IdentifierExpressionSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out var symbol))
        {
            if (!symbol.IsTypeResolved)
            {
                ResolveValueSymbolType(symbol, topLevel: false);
            }

            calleeType = symbol.Type;
        }
        else
        {
            _diagnosticSuppressionDepth++;
            try
            {
                calleeType = CheckExpression(call.Expression);
            }
            finally
            {
                _diagnosticSuppressionDepth--;
            }
        }

        var materializedCallee = TypeRelations.Materialize(calleeType);
        var function = materializedCallee switch
        {
            FunctionType { TypePredicate: not null } direct => direct,
            ObjectType { CallSignatures.Count: > 0 } callable => callable.CallSignatures.FirstOrDefault(static signature => signature.TypePredicate is not null),
            _ => null,
        };
        if (function?.TypePredicate is not { } predicate)
        {
            return false;
        }

        argument = call.Arguments[0];
        var asserted = predicate.AssertedType;
        if (function.TypeParameters.Count > 0)
        {
            var argumentTypes = new TsType[call.Arguments.Count];
            for (var i = 0; i < call.Arguments.Count; i++)
            {
                argumentTypes[i] = ResolveFlowExpressionType(state, call.Arguments[i]);
            }

            var mapping = BindGenericParameters(function.TypeParameters, [], function.Parameters, argumentTypes);
            asserted = TypeRelations.Substitute(asserted, mapping);
        }

        assertedType = TypeRelations.Materialize(asserted);
        return true;
    }

    private TsType ResolveFlowExpressionType(FlowState state, ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (TryGetStructuralFlowPath(expression, out var path) && path.Root is not null)
        {
            var type = GetFlowType(state, path.Root);
            if (path.Property is null)
            {
                return type;
            }

            var propertyType = GetPropertyPathTypeForNarrowing(type, path.Property, out var exists);
            return exists ? propertyType : PrimitiveType.Any;
        }

        return PrimitiveType.Any;
    }

    private static TsType NarrowTypeForTypePredicate(TsType type, TsType assertedType, bool whenTrue)
    {
        type = TypeRelations.Materialize(type);
        assertedType = TypeRelations.Materialize(assertedType);
        if (whenTrue)
        {
            if (type is TypeParameterType)
            {
                return assertedType;
            }

            if (type is UnionType union)
            {
                var kept = FlattenUnionMembers(union).Where(member => TypeRelations.IsAssignableTo(member, assertedType)).ToArray();
                return kept.Length == 0 ? PrimitiveType.Never : kept.Length == 1 ? kept[0] : new UnionType(kept);
            }

            return assertedType;
        }

        if (type is PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "unknown" } or DeferredType)
        {
            return type;
        }

        if (type is TypeParameterType { Constraint: not null } parameter)
        {
            var remaining = ExcludeAssignable(parameter.Constraint, assertedType);
            return remaining is PrimitiveType { IsNever: true } ? PrimitiveType.Never : parameter.Narrow(remaining);
        }

        return ExcludeAssignable(type, assertedType);
    }

    private static TsType ExcludeAssignable(TsType type, TsType excluded)
    {
        type = TypeRelations.Materialize(type);
        excluded = TypeRelations.Materialize(excluded);
        if (type is TypeParameterType { Constraint: not null } parameter)
        {
            return ExcludeAssignable(parameter.Constraint, excluded);
        }

        if (type is UnionType union)
        {
            var kept = FlattenUnionMembers(union)
                .Where(member => !TypeRelations.IsAssignableTo(member, excluded))
                .ToArray();
            return kept.Length == 0 ? PrimitiveType.Never : kept.Length == 1 ? kept[0] : new UnionType(kept);
        }

        return TypeRelations.IsAssignableTo(type, excluded) ? PrimitiveType.Never : type;
    }

    private static IEnumerable<TsType> FlattenUnionMembers(TsType rawType, int depth = 0)
    {
        var type = TypeRelations.Materialize(rawType);
        if (type is UnionType union && depth < 32)
        {
            foreach (var member in union.Types)
            {
                foreach (var flattened in FlattenUnionMembers(member, depth + 1))
                {
                    yield return flattened;
                }
            }

            yield break;
        }

        yield return type;
    }

    private bool TryEvalPropertyKey(ExpressionSyntax expression, out string name)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (TryEvalComparisonValue(expression, out var value) && TypeOperations.TryGetLiteralKey(value, out name))
        {
            return true;
        }

        name = string.Empty;
        return false;
    }

    private TsType NarrowTypeForTypeof(TsType type, string kind, bool keep)
    {
        type = TypeRelations.Materialize(type);
        if (type is PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "unknown" } || type is DeferredType)
        {
            return type;
        }

        if (type is UnionType union)
        {
            var kept = union.Types
                .Select(member => NarrowTypeForTypeof(member, kind, keep))
                .Where(static member => member is not PrimitiveType { IsNever: true })
                .ToArray();
            return kept.Length switch
            {
                0 => PrimitiveType.Never,
                1 => kept[0],
                _ => new UnionType(kept),
            };
        }

        if (type is TypeParameterType parameter && parameter.Constraint is not null)
        {
            var narrowed = NarrowTypeForTypeof(parameter.Constraint, kind, keep);
            return narrowed is PrimitiveType { IsNever: true } ? PrimitiveType.Never : parameter.Narrow(narrowed);
        }

        var matches = MatchesTypeofKind(type, kind);
        if (keep)
        {
            return matches ? type : PrimitiveType.Never;
        }

        return matches ? PrimitiveType.Never : type;
    }

    private static bool MatchesTypeofKind(TsType type, string kind)
    {
        type = TypeRelations.Materialize(type);
        return kind switch
        {
            "string" => type is PrimitiveType { DisplayName: "string" } or LiteralType { BaseType.DisplayName: "string" },
            "number" => type is PrimitiveType { DisplayName: "number" } or LiteralType { BaseType.DisplayName: "number" } or EnumType { IsNumeric: true },
            "boolean" => type is PrimitiveType { DisplayName: "boolean" } or LiteralType { BaseType.DisplayName: "boolean" },
            "undefined" => type is PrimitiveType { DisplayName: "undefined" },
            "bigint" => type is PrimitiveType { DisplayName: "bigint" },
            "symbol" => type is PrimitiveType { DisplayName: "symbol" },
            "function" => type is FunctionType or ConstructorType or ObjectType { CallSignatures.Count: > 0 },
            "object" => type is ObjectType or ArrayType or TupleType or EnumType,
            _ => false,
        };
    }

    private TsType NarrowTypeForTruthy(TsType type, bool truthy)
    {
        type = TypeRelations.Materialize(type);
        if (type is PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "unknown" } || type is DeferredType)
        {
            return type;
        }

        if (type is UnionType union)
        {
            var kept = union.Types.Where(member => truthy ? CanBeTruthy(member) : CanBeFalsy(member)).ToArray();
            if (kept.Length == 0)
            {
                return PrimitiveType.Never;
            }

            return kept.Length == union.Types.Count
                ? type
                : kept.Length == 1 ? kept[0] : new UnionType(kept);
        }

        if (type is TypeParameterType parameter && parameter.Constraint is not null)
        {
            var narrowed = NarrowTypeForTruthy(parameter.Constraint, truthy);
            return narrowed is PrimitiveType { IsNever: true } ? PrimitiveType.Never : parameter.Narrow(narrowed);
        }

        if (truthy)
        {
            return CanBeTruthy(type) ? type : PrimitiveType.Never;
        }

        return CanBeFalsy(type) ? type : PrimitiveType.Never;
    }

    private static bool CanBeTruthy(TsType type) => TypeRelations.Materialize(type) switch
    {
        PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "unknown" } => true,
        PrimitiveType { DisplayName: "null" or "undefined" } => false,
        PrimitiveType { DisplayName: "boolean" or "string" or "number" or "bigint" or "symbol" } => true,
        LiteralType literal => literal.BaseType.DisplayName switch
        {
            "boolean" => literal.Value == "true",
            "string" => TypeOperations.Unquote(literal.Value).Length > 0,
            "number" => !double.TryParse(literal.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) || number != 0,
            _ => true,
        },
        UnionType union => union.Types.Any(CanBeTruthy),
        TypeParameterType parameter => parameter.Constraint is null || CanBeTruthy(parameter.Constraint),
        DeferredType => true,
        _ => true,
    };

    private static bool CanBeFalsy(TsType type) => TypeRelations.Materialize(type) switch
    {
        PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "unknown" } => true,
        PrimitiveType { DisplayName: "null" or "undefined" } => true,
        PrimitiveType { DisplayName: "boolean" or "string" or "number" or "bigint" or "symbol" } => true,
        LiteralType literal => literal.BaseType.DisplayName switch
        {
            "boolean" => literal.Value == "false",
            "string" => TypeOperations.Unquote(literal.Value).Length == 0,
            "number" => double.TryParse(literal.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) && number == 0,
            _ => false,
        },
        UnionType union => union.Types.Any(CanBeFalsy),
        TypeParameterType parameter => parameter.Constraint is null || CanBeFalsy(parameter.Constraint),
        DeferredType => true,
        _ => false,
    };

    private TsType NarrowTypeForEquality(TsType type, TsType literal, bool equal, bool loose)
    {
        type = TypeRelations.Materialize(type);
        literal = TypeRelations.Materialize(literal);
        if (type is PrimitiveType { IsAny: true } or PrimitiveType { DisplayName: "unknown" } || type is DeferredType)
        {
            return type;
        }

        if (type is UnionType union)
        {
            var kept = new List<TsType>();
            foreach (var member in union.Types)
            {
                var narrowedMember = NarrowTypeForEquality(member, literal, equal, loose);
                if (narrowedMember is not PrimitiveType { IsNever: true })
                {
                    kept.Add(narrowedMember);
                }
            }

            return kept.Count == 0 ? PrimitiveType.Never : kept.Count == 1 ? kept[0] : new UnionType(kept);
        }

        if (type is TypeParameterType { Constraint: not null } constrainedParameter)
        {
            var narrowedConstraint = NarrowTypeForEquality(constrainedParameter.Constraint, literal, equal, loose);
            return narrowedConstraint is PrimitiveType { IsNever: true }
                ? PrimitiveType.Never
                : constrainedParameter.Narrow(narrowedConstraint);
        }

        var looseNullish = loose && literal is PrimitiveType { DisplayName: "null" or "undefined" };
        var strictNullish = IsNullishType(literal);
        if (type is PrimitiveType { DisplayName: "null" or "undefined" } nullishType)
        {
            var matches = looseNullish || strictNullish && nullishType.DisplayName == literal.DisplayName;
            return matches == equal ? type : PrimitiveType.Never;
        }

        if (looseNullish || strictNullish)
        {
            return equal ? PrimitiveType.Never : type;
        }

        if (type is EnumType enumType)
        {
            if (literal is LiteralType { BaseType.DisplayName: "number" } numberLiteral &&
                double.TryParse(numberLiteral.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number))
            {
                return !enumType.ContainsNumber(number) && equal ? PrimitiveType.Never : type;
            }

            return type;
        }

        if (type is LiteralType typeLiteral)
        {
            var matches = literal is LiteralType other &&
                typeLiteral.BaseType.DisplayName == other.BaseType.DisplayName &&
                typeLiteral.Value == other.Value;
            return matches == equal ? type : PrimitiveType.Never;
        }

        var comparable = IsComparableForNarrowing(type, literal);
        if (!comparable)
        {
            return equal ? PrimitiveType.Never : type;
        }

        return type;
    }

    private static bool IsNullishType(TsType type) =>
        TypeRelations.Materialize(type) is PrimitiveType { DisplayName: "null" or "undefined" };

    private static bool IsComparableForNarrowing(TsType type, TsType literal)
    {
        type = TypeRelations.Materialize(type);
        literal = TypeRelations.Materialize(literal);
        if (type is EnumType enumType && literal is LiteralType { BaseType.DisplayName: "number" } numberLiteral)
        {
            return double.TryParse(numberLiteral.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) &&
                enumType.ContainsNumber(value);
        }

        if (type is UnionType union)
        {
            return union.Types.Any(member => IsComparableForNarrowing(member, literal));
        }

        if (literal is UnionType literalUnion)
        {
            return literalUnion.Types.Any(member => IsComparableForNarrowing(type, member));
        }

        if (type is LiteralType leftLiteral && literal is LiteralType rightLiteral)
        {
            return leftLiteral.BaseType.DisplayName == rightLiteral.BaseType.DisplayName && leftLiteral.Value == rightLiteral.Value;
        }

        if (literal is LiteralType literalType && type is PrimitiveType primitive)
        {
            return literalType.BaseType.DisplayName == primitive.DisplayName;
        }

        return TypeRelations.AreComparable(type, literal);
    }

    private bool TryGetFlowPath(ExpressionSyntax expression, out FlowPath path)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (TryGetOptionalAccessFlowPath(expression, out path))
        {
            return true;
        }

        return TryGetStructuralFlowPath(expression, out path);
    }

    private bool TryGetStructuralFlowPath(ExpressionSyntax expression, out FlowPath path)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is IdentifierExpressionSyntax identifier && TryLookupValueIncludingGlobals(identifier.Value, out var symbol))
        {
            path = new FlowPath(symbol, null);
            return true;
        }

        if (expression is AssignmentExpressionSyntax { Left: IdentifierExpressionSyntax assignedIdentifier } &&
            TryLookupValueIncludingGlobals(assignedIdentifier.Value, out var assignedSymbol))
        {
            path = new FlowPath(assignedSymbol, null);
            return true;
        }

        if (expression is ThisExpressionSyntax && TryGetThisFlowSymbol() is { } thisSymbol)
        {
            path = new FlowPath(thisSymbol, null);
            return true;
        }

        if (expression is PropertyAccessExpressionSyntax access &&
            TryGetStructuralFlowPath(access.Expression, out var accessRoot) &&
            accessRoot.Root is not null)
        {
            path = new FlowPath(accessRoot.Root, AppendFlowPathProperty(accessRoot.Property, access.Name.Value));
            return true;
        }

        if (expression is ElementAccessExpressionSyntax element &&
            TryEvalPropertyKey(element.ArgumentExpression, out var propertyName) &&
            TryGetStructuralFlowPath(element.Expression, out var elementRoot) &&
            elementRoot.Root is not null)
        {
            path = new FlowPath(elementRoot.Root, AppendFlowPathProperty(elementRoot.Property, propertyName));
            return true;
        }

        path = default;
        return false;
    }

    private bool TryGetOptionalAccessFlowPath(ExpressionSyntax expression, out FlowPath path)
    {
        if (!StrictNullChecks ||
            expression is not (PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax) ||
            !IsOptionalChainParticipant(expression))
        {
            path = default;
            return false;
        }

        TsType? memberType;
        if (expression is PropertyAccessExpressionSyntax access)
        {
            var receiverType = GetOptionalAccessReceiverType(access.Expression);
            if (!TryResolveOptionalPropertyType(receiverType, access.Name.Value, out memberType))
            {
                path = default;
                return false;
            }
        }
        else
        {
            var element = (ElementAccessExpressionSyntax)expression;
            var receiverType = GetOptionalAccessReceiverType(element.Expression);
            var indexType = GetOptionalAccessReceiverType(element.ArgumentExpression);
            if (!TryResolveOptionalElementType(receiverType, indexType, out memberType))
            {
                path = default;
                return false;
            }
        }

        // Checker.CheckPropertyAccess consults FlowState.Paths before resolving a member on
        // a nullish union. Publish the short-circuited result under a private path so the
        // normal lookup path continues to be used for every non-optional access.
        path = new FlowPath(_optionalFlowSymbol, OptionalFlowPathProperty);
        _flow.Paths[path] = memberType!;
        return true;
    }

    private static bool IsOptionalChainParticipant(ExpressionSyntax expression) => expression switch
    {
        PropertyAccessExpressionSyntax access => access.IsOptional || IsOptionalChainParticipant(access.Expression),
        ElementAccessExpressionSyntax element => element.IsOptional || IsOptionalChainParticipant(element.Expression),
        CallExpressionSyntax call => call.IsOptional || IsOptionalChainParticipant(call.Expression),
        InstantiationExpressionSyntax instantiation => IsOptionalChainParticipant(instantiation.Expression),
        _ => false,
    };

    private TsType GetOptionalAccessReceiverType(ExpressionSyntax expression)
    {
        expression = UnwrapParentheses(expression);
        if (expression is IdentifierExpressionSyntax identifier &&
            TryLookupValueIncludingGlobals(identifier.Value, out var symbol))
        {
            if (!symbol.IsTypeResolved)
            {
                ResolveValueSymbolType(symbol, topLevel: false);
            }

            return GetFlowType(symbol);
        }

        if (expression is ThisExpressionSyntax)
        {
            return _currentThisType ?? PrimitiveType.Any;
        }

        var previousFlow = _flow;
        _flow = previousFlow.Clone();
        _diagnosticSuppressionDepth++;
        try
        {
            return CheckExpression(expression);
        }
        finally
        {
            _diagnosticSuppressionDepth--;
            _flow = previousFlow;
        }
    }

    private bool TryResolveOptionalPropertyType(TsType receiverType, string propertyName, out TsType result)
    {
        if (!TryCollectOptionalReceiverMembers(receiverType, out var members, out var shortCircuits, out var immediateResult))
        {
            result = null!;
            return false;
        }

        if (immediateResult is not null)
        {
            result = immediateResult;
            return true;
        }

        if (shortCircuits && members.Count == 0)
        {
            result = PrimitiveType.Undefined;
            return true;
        }

        if (!shortCircuits)
        {
            result = null!;
            return false;
        }

        var propertyTypes = new List<TsType>(members.Count);
        foreach (var member in members)
        {
            if (!TryGetPropertyType(member, propertyName, out var propertyType))
            {
                result = null!;
                return false;
            }

            propertyTypes.Add(propertyType);
        }

        result = AddOptionalUndefined(CombineFlowTypes(propertyTypes));
        return true;
    }

    private bool TryResolveOptionalElementType(TsType receiverType, TsType indexType, out TsType result)
    {
        if (!TryCollectOptionalReceiverMembers(receiverType, out var members, out var shortCircuits, out var immediateResult))
        {
            result = null!;
            return false;
        }

        if (immediateResult is not null)
        {
            result = immediateResult;
            return true;
        }

        if (shortCircuits && members.Count == 0)
        {
            result = PrimitiveType.Undefined;
            return true;
        }

        if (!shortCircuits)
        {
            result = null!;
            return false;
        }

        var elementTypes = members.Select(member => ResolveElementAccessType(member, indexType)).ToArray();
        result = AddOptionalUndefined(CombineFlowTypes(elementTypes));
        return true;
    }

    private static bool TryCollectOptionalReceiverMembers(
        TsType rawType,
        out List<TsType> members,
        out bool canShortCircuit,
        out TsType? immediateResult)
    {
        members = [];
        canShortCircuit = false;
        immediateResult = null;
        return CollectOptionalReceiverMembers(rawType, members, ref canShortCircuit, ref immediateResult);
    }

    private static bool CollectOptionalReceiverMembers(
        TsType rawType,
        List<TsType> members,
        ref bool canShortCircuit,
        ref TsType? immediateResult)
    {
        var type = TypeRelations.Materialize(rawType);
        switch (type)
        {
            case PrimitiveType { DisplayName: "null" or "undefined" }:
                canShortCircuit = true;
                return true;
            case UnionType union:
                foreach (var member in union.Types)
                {
                    if (!CollectOptionalReceiverMembers(member, members, ref canShortCircuit, ref immediateResult))
                    {
                        return false;
                    }
                }

                return true;
            case TypeParameterType { Constraint: not null } parameter:
                return CollectOptionalReceiverMembers(parameter.Constraint, members, ref canShortCircuit, ref immediateResult);
            case ErrorType:
                immediateResult = type;
                return true;
            case PrimitiveType { IsAny: true }:
                immediateResult = PrimitiveType.Any;
                return true;
            case PrimitiveType { DisplayName: "unknown" }:
                return false;
            default:
                members.Add(type);
                return true;
        }
    }

    private static TsType AddOptionalUndefined(TsType type)
    {
        type = TypeRelations.Materialize(type);
        if (type is PrimitiveType { DisplayName: "undefined" or "never" } || ContainsUndefined(type))
        {
            return type;
        }

        return new UnionType([type, PrimitiveType.Undefined]);
    }

    private static bool ContainsUndefined(TsType rawType)
    {
        var type = TypeRelations.Materialize(rawType);
        return type switch
        {
            PrimitiveType { DisplayName: "undefined" } => true,
            UnionType union => union.Types.Any(ContainsUndefined),
            TypeParameterType { Constraint: not null } parameter => ContainsUndefined(parameter.Constraint),
            _ => false,
        };
    }

    private ValueSymbol? TryGetThisFlowSymbol()
    {
        if (_currentThisType is null)
        {
            return null;
        }

        if (!_flowThisSymbols.TryGetValue(_currentThisType, out var symbol))
        {
            symbol = new ValueSymbol("this", default)
            {
                Type = _currentThisType,
                IsTypeResolved = true,
            };
            _flowThisSymbols[_currentThisType] = symbol;
        }

        return symbol;
    }

    private static string AppendFlowPathProperty(string? existing, string property) =>
        existing is null ? property : existing + FlowPathSeparator + property;

    private bool TryGetDiscriminantTarget(ExpressionSyntax expression, out FlowPath path)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        if (expression is PropertyAccessExpressionSyntax access &&
            (UnwrapParentheses(access.Expression) is AssignmentExpressionSyntax { Left: IdentifierExpressionSyntax } || UnwrapParentheses(access.Expression) is IdentifierExpressionSyntax) &&
            TryGetStructuralFlowPath(access, out path) && path.Property is not null)
        {
            return true;
        }

        if (expression is ElementAccessExpressionSyntax element &&
            (UnwrapParentheses(element.Expression) is AssignmentExpressionSyntax { Left: IdentifierExpressionSyntax } || UnwrapParentheses(element.Expression) is IdentifierExpressionSyntax) &&
            TryGetStructuralFlowPath(element, out path) && path.Property is not null)
        {
            return true;
        }

        path = default;
        return false;
    }

    private static ExpressionSyntax UnwrapParentheses(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression;
    }
}
