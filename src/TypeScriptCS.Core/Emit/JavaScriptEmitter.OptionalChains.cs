using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private static readonly object TopLevelLegacyTempScope = new();

    private sealed class LegacyTempScopeSequence
    {
        public int NextIndex;
        public HashSet<string> GeneratedNames { get; } = new(StringComparer.Ordinal);
    }

    private abstract record Legacy2020Ir
    {
        public virtual bool ProducesConditional => false;
    }

    private sealed record RawLegacy2020Ir(ExpressionSyntax Expression) : Legacy2020Ir;

    private sealed record TempLegacy2020Ir(string Name) : Legacy2020Ir;

    private sealed record TokenLegacy2020Ir(string Text) : Legacy2020Ir;

    private sealed record ParenthesizedLegacy2020Ir(Legacy2020Ir Inner) : Legacy2020Ir;

    private sealed record ConditionalLegacy2020Ir(
        Legacy2020Ir Condition,
        Legacy2020Ir WhenTrue,
        Legacy2020Ir WhenFalse) : Legacy2020Ir
    {
        public override bool ProducesConditional => true;
    }

    private sealed record BinaryLegacy2020Ir(
        Legacy2020Ir Left,
        string Operator,
        Legacy2020Ir Right) : Legacy2020Ir;

    private sealed record AssignmentLegacy2020Ir(string TempName, Legacy2020Ir Value) : Legacy2020Ir;

    private sealed record PropertyAccessLegacy2020Ir(
        Legacy2020Ir Receiver,
        IdentifierNameSyntax Name) : Legacy2020Ir;

    private sealed record ElementAccessLegacy2020Ir(
        Legacy2020Ir Receiver,
        Legacy2020Ir Argument) : Legacy2020Ir;

    private sealed record CallLegacy2020Ir(
        Legacy2020Ir Callee,
        IReadOnlyList<Legacy2020Ir> Arguments,
        CallExpressionSyntax SourceCall) : Legacy2020Ir;

    private sealed record CallWithThisLegacy2020Ir(
        Legacy2020Ir Target,
        Legacy2020Ir ThisArg,
        IReadOnlyList<Legacy2020Ir> Arguments,
        CallExpressionSyntax SourceCall) : Legacy2020Ir;

    private sealed record DeleteLegacy2020Ir(Legacy2020Ir Operand) : Legacy2020Ir;

    private sealed record StaticSuperReceiverLegacy2020Ir : Legacy2020Ir;

    private readonly record struct PlannedLegacy2020Value(Legacy2020Ir Expression, Legacy2020Ir? ThisArg);

    private Dictionary<object, LegacyTempScopeSequence>? _legacyTempSequencesStorage;
    private Dictionary<ExpressionSyntax, Legacy2020Ir>? _legacy2020ExpressionPlansStorage;
    private List<string>? _optionalChainTempDeclarationsStorage;
    private Dictionary<object, List<string>>? _scopedOptionalChainTempDeclarationsStorage;
    private Dictionary<object, IReadOnlyList<ParameterSyntax>>? _legacyParameterListsByScopeStorage;
    private HashSet<object>? _legacyScopesNeedingParameterHoistStorage;
    private HashSet<ParameterSyntax>? _hoistedParameterInitializersStorage;
    private Dictionary<ParameterSyntax, string>? _hoistedParameterTempNamesStorage;
    private HashSet<object>? _legacyHoistCommittedScopesStorage;
    private Dictionary<object, List<ParameterSyntax>>? _hoistedParameterProloguesByScopeStorage;
    private Dictionary<object, LegacyTempScopeSequence> _legacyTempSequences =>
        _legacyTempSequencesStorage ??= new(ReferenceEqualityComparer.Instance);
    private Dictionary<ExpressionSyntax, Legacy2020Ir> _legacy2020ExpressionPlans =>
        _legacy2020ExpressionPlansStorage ??= new(ReferenceEqualityComparer.Instance);
    private List<string> _optionalChainTempDeclarations => _optionalChainTempDeclarationsStorage ??= [];
    private Dictionary<object, List<string>> _scopedOptionalChainTempDeclarations =>
        _scopedOptionalChainTempDeclarationsStorage ??= new(ReferenceEqualityComparer.Instance);
    private Dictionary<object, IReadOnlyList<ParameterSyntax>> _legacyParameterListsByScope =>
        _legacyParameterListsByScopeStorage ??= new(ReferenceEqualityComparer.Instance);
    private HashSet<object> _legacyScopesNeedingParameterHoist =>
        _legacyScopesNeedingParameterHoistStorage ??= new(ReferenceEqualityComparer.Instance);
    private HashSet<ParameterSyntax> _hoistedParameterInitializers =>
        _hoistedParameterInitializersStorage ??= new(ReferenceEqualityComparer.Instance);
    private Dictionary<ParameterSyntax, string> _hoistedParameterTempNames =>
        _hoistedParameterTempNamesStorage ??= new(ReferenceEqualityComparer.Instance);
    private HashSet<object> _legacyHoistCommittedScopes =>
        _legacyHoistCommittedScopesStorage ??= new(ReferenceEqualityComparer.Instance);
    private Dictionary<object, List<ParameterSyntax>> _hoistedParameterProloguesByScope =>
        _hoistedParameterProloguesByScopeStorage ??= new(ReferenceEqualityComparer.Instance);

    private object _currentLegacyTempScope = TopLevelLegacyTempScope;
    private bool _planningParameterInitializer;
    private bool _planningStaticInitializer;

    private static bool IsFlaggedOptionalChainLink(ExpressionSyntax expression) => expression switch
    {
        PropertyAccessExpressionSyntax access => access.IsOptional || HasOptionalChainInLeft(access.Expression),
        ElementAccessExpressionSyntax element => element.IsOptional || HasOptionalChainInLeft(element.Expression),
        CallExpressionSyntax call => call.IsOptional || HasOptionalChainInLeft(call.Expression),
        _ => false,
    };

    private static bool HasOptionalChainInLeft(ExpressionSyntax expression) => expression switch
    {
        NonNullExpressionSyntax nonNull => HasOptionalChainInLeft(nonNull.Expression),
        PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax or CallExpressionSyntax =>
            IsFlaggedOptionalChainLink(expression),
        _ => false,
    };

    private static bool IsOptionalChainParticipant(ExpressionSyntax expression) => expression switch
    {
        PropertyAccessExpressionSyntax access => access.IsOptional || IsOptionalChainParticipant(access.Expression),
        ElementAccessExpressionSyntax element => element.IsOptional || IsOptionalChainParticipant(element.Expression),
        CallExpressionSyntax call => call.IsOptional || IsOptionalChainParticipant(call.Expression),
        InstantiationExpressionSyntax instantiation => IsOptionalChainParticipant(instantiation.Expression),
        _ => false,
    };

    private static ExpressionSyntax SkipParentheses(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression;
    }

    private static ExpressionSyntax StripTypeErasureWrappersForChain(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case AsExpressionSyntax assertion:
                    expression = assertion.Expression;
                    continue;
                case TypeAssertionExpressionSyntax assertion:
                    expression = assertion.Expression;
                    continue;
                case NonNullExpressionSyntax nonNull:
                    expression = nonNull.Expression;
                    continue;
                case ParenthesizedExpressionSyntax parenthesized:
                {
                    // The type eraser removes parentheses that directly wrap a type
                    // assertion (but not parentheses wrapping a non-null assertion).
                    var inner = parenthesized.Expression;
                    while (inner is ParenthesizedExpressionSyntax nested) inner = nested.Expression;
                    if (inner is AsExpressionSyntax or TypeAssertionExpressionSyntax)
                    {
                        expression = parenthesized.Expression;
                        continue;
                    }

                    break;
                }
            }

            break;
        }

        return expression;
    }

    private static bool IsSimplePlannedValue(Legacy2020Ir expression) => expression switch
    {
        TempLegacy2020Ir => true,
        TokenLegacy2020Ir token => token.Text is "null" or "true" or "false" or "this" or "super",
        RawLegacy2020Ir raw => IsSimpleCopiableExpression(raw.Expression),
        _ => false,
    };

    private void ResetOptionalChainNullishFeatures()
    {
        _legacy2020ExpressionPlansStorage?.Clear();
        _optionalChainTempDeclarationsStorage?.Clear();
        _scopedOptionalChainTempDeclarationsStorage?.Clear();
        _nullishTempDeclarationsStorage?.Clear();
        _scopedNullishTempDeclarationsStorage?.Clear();
        _logicalResultTempsStorage?.Clear();
        _legacyTempSequencesStorage?.Clear();
        _legacyParameterListsByScopeStorage?.Clear();
        _legacyScopesNeedingParameterHoistStorage?.Clear();
        _hoistedParameterInitializersStorage?.Clear();
        _hoistedParameterTempNamesStorage?.Clear();
        _legacyHoistCommittedScopesStorage?.Clear();
        _hoistedParameterProloguesByScopeStorage?.Clear();
        _currentLegacyTempScope = TopLevelLegacyTempScope;
        _planningParameterInitializer = false;
    }

    private void PrepareOptionalChainNullish(SourceFileSyntax sourceFile, PreAnalyzeFeatures features)
    {
        ResetOptionalChainNullishFeatures();
        if (!IsTargetAtLeast(2020) && features.HasOptionalChainSyntax)
        {
            PrepareOptionalChainPlans(sourceFile);
        }

        if (!IsTargetAtLeast(2020) && features.HasNullishCoalescingSyntax)
        {
            PrepareNullishCoalescingPlans(sourceFile);
        }

        PrepareAllPrivateOperationParameterHoists();
        FinalizeHoistedParameterPlans();
    }

    private string AllocateLegacyTempName(object? scopeKey)
    {
        var key = scopeKey ?? TopLevelLegacyTempScope;
        if (_planningParameterInitializer && ReferenceEquals(key, _currentLegacyTempScope))
        {
            _legacyScopesNeedingParameterHoist.Add(key);
        }

        if (!_legacyTempSequences.TryGetValue(key, out var sequence))
        {
            sequence = new LegacyTempScopeSequence();
            _legacyTempSequences[key] = sequence;
        }

        while (true)
        {
            var index = sequence.NextIndex++;
            if (IsReservedTempSlot(index))
            {
                continue;
            }

            var name = FormatTempVariableName(index);
            if (_reservedIdentifiersStorage?.Contains(name) == true ||
                (ReferenceEquals(key, TopLevelLegacyTempScope) && _objectRestFileHoistedTempNamesStorage?.Contains(name) == true) ||
                !sequence.GeneratedNames.Add(name))
            {
                continue;
            }

            return name;
        }
    }

    private void AddLegacyTempDeclaration(object? scopeKey, string name, bool optionalChain)
    {
        var key = scopeKey ?? TopLevelLegacyTempScope;
        if (ReferenceEquals(key, TopLevelLegacyTempScope))
        {
            if (optionalChain) _optionalChainTempDeclarations.Add(name);
            else _nullishTempDeclarations.Add(name);
            return;
        }

        var map = optionalChain ? _scopedOptionalChainTempDeclarations : _scopedNullishTempDeclarations;
        AddScopedTemp(map, key, name);
    }

    private static void AddScopedTemp(Dictionary<object, List<string>> scopes, object scopeKey, string temp)
    {
        if (!scopes.TryGetValue(scopeKey, out var names))
        {
            names = [];
            scopes[scopeKey] = names;
        }

        names.Add(temp);
    }

    private string AllocateOptionalChainTempName()
    {
        var name = AllocateLegacyTempName(_currentLegacyTempScope);
        AddLegacyTempDeclaration(_currentLegacyTempScope, name, optionalChain: true);
        return name;
    }

    private string AllocateNullishTempName()
    {
        var name = AllocateLegacyTempName(_currentLegacyTempScope);
        AddLegacyTempDeclaration(_currentLegacyTempScope, name, optionalChain: false);
        return name;
    }

    private string AllocateNullishTempNameForScope(object? scopeKey)
    {
        var name = AllocateLegacyTempName(scopeKey);
        AddLegacyTempDeclaration(scopeKey, name, optionalChain: false);
        return name;
    }

    private sealed class ParameterTempReservation
    {
        public required LegacyTempScopeSequence Sequence { get; init; }
        public required int PreviousNextIndex { get; init; }
        public required List<(ParameterSyntax Parameter, string Name)> Names { get; init; }
    }

    private ParameterTempReservation? ReserveBindingPatternParameterNames(
        object scopeKey,
        IReadOnlyList<ParameterSyntax> parameters)
    {
        if (_legacyHoistCommittedScopesStorage?.Contains(scopeKey) == true)
        {
            return null;
        }

        var hasPatternParameter = parameters.Any(static parameter =>
            !parameter.IsRest && parameter.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax) &&
            parameters.Any(parameter => !IsObjectRestReplacedParameter(parameter));
        if (!hasPatternParameter)
        {
            return null;
        }

        if (!_legacyTempSequences.TryGetValue(scopeKey, out var sequence))
        {
            sequence = new LegacyTempScopeSequence();
            _legacyTempSequences[scopeKey] = sequence;
        }

        var reservation = new ParameterTempReservation
        {
            Sequence = sequence,
            PreviousNextIndex = sequence.NextIndex,
            Names = [],
        };
        foreach (var parameter in parameters)
        {
            if (parameter.IsRest || parameter.Name is not (ObjectBindingPatternSyntax or ArrayBindingPatternSyntax))
            {
                continue;
            }

            if (IsObjectRestReplacedParameter(parameter))
            {
                continue;
            }

            reservation.Names.Add((parameter, AllocateLegacyTempName(scopeKey)));
        }

        return reservation;
    }

    private bool IsObjectRestReplacedParameter(ParameterSyntax parameter) =>
        _objectRestTransformActive &&
        _objectRestParameterRewrites.TryGetValue(parameter, out var rewrite) &&
        rewrite.ReplaceWithTemp;

    private void ReserveObjectRestParameterTempNames(IReadOnlyList<ParameterSyntax> parameters)
    {
        if (!_objectRestTransformActive)
        {
            return;
        }

        foreach (var parameter in parameters)
        {
            if (!IsObjectRestReplacedParameter(parameter) || _objectRestParameterTemps.ContainsKey(parameter))
            {
                continue;
            }

            var name = AllocateLegacyTempName(_currentLegacyTempScope);
            _objectRestParameterTemps[parameter] = name;
            if (_objectRestParameterScopes.TryGetValue(parameter, out var objectRestScope))
            {
                objectRestScope.Used.Add(name);
            }
        }
    }

    private void CommitOrRollbackParameterReservation(ParameterTempReservation? reservation, object scopeKey)
    {
        if (reservation is null)
        {
            return;
        }

        if (_legacyScopesNeedingParameterHoistStorage?.Contains(scopeKey) == true)
        {
            _legacyHoistCommittedScopes.Add(scopeKey);
            foreach (var (parameter, name) in reservation.Names)
            {
                _hoistedParameterTempNames[parameter] = name;
            }

            return;
        }

        foreach (var (_, name) in reservation.Names)
        {
            reservation.Sequence.GeneratedNames.Remove(name);
        }

        reservation.Sequence.NextIndex = reservation.PreviousNextIndex;
    }

    private void PlanInLegacyTempScope(object scopeKey, Action visit)
    {
        var previousScope = _currentLegacyTempScope;
        var previousParameterInitializer = _planningParameterInitializer;
        _currentLegacyTempScope = scopeKey;
        _planningParameterInitializer = false;
        try
        {
            visit();
        }
        finally
        {
            _currentLegacyTempScope = previousScope;
            _planningParameterInitializer = previousParameterInitializer;
        }
    }

    private void RecordLegacyParameterList(object scopeKey, IReadOnlyList<ParameterSyntax> parameters)
    {
        if (parameters.Count > 0)
        {
            _legacyParameterListsByScope[scopeKey] = parameters;
        }
    }

    private void FinalizeHoistedParameterPlans()
    {
        _hoistedParameterInitializersStorage?.Clear();
        _hoistedParameterProloguesByScopeStorage?.Clear();
        if (_legacyScopesNeedingParameterHoistStorage is not { Count: > 0 } scopes ||
            _legacyParameterListsByScopeStorage is not { } parameterLists)
        {
            return;
        }

        foreach (var scopeKey in scopes)
        {
            if (!parameterLists.TryGetValue(scopeKey, out var parameters))
            {
                continue;
            }

            var hoisted = new List<ParameterSyntax>();
            foreach (var parameter in parameters)
            {
                if (parameter.IsRest)
                {
                    continue;
                }

                if (parameter.Name is IdentifierNameSyntax)
                {
                    if (parameter.Initializer is null) continue;
                    _hoistedParameterInitializers.Add(parameter);
                    hoisted.Add(parameter);
                }
                else if (parameter.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax &&
                         !IsObjectRestReplacedParameter(parameter) &&
                         _hoistedParameterTempNames.ContainsKey(parameter))
                {
                    _hoistedParameterInitializers.Add(parameter);
                    hoisted.Add(parameter);
                }
            }

            if (hoisted.Count > 0)
            {
                _hoistedParameterProloguesByScope[scopeKey] = hoisted;
            }
        }
    }

    private void FinalizeHoistedParameterPlansForScope(
        object scopeKey,
        IReadOnlyList<ParameterSyntax> parameters)
    {
        if (_legacyScopesNeedingParameterHoistStorage?.Contains(scopeKey) != true)
        {
            return;
        }

        var hoisted = new List<ParameterSyntax>();
        foreach (var parameter in parameters)
        {
            if (parameter.IsRest)
            {
                continue;
            }

            var shouldHoist = parameter.Name switch
            {
                IdentifierNameSyntax => parameter.Initializer is not null,
                ObjectBindingPatternSyntax or ArrayBindingPatternSyntax =>
                    !IsObjectRestReplacedParameter(parameter) &&
                    _hoistedParameterTempNamesStorage?.ContainsKey(parameter) == true,
                _ => false,
            };
            if (!shouldHoist)
            {
                continue;
            }

            _hoistedParameterInitializers.Add(parameter);
            hoisted.Add(parameter);
        }

        if (hoisted.Count == 0)
        {
            return;
        }

        if (_hoistedParameterProloguesByScope.TryGetValue(scopeKey, out var existing))
        {
            foreach (var parameter in hoisted)
            {
                if (!existing.Contains(parameter))
                {
                    existing.Add(parameter);
                }
            }
        }
        else
        {
            _hoistedParameterProloguesByScope[scopeKey] = hoisted;
        }
    }

    private bool HasScopeLegacyTemps(object scopeKey)
    {
        var hasTemps = ReferenceEquals(scopeKey, TopLevelLegacyTempScope)
            ? _optionalChainTempDeclarationsStorage is { Count: > 0 } || _nullishTempDeclarationsStorage is { Count: > 0 }
            : (_scopedOptionalChainTempDeclarationsStorage is { } optional &&
               optional.TryGetValue(scopeKey, out var optionalNames) && optionalNames.Count > 0) ||
              (_scopedNullishTempDeclarationsStorage is { } scopedNullish &&
               scopedNullish.TryGetValue(scopeKey, out var nullish) && nullish.Count > 0);
        return hasTemps || HasPrivateOperationTemps(scopeKey) ||
               GetSuperArrowTempDeclarations(scopeKey) is { Count: > 0 } ||
               (_scopedLogicalTempDeclarationsStorage is { } scopedLogical &&
                scopedLogical.TryGetValue(scopeKey, out var logicalNames) && logicalNames.Count > 0) ||
               _hoistedParameterProloguesByScopeStorage?.ContainsKey(scopeKey) == true;
    }

    private bool HasScopeTempPrelude(object scopeKey) =>
        HasScopeLegacyTemps(scopeKey);

    private static Legacy2020Ir MakeNotNullCondition(Legacy2020Ir left, Legacy2020Ir right, bool invert)
    {
        var comparison = invert ? "===" : "!==";
        var combiningOperator = invert ? "||" : "&&";
        return new BinaryLegacy2020Ir(
            new BinaryLegacy2020Ir(left, comparison, new TokenLegacy2020Ir("null")),
            combiningOperator,
            new BinaryLegacy2020Ir(right, comparison, new TokenLegacy2020Ir("void 0")));
    }

    private static bool IsUnchangedRaw(Legacy2020Ir expression, ExpressionSyntax original) =>
        expression is RawLegacy2020Ir raw && ReferenceEquals(raw.Expression, original);

    private void AttachLegacyPlan(ExpressionSyntax expression, Legacy2020Ir plan)
    {
        if (!IsUnchangedRaw(plan, expression))
        {
            _legacy2020ExpressionPlans[expression] = plan;
        }
    }

    private bool ExpressionEmitsLoweredConditional(ExpressionSyntax expression)
    {
        if (_legacy2020ExpressionPlansStorage is { } plans && plans.TryGetValue(expression, out var plan))
        {
            return plan.ProducesConditional;
        }

        return expression switch
        {
            AsExpressionSyntax assertion => ExpressionEmitsLoweredConditional(assertion.Expression),
            TypeAssertionExpressionSyntax assertion => ExpressionEmitsLoweredConditional(assertion.Expression),
            NonNullExpressionSyntax nonNull => ExpressionEmitsLoweredConditional(nonNull.Expression),
            ParenthesizedExpressionSyntax parenthesized => ParenthesizedAssertionEmitsUnwrappedConditional(parenthesized),
            _ => false,
        };
    }

    private bool ConditionIsLoweredNullish(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case AsExpressionSyntax assertion:
                    expression = assertion.Expression;
                    continue;
                case TypeAssertionExpressionSyntax assertion:
                    expression = assertion.Expression;
                    continue;
                case NonNullExpressionSyntax nonNull:
                    expression = nonNull.Expression;
                    continue;
                case BinaryExpressionSyntax { OperatorToken: SyntaxKind.QuestionQuestionToken } binary:
                    return _legacy2020ExpressionPlansStorage is { } plans &&
                        plans.ContainsKey(binary);
                default:
                    return false;
            }
        }
    }

    private bool ParenthesizedAssertionEmitsUnwrappedConditional(ParenthesizedExpressionSyntax parenthesized)
    {
        var assertionBase = parenthesized.Expression;
        while (assertionBase is AsExpressionSyntax asAssertion)
        {
            assertionBase = asAssertion.Expression;
        }

        while (assertionBase is TypeAssertionExpressionSyntax angleAssertion)
        {
            assertionBase = angleAssertion.Expression;
        }

        return !ReferenceEquals(assertionBase, parenthesized.Expression) &&
               HasHighPrecedenceForAssertionParentheses(assertionBase) &&
               ExpressionEmitsLoweredConditional(assertionBase);
    }

    private void WriteExpressionForContext(
        ExpressionSyntax expression,
        bool parenthesizeLoweredConditional,
        bool needsValue = true,
        bool parenthesizePrivateUpdateResult = true)
    {
        if (parenthesizeLoweredConditional && ExpressionEmitsLoweredConditional(expression))
        {
            _writer.Write('(');
            WriteExpression(expression, needsValue, parenthesizePrivateUpdateResult);
            _writer.Write(')');
            return;
        }

        WriteExpression(expression, needsValue, parenthesizePrivateUpdateResult);
    }

    private void WriteLegacy2020Ir(Legacy2020Ir expression, bool needsValue = true)
    {
        switch (expression)
        {
            case RawLegacy2020Ir raw:
                WriteExpression(raw.Expression, needsValue);
                break;
            case TempLegacy2020Ir temp:
                _writer.Write(temp.Name);
                break;
            case TokenLegacy2020Ir token:
                _writer.Write(token.Text);
                break;
            case StaticSuperReceiverLegacy2020Ir:
                _writer.Write(_staticBlockClassTempName ?? "this");
                break;
            case ParenthesizedLegacy2020Ir parenthesized:
                _writer.Write('(');
                WriteLegacy2020Ir(parenthesized.Inner);
                _writer.Write(')');
                break;
            case ConditionalLegacy2020Ir conditional:
                WriteLegacy2020Ir(conditional.Condition);
                _writer.Write(" ? ");
                WriteLegacy2020Ir(conditional.WhenTrue);
                _writer.Write(" : ");
                WriteLegacy2020Ir(conditional.WhenFalse);
                break;
            case BinaryLegacy2020Ir binary:
                WriteLegacy2020Ir(binary.Left);
                _writer.Write(' ');
                _writer.Write(binary.Operator);
                _writer.Write(' ');
                WriteLegacy2020Ir(binary.Right);
                break;
            case AssignmentLegacy2020Ir assignment:
                _writer.Write('(');
                _writer.Write(assignment.TempName);
                _writer.Write(" = ");
                WriteLegacy2020Ir(assignment.Value);
                _writer.Write(')');
                break;
            case PropertyAccessLegacy2020Ir access:
                WriteLegacy2020Ir(access.Receiver);
                _writer.Write('.');
                WriteIdentifier(access.Name);
                break;
            case ElementAccessLegacy2020Ir element:
                WriteLegacy2020Ir(element.Receiver);
                _writer.Write('[');
                WriteLegacy2020Ir(element.Argument);
                _writer.Write(']');
                break;
            case CallLegacy2020Ir call:
                WriteLegacy2020Ir(call.Callee);
                _writer.Write('(');
                WriteLegacy2020Arguments(call.Arguments, call.SourceCall);
                _writer.Write(')');
                break;
            case CallWithThisLegacy2020Ir call:
                WriteLegacy2020Ir(call.Target);
                _writer.Write(".call(");
                WriteLegacy2020Ir(call.ThisArg);
                if (call.Arguments.Count > 0)
                {
                    _writer.Write(", ");
                    WriteLegacy2020Arguments(call.Arguments, call.SourceCall, includeOpenParenthesisComments: false);
                }

                _writer.Write(')');
                break;
            case DeleteLegacy2020Ir delete:
                _writer.Write("delete ");
                WriteLegacy2020Ir(delete.Operand);
                break;
        }
    }

    private static bool Legacy2020PlanStartsWithAssignment(Legacy2020Ir expression) =>
        expression is ConditionalLegacy2020Ir conditional &&
        Legacy2020ConditionStartsWithAssignment(conditional.Condition);

    private static bool Legacy2020ConditionStartsWithAssignment(Legacy2020Ir expression) =>
        expression switch
        {
            AssignmentLegacy2020Ir => true,
            ParenthesizedLegacy2020Ir parenthesized => Legacy2020ConditionStartsWithAssignment(parenthesized.Inner),
            BinaryLegacy2020Ir binary => Legacy2020ConditionStartsWithAssignment(binary.Left),
            _ => false,
        };

    private void WriteLegacy2020Arguments(
        IReadOnlyList<Legacy2020Ir> arguments,
        CallExpressionSyntax sourceCall,
        bool includeOpenParenthesisComments = true)
    {
        if (arguments.Count == 0)
        {
            return;
        }

        var source = sourceCall.Source;
        var firstArgumentStart = sourceCall.Arguments[0].Span.Start;
        var openParen = FindLastByteOutsideComments(source, sourceCall.Expression.Span.End, firstArgumentStart, (byte)'(');
        if (includeOpenParenthesisComments && openParen >= 0)
        {
            EmitCommentsInRange(source, openParen + 1, firstArgumentStart);
        }

        for (var i = 0; i < arguments.Count; i++)
        {
            WriteLegacy2020Ir(arguments[i]);
            if (i + 1 < arguments.Count)
            {
                _writer.Write(',');
                var wroteComment = EmitCommentsInSiblingGap(
                    source,
                    sourceCall.Arguments[i].Span.End,
                    sourceCall.Arguments[i + 1].Span.Start);
                if (!wroteComment && !_writer.IsAtStartOfLine)
                {
                    _writer.Write(' ');
                }
            }
            else
            {
                var closeParen = FindLastByteOutsideComments(
                    source,
                    sourceCall.Arguments[i].Span.End,
                    sourceCall.Span.End,
                    (byte)')');
                if (closeParen >= 0)
                {
                    EmitCommentsInRange(
                        source,
                        sourceCall.Arguments[i].Span.End,
                        closeParen,
                        pendingBlockSpace: false,
                        preserveTrailingBlockCommentLineBreak: false);
                }
            }
        }
    }

    // ---------------------------------------------------------------------
    // Optional-chain planning (runs in source order so optional-chain temp
    // names precede nullish and logical-assignment temp groups).
    // ---------------------------------------------------------------------

    private void PrepareOptionalChainPlans(SourceFileSyntax sourceFile)
    {
        PlanInLegacyTempScope(TopLevelLegacyTempScope, () => PlanOptionalStatements(sourceFile.Statements));
    }

    private void PlanOptionalStatements(IReadOnlyList<StatementSyntax> statements)
    {
        foreach (var statement in statements)
        {
            PlanOptionalStatement(statement);
        }
    }

    private void PlanOptionalDecorators(SyntaxNode node)
    {
        foreach (var decorator in node.Decorators)
        {
            PlanOptionalExpression(decorator.Expression);
        }
    }

    private void PlanOptionalStatement(StatementSyntax statement)
    {
        PlanOptionalDecorators(statement);
        switch (statement)
        {
            case BlockSyntax block:
                PlanOptionalStatements(block.Statements);
                break;
            case VariableStatementSyntax variable:
                PlanOptionalDeclarationList(variable.DeclarationList);
                break;
            case ExpressionStatementSyntax expression:
                PlanOptionalExpression(expression.Expression);
                break;
            case ReturnStatementSyntax { Expression: not null } returnStatement:
                PlanOptionalExpression(returnStatement.Expression);
                break;
            case IfStatementSyntax ifStatement:
                PlanOptionalExpression(ifStatement.Condition);
                PlanOptionalStatement(ifStatement.ThenStatement);
                if (ifStatement.ElseStatement is not null) PlanOptionalStatement(ifStatement.ElseStatement);
                break;
            case WhileStatementSyntax whileStatement:
                PlanOptionalExpression(whileStatement.Condition);
                PlanOptionalStatement(whileStatement.Statement);
                break;
            case DoStatementSyntax doStatement:
                PlanOptionalStatement(doStatement.Statement);
                PlanOptionalExpression(doStatement.Condition);
                break;
            case ForStatementSyntax forStatement:
                if (forStatement.InitializerDeclaration is not null) PlanOptionalDeclarationList(forStatement.InitializerDeclaration);
                if (forStatement.InitializerExpression is not null) PlanOptionalExpression(forStatement.InitializerExpression);
                if (forStatement.Condition is not null) PlanOptionalExpression(forStatement.Condition);
                if (forStatement.Incrementor is not null) PlanOptionalExpression(forStatement.Incrementor);
                PlanOptionalStatement(forStatement.Statement);
                break;
            case ForInStatementSyntax forIn:
                if (forIn.InitializerDeclaration is not null) PlanOptionalDeclarationList(forIn.InitializerDeclaration);
                if (forIn.InitializerExpression is not null) PlanOptionalExpression(forIn.InitializerExpression);
                PlanOptionalExpression(forIn.Expression);
                PlanOptionalStatement(forIn.Statement);
                break;
            case ForOfStatementSyntax forOf:
                if (forOf.InitializerDeclaration is not null) PlanOptionalDeclarationList(forOf.InitializerDeclaration);
                if (forOf.InitializerExpression is not null) PlanOptionalExpression(forOf.InitializerExpression);
                PlanOptionalExpression(forOf.Expression);
                PlanOptionalStatement(forOf.Statement);
                break;
            case ThrowStatementSyntax throwStatement:
                PlanOptionalExpression(throwStatement.Expression);
                break;
            case LabeledStatementSyntax labeled:
                PlanOptionalStatement(labeled.Statement);
                break;
            case WithStatementSyntax withStatement:
                PlanOptionalExpression(withStatement.Expression);
                PlanOptionalStatement(withStatement.Statement);
                break;
            case SwitchStatementSyntax switchStatement:
                PlanOptionalExpression(switchStatement.Expression);
                foreach (var clause in switchStatement.CaseBlock.Clauses)
                {
                    if (clause is CaseClauseSyntax caseClause) PlanOptionalExpression(caseClause.Expression);
                    PlanOptionalStatements(clause.Statements);
                }

                break;
            case TryStatementSyntax tryStatement:
                PlanOptionalStatement(tryStatement.TryBlock);
                if (tryStatement.CatchClause is not null) PlanOptionalStatement(tryStatement.CatchClause.Block);
                if (tryStatement.FinallyBlock is not null) PlanOptionalStatement(tryStatement.FinallyBlock);
                break;
            case FunctionDeclarationSyntax function:
                PlanOptionalFunction(function.Parameters, function.Body, null);
                break;
            case ClassDeclarationSyntax classDeclaration:
                PlanOptionalClass(classDeclaration, classDeclaration);
                break;
            case EnumDeclarationSyntax enumDeclaration:
                foreach (var member in enumDeclaration.Members)
                {
                    PlanOptionalName(member.Name);
                    if (member.Initializer is not null) PlanOptionalExpression(member.Initializer);
                }

                break;
            case ModuleDeclarationSyntax { Body: ModuleBlockSyntax moduleBlock }:
                PlanInLegacyTempScope(moduleBlock, () => PlanOptionalStatements(moduleBlock.Statements));
                break;
            case ModuleDeclarationSyntax { Body: ModuleDeclarationSyntax nested }:
                PlanOptionalStatement(nested);
                break;
            case ExportAssignmentSyntax exportAssignment:
                PlanOptionalExpression(exportAssignment.Expression);
                break;
            case ExportDeclarationSyntax { ModuleSpecifier: not null } exportDeclaration:
                PlanOptionalImportAttributes(exportDeclaration.ImportAttributes);
                break;
            case ImportDeclarationSyntax importDeclaration:
                PlanOptionalImportAttributes(importDeclaration.ImportAttributes);
                break;
            case ImportEqualsDeclarationSyntax { ModuleReference: ExternalModuleReferenceSyntax externalModuleReference }:
                PlanOptionalExpression(externalModuleReference.Expression);
                break;
        }
    }

    private void PlanOptionalDeclarationList(VariableDeclarationListSyntax list)
    {
        foreach (var declaration in list.Declarations)
        {
            PlanOptionalName(declaration.Name);
            if (declaration.Initializer is not null) PlanOptionalExpression(declaration.Initializer);
        }
    }

    private void PlanOptionalName(NameSyntax name)
    {
        switch (name)
        {
            case ComputedPropertyNameSyntax computed:
                PlanOptionalExpression(computed.Expression);
                break;
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    if (element.PropertyName is not null) PlanOptionalName(element.PropertyName);
                    PlanOptionalName(element.Name);
                    if (element.Initializer is not null) PlanOptionalExpression(element.Initializer);
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    if (element.PropertyName is not null) PlanOptionalName(element.PropertyName);
                    PlanOptionalName(element.Name);
                    if (element.Initializer is not null) PlanOptionalExpression(element.Initializer);
                }

                break;
        }
    }

    private void PlanOptionalImportAttributes(ImportAttributesSyntax? attributes)
    {
        if (attributes is null) return;
        foreach (var attribute in attributes.Attributes)
        {
            PlanOptionalExpression(attribute.Value);
        }
    }

    private void PlanOptionalParameters(IReadOnlyList<ParameterSyntax> parameters, object scopeKey)
    {
        RecordLegacyParameterList(scopeKey, parameters);
        foreach (var parameter in parameters)
        {
            PlanOptionalDecorators(parameter);
            var previous = _planningParameterInitializer;
            _planningParameterInitializer = true;
            try
            {
                PlanOptionalName(parameter.Name);
                if (parameter.Initializer is not null) PlanOptionalExpression(parameter.Initializer);
            }
            finally
            {
                _planningParameterInitializer = previous;
            }
        }
    }

    private void PlanOptionalFunction(
        IReadOnlyList<ParameterSyntax> parameters,
        BlockSyntax? body,
        ExpressionSyntax? arrowExpressionBody,
        ArrowFunctionSyntax? arrow = null)
    {
        if (body is null && arrowExpressionBody is null)
        {
            return;
        }

        var scopeKey = body is not null ? (object)body : arrow!;
        PlanInLegacyTempScope(scopeKey, () =>
        {
            ReserveObjectRestParameterTempNames(parameters);
            var reservation = ReserveBindingPatternParameterNames(scopeKey, parameters);
            PlanOptionalParameters(parameters, scopeKey);
            CommitOrRollbackParameterReservation(reservation, scopeKey);
            if (body is not null)
            {
                PlanOptionalStatements(body.Statements);
            }
            else
            {
                PlanOptionalExpression(arrowExpressionBody!);
            }
        });
    }

    private void PlanOptionalClass(SyntaxNode classNode, ClassDeclarationSyntax? declaration, ClassExpressionSyntax? expression = null)
    {
        var heritage = declaration?.HeritageClauses ?? expression!.HeritageClauses;
        var members = declaration?.Members ?? expression!.Members;
        PlanOptionalClassHeritage(heritage);
        PlanOptionalDecorators(classNode);

        var constructor = members.OfType<ConstructorDeclarationSyntax>().FirstOrDefault(static c => c.Body is not null);
        var constructorScope = constructor?.Body is { } body ? (object)body : classNode;

        // The class-fields transform moves instance field initializers into the
        // constructor ahead of the authored body statements.
        if (constructor is not null)
        {
            PlanInLegacyTempScope(constructorScope, () =>
            {
                PlanOptionalParameters(constructor.Parameters, constructorScope);
            });
        }

        foreach (var member in members)
        {
            if (member is PropertyDeclarationSyntax property &&
                !IsStaticProperty(property) &&
                (property.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) == 0)
            {
                PlanInLegacyTempScope(constructorScope, () =>
                {
                    PlanOptionalName(property.Name);
                    if (property.Initializer is not null) PlanOptionalExpression(property.Initializer);
                });
            }
        }

        if (constructor?.Body is { } constructorBody)
        {
            PlanInLegacyTempScope(constructorBody, () => PlanOptionalStatements(constructorBody.Statements));
        }

        foreach (var member in members)
        {
            PlanOptionalDecorators(member);
            switch (member)
            {
                case PropertyDeclarationSyntax property when IsStaticProperty(property):
                    PlanOptionalName(property.Name);
                    if (property.Initializer is not null)
                    {
                        var previousStaticInitializer = _planningStaticInitializer;
                        _planningStaticInitializer = true;
                        try
                        {
                            PlanOptionalExpression(property.Initializer);
                        }
                        finally
                        {
                            _planningStaticInitializer = previousStaticInitializer;
                        }
                    }

                    break;
                case PropertyDeclarationSyntax property:
                    PlanInLegacyTempScope(classNode, () => PlanOptionalName(property.Name));
                    break;
                case ConstructorDeclarationSyntax:
                    break;
                case MethodDeclarationSyntax method:
                    PlanInLegacyTempScope(method.Body ?? (object)method, () => PlanOptionalName(method.Name));
                    PlanOptionalFunction(method.Parameters, method.Body, null);
                    break;
                case GetAccessorDeclarationSyntax getter:
                    PlanInLegacyTempScope(getter.Body ?? (object)getter, () => PlanOptionalName(getter.Name));
                    PlanOptionalFunction(getter.Parameters, getter.Body, null);
                    break;
                case SetAccessorDeclarationSyntax setter:
                    PlanInLegacyTempScope(setter.Body ?? (object)setter, () => PlanOptionalName(setter.Name));
                    PlanOptionalFunction(setter.Parameters, setter.Body, null);
                    break;
                case ClassStaticBlockDeclarationSyntax staticBlock:
                    PlanInLegacyTempScope(staticBlock.Body, () =>
                    {
                        var previousStaticInitializer = _planningStaticInitializer;
                        _planningStaticInitializer = true;
                        try
                        {
                            PlanOptionalStatements(staticBlock.Body.Statements);
                        }
                        finally
                        {
                            _planningStaticInitializer = previousStaticInitializer;
                        }
                    });
                    break;
            }
        }
    }

    private void PlanOptionalClassHeritage(IReadOnlyList<HeritageClauseSyntax> heritageClauses)
    {
        foreach (var clause in heritageClauses)
        {
            foreach (var type in clause.Types)
            {
                PlanOptionalExpression(type.Expression);
            }
        }
    }

    private Legacy2020Ir PlanOptionalExpression(ExpressionSyntax expression)
    {
        var plan = PlanOptionalExpressionCore(expression);
        AttachLegacyPlan(expression, plan);
        return plan;
    }

    private Legacy2020Ir PlanOptionalExpressionCore(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case IdentifierExpressionSyntax or ThisExpressionSyntax or SuperExpressionSyntax or LiteralExpressionSyntax or
                RegularExpressionLiteralSyntax or OmittedExpressionSyntax or JsxTextSyntax or MetaPropertySyntax:
                return new RawLegacy2020Ir(expression);

            case CallExpressionSyntax call:
                if (_planningStaticInitializer &&
                    call.IsOptional &&
                    IsStaticBlockSuperProperty(call.Expression))
                {
                    PlanOptionalArgumentList(call);
                    return new RawLegacy2020Ir(call);
                }

                if (IsFlaggedOptionalChainLink(call))
                {
                    var value = PlanOptionalChain(call, captureThisArg: false, isDelete: false);
                    return value.Expression;
                }

                if (call.Expression is ParenthesizedExpressionSyntax parenthesizedCallee &&
                    SkipParentheses(parenthesizedCallee) is PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax or CallExpressionSyntax &&
                    IsFlaggedOptionalChainLink(SkipParentheses(parenthesizedCallee)))
                {
                    var callee = PlanNonOptionalExpression(parenthesizedCallee, captureThisArg: true, isDelete: false);
                    var arguments = PlanOptionalArgumentList(call);
                    if (callee.ThisArg is not null)
                    {
                        return new CallWithThisLegacy2020Ir(callee.Expression, callee.ThisArg, arguments, call);
                    }

                    return new CallLegacy2020Ir(callee.Expression, arguments, call);
                }

                PlanOptionalExpression(call.Expression);
                PlanOptionalArgumentList(call);
                return new RawLegacy2020Ir(call);

            case PropertyAccessExpressionSyntax access:
                if (IsFlaggedOptionalChainLink(access))
                {
                    return PlanOptionalChain(access, captureThisArg: false, isDelete: false).Expression;
                }

                PlanOptionalExpression(access.Expression);
                return new RawLegacy2020Ir(access);

            case ElementAccessExpressionSyntax element:
                if (IsFlaggedOptionalChainLink(element))
                {
                    return PlanOptionalChain(element, captureThisArg: false, isDelete: false).Expression;
                }

                PlanOptionalExpression(element.Expression);
                PlanOptionalExpression(element.ArgumentExpression);
                return new RawLegacy2020Ir(element);

            case ParenthesizedExpressionSyntax parenthesized:
                PlanOptionalExpression(parenthesized.Expression);
                return new RawLegacy2020Ir(parenthesized);

            case PrefixUnaryExpressionSyntax prefix:
                if (prefix.OperatorToken == SyntaxKind.DeleteKeyword &&
                    SkipParentheses(prefix.Operand) is PropertyAccessExpressionSyntax or ElementAccessExpressionSyntax or CallExpressionSyntax &&
                    IsFlaggedOptionalChainLink(SkipParentheses(prefix.Operand)))
                {
                    return PlanNonOptionalExpression(prefix.Operand, captureThisArg: false, isDelete: true).Expression;
                }

                PlanOptionalExpression(prefix.Operand);
                return new RawLegacy2020Ir(prefix);

            case PostfixUnaryExpressionSyntax postfix:
                PlanOptionalExpression(postfix.Operand);
                return new RawLegacy2020Ir(postfix);

            case BinaryExpressionSyntax binary:
                PlanOptionalExpression(binary.Left);
                PlanOptionalExpression(binary.Right);
                return new RawLegacy2020Ir(binary);

            case AssignmentExpressionSyntax assignment:
                if (!PlanOptionalLogicalAssignmentTarget(assignment))
                {
                    PlanOptionalExpression(assignment.Left);
                }

                PlanOptionalExpression(assignment.Right);
                return new RawLegacy2020Ir(assignment);

            case ConditionalExpressionSyntax conditional:
                PlanOptionalExpression(conditional.Condition);
                PlanOptionalExpression(conditional.WhenTrue);
                PlanOptionalExpression(conditional.WhenFalse);
                return new RawLegacy2020Ir(conditional);

            case NewExpressionSyntax newExpression:
                PlanOptionalExpression(newExpression.Expression);
                foreach (var argument in newExpression.Arguments) PlanOptionalExpression(argument);
                return new RawLegacy2020Ir(newExpression);

            case ArrayLiteralExpressionSyntax array:
                foreach (var element in array.Elements) PlanOptionalExpression(element);
                return new RawLegacy2020Ir(array);

            case ObjectLiteralExpressionSyntax objectLiteral:
                PlanOptionalObjectLiteral(objectLiteral);
                return new RawLegacy2020Ir(objectLiteral);

            case SpreadElementSyntax spread:
                PlanOptionalExpression(spread.Expression);
                return new RawLegacy2020Ir(spread);

            case TemplateExpressionSyntax template:
                foreach (var span in template.Spans) PlanOptionalExpression(span.Expression);
                return new RawLegacy2020Ir(template);

            case TaggedTemplateExpressionSyntax tagged:
                PlanOptionalExpression(tagged.Tag);
                PlanOptionalExpression(tagged.Template);
                return new RawLegacy2020Ir(tagged);

            case ArrowFunctionSyntax arrow:
                if (arrow.Body is BlockSyntax arrowBlock)
                {
                    PlanOptionalFunction(arrow.Parameters, arrowBlock, null, arrow);
                }
                else
                {
                    PlanOptionalFunction(arrow.Parameters, null, (ExpressionSyntax)arrow.Body, arrow);
                }

                return new RawLegacy2020Ir(arrow);

            case FunctionExpressionSyntax function:
                PlanOptionalFunction(function.Declaration.Parameters, function.Declaration.Body, null);
                return new RawLegacy2020Ir(function);

            case ClassExpressionSyntax classExpression:
                PlanOptionalClass(classExpression, null, classExpression);
                return new RawLegacy2020Ir(classExpression);

            case AsExpressionSyntax assertion:
                PlanOptionalExpression(assertion.Expression);
                return new RawLegacy2020Ir(assertion);

            case TypeAssertionExpressionSyntax assertion:
                PlanOptionalExpression(assertion.Expression);
                return new RawLegacy2020Ir(assertion);

            case NonNullExpressionSyntax nonNull:
                PlanOptionalExpression(nonNull.Expression);
                return new RawLegacy2020Ir(nonNull);

            case InstantiationExpressionSyntax instantiation:
                PlanOptionalExpression(instantiation.Expression);
                return new RawLegacy2020Ir(instantiation);

            case YieldExpressionSyntax { Expression: not null } yield:
                PlanOptionalExpression(yield.Expression);
                return new RawLegacy2020Ir(yield);

            case JsxElementSyntax jsxElement:
                PlanOptionalExpression(jsxElement.OpeningElement);
                foreach (var child in jsxElement.Children) PlanOptionalExpression(child);
                PlanOptionalExpression(jsxElement.ClosingElement);
                return new RawLegacy2020Ir(jsxElement);

            case JsxSelfClosingElementSyntax jsxSelfClosing:
                PlanOptionalExpression(jsxSelfClosing.TagName);
                PlanOptionalExpression(jsxSelfClosing.Attributes);
                return new RawLegacy2020Ir(jsxSelfClosing);

            case JsxOpeningElementSyntax jsxOpening:
                PlanOptionalExpression(jsxOpening.TagName);
                PlanOptionalExpression(jsxOpening.Attributes);
                return new RawLegacy2020Ir(jsxOpening);

            case JsxClosingElementSyntax jsxClosing:
                PlanOptionalExpression(jsxClosing.TagName);
                return new RawLegacy2020Ir(jsxClosing);

            case JsxAttributesSyntax jsxAttributes:
                foreach (var property in jsxAttributes.Attributes)
                {
                    switch (property)
                    {
                        case JsxAttributeSyntax { Initializer: not null } attribute:
                            PlanOptionalExpression(attribute.Initializer);
                            break;
                        case JsxSpreadAttributeSyntax spreadAttribute:
                            PlanOptionalExpression(spreadAttribute.Expression);
                            break;
                    }
                }

                return new RawLegacy2020Ir(jsxAttributes);

            case JsxFragmentSyntax fragment:
                foreach (var child in fragment.Children) PlanOptionalExpression(child);
                return new RawLegacy2020Ir(fragment);

            case JsxExpressionSyntax { Expression: not null } jsxExpression:
                PlanOptionalExpression(jsxExpression.Expression);
                return new RawLegacy2020Ir(jsxExpression);

            default:
                return new RawLegacy2020Ir(expression);
        }
    }

    private List<Legacy2020Ir> PlanOptionalArgumentList(CallExpressionSyntax call)
    {
        var result = new List<Legacy2020Ir>(call.Arguments.Count);
        foreach (var argument in call.Arguments)
        {
            result.Add(PlanOptionalExpression(argument));
        }

        return result;
    }

    private void PlanOptionalObjectLiteral(ObjectLiteralExpressionSyntax literal)
    {
        foreach (var property in literal.Properties)
        {
            PlanOptionalDecorators(property);
            switch (property)
            {
                case PropertyAssignmentSyntax assignment:
                    PlanOptionalName(assignment.Name);
                    PlanOptionalExpression(assignment.Initializer);
                    break;
                case ShorthandPropertyAssignmentSyntax { Initializer: not null } shorthand:
                    PlanOptionalExpression(shorthand.Initializer);
                    break;
                case SpreadAssignmentSyntax spread:
                    PlanOptionalExpression(spread.Expression);
                    break;
                case MethodDeclarationSyntax method:
                    PlanOptionalName(method.Name);
                    PlanOptionalFunction(method.Parameters, method.Body, null);
                    break;
                case GetAccessorDeclarationSyntax getter:
                    PlanOptionalName(getter.Name);
                    PlanOptionalFunction(getter.Parameters, getter.Body, null);
                    break;
                case SetAccessorDeclarationSyntax setter:
                    PlanOptionalName(setter.Name);
                    PlanOptionalFunction(setter.Parameters, setter.Body, null);
                    break;
            }
        }
    }

    private bool PlanOptionalLogicalAssignmentTarget(AssignmentExpressionSyntax assignment)
    {
        if (IsTargetAtLeast(2021) ||
            assignment.OperatorToken is not (
                SyntaxKind.AmpersandAmpersandEqualsToken or
                SyntaxKind.BarBarEqualsToken or
                SyntaxKind.QuestionQuestionEqualsToken))
        {
            return false;
        }

        // logicalassignment.go rebuilds the target access with NodeFlagsNone before the
        // optional-chain pass, so only its receiver and computed index keep optional links.
        switch (UnwrapParentheses(assignment.Left))
        {
            case PropertyAccessExpressionSyntax access:
                PlanOptionalExpression(access.Expression);
                return true;
            case ElementAccessExpressionSyntax element:
                PlanOptionalExpression(element.Expression);
                PlanOptionalExpression(element.ArgumentExpression);
                return true;
            default:
                return false;
        }
    }

    private PlannedLegacy2020Value PlanNonOptionalExpression(
        ExpressionSyntax expression,
        bool captureThisArg,
        bool isDelete)
    {
        switch (expression)
        {
            case ParenthesizedExpressionSyntax parenthesized:
            {
                var inner = PlanNonOptionalExpression(parenthesized.Expression, captureThisArg, isDelete);
                Legacy2020Ir result = IsUnchangedRaw(inner.Expression, parenthesized.Expression)
                    ? new RawLegacy2020Ir(parenthesized)
                    : new ParenthesizedLegacy2020Ir(inner.Expression);
                return new PlannedLegacy2020Value(result, inner.ThisArg);
            }

            case PropertyAccessExpressionSyntax access when IsFlaggedOptionalChainLink(access):
                return PlanOptionalChain(access, captureThisArg, isDelete);

            case ElementAccessExpressionSyntax element when IsFlaggedOptionalChainLink(element):
                return PlanOptionalChain(element, captureThisArg, isDelete);

            case PropertyAccessExpressionSyntax access:
            {
                var receiver = PlanOptionalExpression(access.Expression);
                Legacy2020Ir? thisArg = null;
                if (captureThisArg)
                {
                    if (!IsSimplePlannedValue(receiver))
                    {
                        var tempName = AllocateOptionalChainTempName();
                        thisArg = new TempLegacy2020Ir(tempName);
                        receiver = new AssignmentLegacy2020Ir(tempName, receiver);
                    }
                    else
                    {
                        thisArg = receiver;
                    }
                }

                Legacy2020Ir planned = IsUnchangedRaw(receiver, access.Expression)
                    ? new RawLegacy2020Ir(access)
                    : new PropertyAccessLegacy2020Ir(receiver, access.Name);
                return new PlannedLegacy2020Value(planned, thisArg);
            }

            case ElementAccessExpressionSyntax element:
            {
                var receiver = PlanOptionalExpression(element.Expression);
                Legacy2020Ir? thisArg = null;
                if (captureThisArg)
                {
                    if (!IsSimplePlannedValue(receiver))
                    {
                        var tempName = AllocateOptionalChainTempName();
                        thisArg = new TempLegacy2020Ir(tempName);
                        receiver = new AssignmentLegacy2020Ir(tempName, receiver);
                    }
                    else
                    {
                        thisArg = receiver;
                    }
                }

                var argument = PlanOptionalExpression(element.ArgumentExpression);
                Legacy2020Ir planned = IsUnchangedRaw(receiver, element.Expression)
                    ? new RawLegacy2020Ir(element)
                    : new ElementAccessLegacy2020Ir(receiver, argument);
                return new PlannedLegacy2020Value(planned, thisArg);
            }

            case CallExpressionSyntax call:
                return PlanCallExpression(call, captureThisArg);

            default:
            {
                var planned = PlanOptionalExpression(expression);
                return new PlannedLegacy2020Value(planned, null);
            }
        }
    }

    private PlannedLegacy2020Value PlanCallExpression(CallExpressionSyntax call, bool captureThisArg)
    {
        if (IsFlaggedOptionalChainLink(call))
        {
            return PlanOptionalChain(call, captureThisArg, isDelete: false);
        }

        return new PlannedLegacy2020Value(PlanOptionalExpression(call), null);
    }

    private readonly record struct OptionalChainLink(
        PropertyAccessExpressionSyntax? Property,
        ElementAccessExpressionSyntax? Element,
        CallExpressionSyntax? Call,
        bool IsOptional)
    {
        public bool IsCall => Call is not null;
    }

    private PlannedLegacy2020Value PlanOptionalChain(ExpressionSyntax node, bool captureThisArg, bool isDelete)
    {
        var links = new List<OptionalChainLink>();
        ExpressionSyntax current = node;
        ExpressionSyntax baseExpression;
        while (true)
        {
            if (current is NonNullExpressionSyntax nonNull)
            {
                current = nonNull.Expression;
                continue;
            }

            if (current is PropertyAccessExpressionSyntax property)
            {
                if (property.IsOptional)
                {
                    links.Add(new OptionalChainLink(property, null, null, true));
                    baseExpression = property.Expression;
                    break;
                }

                links.Add(new OptionalChainLink(property, null, null, false));
                current = property.Expression;
                continue;
            }

            if (current is ElementAccessExpressionSyntax element)
            {
                if (element.IsOptional)
                {
                    links.Add(new OptionalChainLink(null, element, null, true));
                    baseExpression = element.Expression;
                    break;
                }

                links.Add(new OptionalChainLink(null, element, null, false));
                current = element.Expression;
                continue;
            }

            if (current is CallExpressionSyntax call)
            {
                if (call.IsOptional)
                {
                    links.Add(new OptionalChainLink(null, null, call, true));
                    baseExpression = call.Expression;
                    break;
                }

                links.Add(new OptionalChainLink(null, null, call, false));
                current = call.Expression;
                continue;
            }

            throw new InvalidOperationException("Optional chain planning encountered an invalid chain node.");
        }

        links.Reverse();
        baseExpression = StripTypeErasureWrappersForChain(baseExpression);
        var firstLink = links[0];
        var left = PlanNonOptionalExpression(
            baseExpression,
            captureThisArg: firstLink.IsCall && firstLink.IsOptional,
            isDelete: false);
        var leftThisArg = left.ThisArg;
        var capturedLeft = left.Expression;
        var leftExpression = capturedLeft;
        if (!IsSimplePlannedValue(capturedLeft))
        {
            var tempName = AllocateOptionalChainTempName();
            var temp = new TempLegacy2020Ir(tempName);
            leftExpression = new AssignmentLegacy2020Ir(tempName, capturedLeft);
            capturedLeft = temp;
        }

        var rightExpression = capturedLeft;
        Legacy2020Ir? thisArg = null;
        for (var i = 0; i < links.Count; i++)
        {
            var link = links[i];
            if (link.Property is not null)
            {
                if (i == links.Count - 1 && captureThisArg)
                {
                    if (!IsSimplePlannedValue(rightExpression))
                    {
                        var tempName = AllocateOptionalChainTempName();
                        thisArg = new TempLegacy2020Ir(tempName);
                        rightExpression = new AssignmentLegacy2020Ir(tempName, rightExpression);
                    }
                    else
                    {
                        thisArg = rightExpression;
                    }
                }

                rightExpression = new PropertyAccessLegacy2020Ir(rightExpression, link.Property.Name);
                continue;
            }

            if (link.Element is not null)
            {
                if (i == links.Count - 1 && captureThisArg)
                {
                    if (!IsSimplePlannedValue(rightExpression))
                    {
                        var tempName = AllocateOptionalChainTempName();
                        thisArg = new TempLegacy2020Ir(tempName);
                        rightExpression = new AssignmentLegacy2020Ir(tempName, rightExpression);
                    }
                    else
                    {
                        thisArg = rightExpression;
                    }
                }

                var argument = PlanOptionalExpression(link.Element.ArgumentExpression);
                rightExpression = new ElementAccessLegacy2020Ir(rightExpression, argument);
                continue;
            }

            if (link.Call is not null)
            {
                var arguments = PlanOptionalArgumentList(link.Call);
                if (i == 0 && leftThisArg is not null)
                {
                    var callThisArg = leftThisArg is RawLegacy2020Ir { Expression: SuperExpressionSyntax }
                        ? new StaticSuperReceiverLegacy2020Ir()
                        : leftThisArg;
                    rightExpression = new CallWithThisLegacy2020Ir(
                        rightExpression,
                        callThisArg,
                        arguments,
                        link.Call);
                }
                else
                {
                    rightExpression = new CallLegacy2020Ir(rightExpression, arguments, link.Call);
                }
            }
        }

        var condition = MakeNotNullCondition(leftExpression, capturedLeft, invert: true);
        var target = isDelete
            ? new ConditionalLegacy2020Ir(condition, new TokenLegacy2020Ir("true"), new DeleteLegacy2020Ir(rightExpression))
            : new ConditionalLegacy2020Ir(condition, new TokenLegacy2020Ir("void 0"), rightExpression);
        return new PlannedLegacy2020Value(target, thisArg);
    }

    // ---------------------------------------------------------------------
    // Nullish-coalescing planning (post-order on left, then self temp, then
    // right, matching the pinned nullishcoalescing transformer).
    // ---------------------------------------------------------------------

    private void PrepareNullishCoalescingPlans(SourceFileSyntax sourceFile)
    {
        PlanInLegacyTempScope(TopLevelLegacyTempScope, () => PlanNullishStatements(sourceFile.Statements));
    }

    private void PlanNullishStatements(IReadOnlyList<StatementSyntax> statements)
    {
        foreach (var statement in statements) PlanNullishStatement(statement);
    }

    private void PlanNullishDecorators(SyntaxNode node)
    {
        foreach (var decorator in node.Decorators) PlanNullishExpression(decorator.Expression);
    }

    private void PlanNullishStatement(StatementSyntax statement)
    {
        PlanNullishDecorators(statement);
        switch (statement)
        {
            case BlockSyntax block:
                PlanNullishStatements(block.Statements);
                break;
            case VariableStatementSyntax variable:
                PlanNullishDeclarationList(variable.DeclarationList);
                break;
            case ExpressionStatementSyntax expression:
                PlanNullishExpression(expression.Expression);
                break;
            case ReturnStatementSyntax { Expression: not null } returnStatement:
                PlanNullishExpression(returnStatement.Expression);
                break;
            case IfStatementSyntax ifStatement:
                PlanNullishExpression(ifStatement.Condition);
                PlanNullishStatement(ifStatement.ThenStatement);
                if (ifStatement.ElseStatement is not null) PlanNullishStatement(ifStatement.ElseStatement);
                break;
            case WhileStatementSyntax whileStatement:
                PlanNullishExpression(whileStatement.Condition);
                PlanNullishStatement(whileStatement.Statement);
                break;
            case DoStatementSyntax doStatement:
                PlanNullishStatement(doStatement.Statement);
                PlanNullishExpression(doStatement.Condition);
                break;
            case ForStatementSyntax forStatement:
                if (forStatement.InitializerDeclaration is not null) PlanNullishDeclarationList(forStatement.InitializerDeclaration);
                if (forStatement.InitializerExpression is not null) PlanNullishExpression(forStatement.InitializerExpression);
                if (forStatement.Condition is not null) PlanNullishExpression(forStatement.Condition);
                if (forStatement.Incrementor is not null) PlanNullishExpression(forStatement.Incrementor);
                PlanNullishStatement(forStatement.Statement);
                break;
            case ForInStatementSyntax forIn:
                if (forIn.InitializerDeclaration is not null) PlanNullishDeclarationList(forIn.InitializerDeclaration);
                if (forIn.InitializerExpression is not null) PlanNullishExpression(forIn.InitializerExpression);
                PlanNullishExpression(forIn.Expression);
                PlanNullishStatement(forIn.Statement);
                break;
            case ForOfStatementSyntax forOf:
                if (forOf.InitializerDeclaration is not null) PlanNullishDeclarationList(forOf.InitializerDeclaration);
                if (forOf.InitializerExpression is not null) PlanNullishExpression(forOf.InitializerExpression);
                PlanNullishExpression(forOf.Expression);
                PlanNullishStatement(forOf.Statement);
                break;
            case ThrowStatementSyntax throwStatement:
                PlanNullishExpression(throwStatement.Expression);
                break;
            case LabeledStatementSyntax labeled:
                PlanNullishStatement(labeled.Statement);
                break;
            case WithStatementSyntax withStatement:
                PlanNullishExpression(withStatement.Expression);
                PlanNullishStatement(withStatement.Statement);
                break;
            case SwitchStatementSyntax switchStatement:
                PlanNullishExpression(switchStatement.Expression);
                foreach (var clause in switchStatement.CaseBlock.Clauses)
                {
                    if (clause is CaseClauseSyntax caseClause) PlanNullishExpression(caseClause.Expression);
                    PlanNullishStatements(clause.Statements);
                }

                break;
            case TryStatementSyntax tryStatement:
                PlanNullishStatement(tryStatement.TryBlock);
                if (tryStatement.CatchClause is not null) PlanNullishStatement(tryStatement.CatchClause.Block);
                if (tryStatement.FinallyBlock is not null) PlanNullishStatement(tryStatement.FinallyBlock);
                break;
            case FunctionDeclarationSyntax function:
                PlanNullishFunction(function.Parameters, function.Body, null);
                break;
            case ClassDeclarationSyntax classDeclaration:
                PlanNullishClass(classDeclaration, classDeclaration);
                break;
            case EnumDeclarationSyntax enumDeclaration:
                foreach (var member in enumDeclaration.Members)
                {
                    PlanNullishName(member.Name);
                    if (member.Initializer is not null) PlanNullishExpression(member.Initializer);
                }

                break;
            case ModuleDeclarationSyntax { Body: ModuleBlockSyntax moduleBlock }:
                PlanInLegacyTempScope(moduleBlock, () => PlanNullishStatements(moduleBlock.Statements));
                break;
            case ModuleDeclarationSyntax { Body: ModuleDeclarationSyntax nested }:
                PlanNullishStatement(nested);
                break;
            case ExportAssignmentSyntax exportAssignment:
                PlanNullishExpression(exportAssignment.Expression);
                break;
            case ExportDeclarationSyntax { ModuleSpecifier: not null } exportDeclaration:
                PlanNullishImportAttributes(exportDeclaration.ImportAttributes);
                break;
            case ImportDeclarationSyntax importDeclaration:
                PlanNullishImportAttributes(importDeclaration.ImportAttributes);
                break;
            case ImportEqualsDeclarationSyntax { ModuleReference: ExternalModuleReferenceSyntax externalModuleReference }:
                PlanNullishExpression(externalModuleReference.Expression);
                break;
        }
    }

    private void PlanNullishDeclarationList(VariableDeclarationListSyntax list)
    {
        foreach (var declaration in list.Declarations)
        {
            PlanNullishName(declaration.Name);
            if (declaration.Initializer is not null) PlanNullishExpression(declaration.Initializer);
        }
    }

    private void PlanNullishName(NameSyntax name)
    {
        switch (name)
        {
            case ComputedPropertyNameSyntax computed:
                PlanNullishExpression(computed.Expression);
                break;
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    if (element.PropertyName is not null) PlanNullishName(element.PropertyName);
                    PlanNullishName(element.Name);
                    if (element.Initializer is not null) PlanNullishExpression(element.Initializer);
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    if (element.PropertyName is not null) PlanNullishName(element.PropertyName);
                    PlanNullishName(element.Name);
                    if (element.Initializer is not null) PlanNullishExpression(element.Initializer);
                }

                break;
        }
    }

    private void PlanNullishImportAttributes(ImportAttributesSyntax? attributes)
    {
        if (attributes is null) return;
        foreach (var attribute in attributes.Attributes) PlanNullishExpression(attribute.Value);
    }

    private void PlanNullishParameters(IReadOnlyList<ParameterSyntax> parameters, object scopeKey)
    {
        RecordLegacyParameterList(scopeKey, parameters);
        foreach (var parameter in parameters)
        {
            PlanNullishDecorators(parameter);
            var previous = _planningParameterInitializer;
            _planningParameterInitializer = true;
            try
            {
                PlanNullishName(parameter.Name);
                if (parameter.Initializer is not null) PlanNullishExpression(parameter.Initializer);
            }
            finally
            {
                _planningParameterInitializer = previous;
            }
        }
    }

    private void PlanNullishFunction(
        IReadOnlyList<ParameterSyntax> parameters,
        BlockSyntax? body,
        ExpressionSyntax? arrowExpressionBody,
        ArrowFunctionSyntax? arrow = null)
    {
        if (body is null && arrowExpressionBody is null) return;
        var scopeKey = body is not null ? (object)body : arrow!;
        PlanInLegacyTempScope(scopeKey, () =>
        {
            ReserveObjectRestParameterTempNames(parameters);
            var reservation = ReserveBindingPatternParameterNames(scopeKey, parameters);
            PlanNullishParameters(parameters, scopeKey);
            CommitOrRollbackParameterReservation(reservation, scopeKey);
            if (body is not null) PlanNullishStatements(body.Statements);
            else PlanNullishExpression(arrowExpressionBody!);
        });
    }

    private void PlanNullishClass(SyntaxNode classNode, ClassDeclarationSyntax? declaration, ClassExpressionSyntax? expression = null)
    {
        var heritage = declaration?.HeritageClauses ?? expression!.HeritageClauses;
        var members = declaration?.Members ?? expression!.Members;
        PlanNullishClassHeritage(heritage);
        PlanNullishDecorators(classNode);
        var constructor = members.OfType<ConstructorDeclarationSyntax>().FirstOrDefault(static c => c.Body is not null);
        var constructorScope = constructor?.Body is { } body ? (object)body : classNode;
        if (constructor is not null)
        {
            PlanInLegacyTempScope(constructorScope, () => PlanNullishParameters(constructor.Parameters, constructorScope));
        }

        foreach (var member in members)
        {
            if (member is PropertyDeclarationSyntax property &&
                !IsStaticProperty(property) &&
                (property.Modifiers & (SyntaxModifiers.Declare | SyntaxModifiers.Abstract)) == 0)
            {
                PlanInLegacyTempScope(constructorScope, () =>
                {
                    PlanNullishName(property.Name);
                    if (property.Initializer is not null) PlanNullishExpression(property.Initializer);
                });
            }
        }

        if (constructor?.Body is { } constructorBody)
        {
            PlanInLegacyTempScope(constructorBody, () => PlanNullishStatements(constructorBody.Statements));
        }

        foreach (var member in members)
        {
            PlanNullishDecorators(member);
            switch (member)
            {
                case PropertyDeclarationSyntax property when IsStaticProperty(property):
                    PlanNullishName(property.Name);
                    if (property.Initializer is not null) PlanNullishExpression(property.Initializer);
                    break;
                case PropertyDeclarationSyntax property:
                    PlanInLegacyTempScope(classNode, () => PlanNullishName(property.Name));
                    break;
                case ConstructorDeclarationSyntax:
                    break;
                case MethodDeclarationSyntax method:
                    PlanInLegacyTempScope(method.Body ?? (object)method, () => PlanNullishName(method.Name));
                    PlanNullishFunction(method.Parameters, method.Body, null);
                    break;
                case GetAccessorDeclarationSyntax getter:
                    PlanInLegacyTempScope(getter.Body ?? (object)getter, () => PlanNullishName(getter.Name));
                    PlanNullishFunction(getter.Parameters, getter.Body, null);
                    break;
                case SetAccessorDeclarationSyntax setter:
                    PlanInLegacyTempScope(setter.Body ?? (object)setter, () => PlanNullishName(setter.Name));
                    PlanNullishFunction(setter.Parameters, setter.Body, null);
                    break;
                case ClassStaticBlockDeclarationSyntax staticBlock:
                    PlanInLegacyTempScope(staticBlock.Body, () => PlanNullishStatements(staticBlock.Body.Statements));
                    break;
            }
        }
    }

    private void PlanNullishClassHeritage(IReadOnlyList<HeritageClauseSyntax> heritageClauses)
    {
        foreach (var clause in heritageClauses)
        {
            foreach (var type in clause.Types) PlanNullishExpression(type.Expression);
        }
    }

    private void PlanNullishExpression(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case BinaryExpressionSyntax { OperatorToken: SyntaxKind.QuestionQuestionToken } binary:
                PlanNullishExpression(binary.Left);
                {
                    var left = new RawLegacy2020Ir(binary.Left);
                    if (IsSimpleCopiableExpression(binary.Left))
                    {
                        _legacy2020ExpressionPlans[binary] = new ConditionalLegacy2020Ir(
                            MakeNotNullCondition(left, left, invert: false),
                            left,
                            new RawLegacy2020Ir(binary.Right));
                    }
                    else
                    {
                        var tempName = AllocateNullishTempName();
                        var temp = new TempLegacy2020Ir(tempName);
                        _legacy2020ExpressionPlans[binary] = new ConditionalLegacy2020Ir(
                            MakeNotNullCondition(new AssignmentLegacy2020Ir(tempName, left), temp, invert: false),
                            temp,
                            new RawLegacy2020Ir(binary.Right));
                    }
                }

                PlanNullishExpression(binary.Right);
                return;

            case AssignmentExpressionSyntax
                {
                    OperatorToken: SyntaxKind.QuestionQuestionEqualsToken,
                } assignment when !IsTargetAtLeast(2020):
                PlanNullishExpression(assignment.Left);
                if (!IsSimpleCopiableExpression(UnwrapParentheses(assignment.Left)) &&
                    !_logicalResultTemps.ContainsKey(assignment))
                {
                    _logicalResultTemps[assignment] = AllocateNullishTempName();
                }

                PlanNullishExpression(assignment.Right);
                return;

            case IdentifierExpressionSyntax or ThisExpressionSyntax or SuperExpressionSyntax or LiteralExpressionSyntax or
                RegularExpressionLiteralSyntax or OmittedExpressionSyntax or JsxTextSyntax or MetaPropertySyntax:
                return;

            case PropertyAccessExpressionSyntax access:
                PlanNullishExpression(access.Expression);
                return;

            case ElementAccessExpressionSyntax element:
                PlanNullishExpression(element.Expression);
                PlanNullishExpression(element.ArgumentExpression);
                return;

            case CallExpressionSyntax call:
                PlanNullishExpression(call.Expression);
                foreach (var argument in call.Arguments) PlanNullishExpression(argument);
                return;

            case NewExpressionSyntax newExpression:
                PlanNullishExpression(newExpression.Expression);
                foreach (var argument in newExpression.Arguments) PlanNullishExpression(argument);
                return;

            case ArrayLiteralExpressionSyntax array:
                foreach (var element in array.Elements) PlanNullishExpression(element);
                return;

            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties)
                {
                    PlanNullishDecorators(property);
                    switch (property)
                    {
                        case PropertyAssignmentSyntax assignment:
                            PlanNullishName(assignment.Name);
                            PlanNullishExpression(assignment.Initializer);
                            break;
                        case ShorthandPropertyAssignmentSyntax { Initializer: not null } shorthand:
                            PlanNullishExpression(shorthand.Initializer);
                            break;
                        case SpreadAssignmentSyntax spread:
                            PlanNullishExpression(spread.Expression);
                            break;
                        case MethodDeclarationSyntax method:
                            PlanNullishName(method.Name);
                            PlanNullishFunction(method.Parameters, method.Body, null);
                            break;
                        case GetAccessorDeclarationSyntax getter:
                            PlanNullishName(getter.Name);
                            PlanNullishFunction(getter.Parameters, getter.Body, null);
                            break;
                        case SetAccessorDeclarationSyntax setter:
                            PlanNullishName(setter.Name);
                            PlanNullishFunction(setter.Parameters, setter.Body, null);
                            break;
                    }
                }

                return;

            case ParenthesizedExpressionSyntax parenthesized:
                PlanNullishExpression(parenthesized.Expression);
                return;

            case PrefixUnaryExpressionSyntax prefix:
                PlanNullishExpression(prefix.Operand);
                return;

            case PostfixUnaryExpressionSyntax postfix:
                PlanNullishExpression(postfix.Operand);
                return;

            case BinaryExpressionSyntax binary:
                PlanNullishExpression(binary.Left);
                PlanNullishExpression(binary.Right);
                return;

            case AssignmentExpressionSyntax assignment:
                PlanNullishExpression(assignment.Left);
                PlanNullishExpression(assignment.Right);
                return;

            case ConditionalExpressionSyntax conditional:
                PlanNullishExpression(conditional.Condition);
                PlanNullishExpression(conditional.WhenTrue);
                PlanNullishExpression(conditional.WhenFalse);
                return;

            case SpreadElementSyntax spread:
                PlanNullishExpression(spread.Expression);
                return;

            case TemplateExpressionSyntax template:
                foreach (var span in template.Spans) PlanNullishExpression(span.Expression);
                return;

            case TaggedTemplateExpressionSyntax tagged:
                PlanNullishExpression(tagged.Tag);
                PlanNullishExpression(tagged.Template);
                return;

            case ArrowFunctionSyntax arrow:
                if (arrow.Body is BlockSyntax arrowBlock) PlanNullishFunction(arrow.Parameters, arrowBlock, null, arrow);
                else PlanNullishFunction(arrow.Parameters, null, (ExpressionSyntax)arrow.Body, arrow);
                return;

            case FunctionExpressionSyntax function:
                PlanNullishFunction(function.Declaration.Parameters, function.Declaration.Body, null);
                return;

            case ClassExpressionSyntax classExpression:
                PlanNullishClass(classExpression, null, classExpression);
                return;

            case AsExpressionSyntax assertion:
                PlanNullishExpression(assertion.Expression);
                return;

            case TypeAssertionExpressionSyntax assertion:
                PlanNullishExpression(assertion.Expression);
                return;

            case NonNullExpressionSyntax nonNull:
                PlanNullishExpression(nonNull.Expression);
                return;

            case InstantiationExpressionSyntax instantiation:
                PlanNullishExpression(instantiation.Expression);
                return;

            case YieldExpressionSyntax { Expression: not null } yield:
                PlanNullishExpression(yield.Expression);
                return;

            case JsxElementSyntax jsxElement:
                PlanNullishExpression(jsxElement.OpeningElement);
                foreach (var child in jsxElement.Children) PlanNullishExpression(child);
                PlanNullishExpression(jsxElement.ClosingElement);
                return;

            case JsxSelfClosingElementSyntax jsxSelfClosing:
                PlanNullishExpression(jsxSelfClosing.TagName);
                PlanNullishExpression(jsxSelfClosing.Attributes);
                return;

            case JsxOpeningElementSyntax jsxOpening:
                PlanNullishExpression(jsxOpening.TagName);
                PlanNullishExpression(jsxOpening.Attributes);
                return;

            case JsxClosingElementSyntax jsxClosing:
                PlanNullishExpression(jsxClosing.TagName);
                return;

            case JsxAttributesSyntax jsxAttributes:
                foreach (var property in jsxAttributes.Attributes)
                {
                    switch (property)
                    {
                        case JsxAttributeSyntax { Initializer: not null } attribute:
                            PlanNullishExpression(attribute.Initializer);
                            break;
                        case JsxSpreadAttributeSyntax spreadAttribute:
                            PlanNullishExpression(spreadAttribute.Expression);
                            break;
                    }
                }

                return;

            case JsxFragmentSyntax fragment:
                foreach (var child in fragment.Children) PlanNullishExpression(child);
                return;

            case JsxExpressionSyntax { Expression: not null } jsxExpression:
                PlanNullishExpression(jsxExpression.Expression);
                return;
        }
    }

    // ---------------------------------------------------------------------
    // Temp declaration emission helpers.
    // ---------------------------------------------------------------------

    private void EmitOptionalChainTempDeclarations()
    {
        if (_optionalChainTempDeclarationsStorage is { Count: > 0 } declarations)
        {
            WriteTempDeclarationLine(declarations);
        }
    }

    private void EmitScopeTempDeclarations(
        object scopeKey,
        bool singleLine = false,
        bool includePrivate = true)
    {
        EmitTempDeclarationGroupForScope(scopeKey, _scopedOptionalChainTempDeclarationsStorage, singleLine);
        EmitTempDeclarationGroupForScope(scopeKey, _scopedNullishTempDeclarationsStorage, singleLine);
        if (includePrivate)
        {
            EmitPrivateOperationTempDeclarationsForScope(scopeKey, singleLine);
        }

        if (GetSuperArrowTempDeclarations(scopeKey) is { Count: > 0 } superTemps)
        {
            WriteTempDeclarationGroupInline(superTemps.ToList(), singleLine);
        }

        if (_scopedLogicalTempDeclarationsStorage is { } scopedLogical &&
            scopedLogical.TryGetValue(scopeKey, out var logical))
        {
            WriteTempDeclarationGroupInline(logical, singleLine);
        }
    }

    private void EmitTempDeclarationGroupForScope(
        object scopeKey,
        Dictionary<object, List<string>>? groups,
        bool singleLine)
    {
        if (groups is not null && groups.TryGetValue(scopeKey, out var names) && names.Count > 0)
        {
            WriteTempDeclarationGroupInline(names, singleLine);
        }
    }

    private void WriteTempDeclarationLine(List<string> names)
    {
        if (names.Count == 0) return;
        _writer.Write("var ");
        _writer.Write(string.Join(", ", names));
        _writer.WriteLine(";");
    }

    private void WriteTempDeclarationGroupInline(List<string> names, bool singleLine)
    {
        if (names.Count == 0) return;
        _writer.Write("var ");
        _writer.Write(string.Join(", ", names));
        _writer.Write(';');
        if (!singleLine)
        {
            _writer.WriteLine();
        }
        else
        {
            _writer.Write(' ');
        }
    }

    private void EmitHoistedParameterPrologues(object scopeKey, bool singleLine = false)
    {
        if (_hoistedParameterProloguesByScopeStorage is not { } prologues ||
            !prologues.TryGetValue(scopeKey, out var parameters) ||
            parameters.Count == 0)
        {
            return;
        }

        foreach (var parameter in parameters)
        {
            if (_hoistedParameterTempNamesStorage is { } tempNames &&
                tempNames.TryGetValue(parameter, out var tempName))
            {
                _writer.Write("var ");
                EmitBindingName(parameter.Name);
                _writer.Write(" = ");
                _writer.Write(tempName);
                if (parameter.Initializer is not null)
                {
                    _writer.Write(" === void 0 ? ");
                    WriteExpression(parameter.Initializer);
                    _writer.Write(" : ");
                    _writer.Write(tempName);
                }

                _writer.Write(';');
            }
            else
            {
                var name = (IdentifierNameSyntax)parameter.Name;
                _writer.Write("if (");
                WriteIdentifier(name);
                _writer.Write(" === void 0) { ");
                WriteIdentifier(name);
                _writer.Write(" = ");
                WriteExpression(parameter.Initializer!);
                _writer.Write("; }");
            }

            if (singleLine) _writer.Write(' ');
            else _writer.WriteLine();
        }
    }
}
