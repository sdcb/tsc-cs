using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Semantic;

public sealed partial class Checker
{
    private enum JumpContextKind
    {
        FunctionBoundary,
        Iteration,
        Switch,
        Label,
    }

    private sealed class JumpContext(
        JumpContextKind kind,
        string? label = null,
        bool labelTargetsIteration = false,
        string[]? loopLabels = null)
    {
        public JumpContextKind Kind { get; } = kind;

        public string? Label { get; } = label;

        public bool LabelTargetsIteration { get; } = labelTargetsIteration;

        public string[]? LoopLabels { get; } = loopLabels;

        public bool Referenced { get; set; }
    }

    private readonly Stack<JumpContext> _jumpContexts = new();
    private PrefixUnaryExpressionSyntax? _capturedTypeofSwitchExpression;
    private TsType? _capturedTypeofSwitchOperandType;

    private FlowResult CheckLabeledStatement(LabeledStatementSyntax statement)
    {
        var labelName = statement.Label.Value;
        foreach (var context in _jumpContexts)
        {
            if (context.Kind == JumpContextKind.FunctionBoundary)
            {
                break;
            }

            if (context.Kind == JumpContextKind.Label &&
                string.Equals(context.Label, labelName, StringComparison.Ordinal))
            {
                Report(statement.Label.Span, 1114, DiagnosticMessages.Format(1114, labelName));
                break;
            }
        }

        var labelContext = new JumpContext(
            JumpContextKind.Label,
            labelName,
            IsIterationStatement(statement.Statement));
        _jumpContexts.Push(labelContext);
        try
        {
            var result = CheckStatement(statement.Statement);
            var labelUsed =
                result.Breaks.Any(breakState =>
                    !breakState.IsUnreachable &&
                    string.Equals(breakState.JumpLabel, labelName, StringComparison.Ordinal)) ||
                result.Continues.Any(continueState =>
                    !continueState.IsUnreachable &&
                    string.Equals(continueState.JumpLabel, labelName, StringComparison.Ordinal));
            if (result.Breaks.Count > 0)
            {
                // A break targeting this label resumes after the labeled statement.
                var remainingBreaks = new List<FlowState>();
                foreach (var breakState in result.Breaks)
                {
                    if (!string.Equals(
                            breakState.JumpLabel,
                            statement.Label.Value,
                            StringComparison.Ordinal))
                    {
                        remainingBreaks.Add(breakState);
                        continue;
                    }

                    breakState.JumpKind = FlowJumpKind.None;
                    breakState.JumpLabel = null;
                    result.Normals.AddLoopExit(breakState);
                }

                result.Breaks.Clear();
                result.Breaks.AddRange(remainingBreaks);
            }

            if (!labelUsed && !labelContext.Referenced && Options?.AllowUnusedLabels == false)
            {
                Report(statement.Label.Span, 7028, DiagnosticMessages.Format(7028));
            }

            return result;
        }
        finally
        {
            _jumpContexts.Pop();
        }
    }

    private FlowResult CheckSwitchStatement(SwitchStatementSyntax statement)
    {
        TsType switchType;
        TsType? typeofSwitchOperandType = null;
        var typeofSwitchExpression = GetTypeofSwitchExpression(statement.Expression);
        if (typeofSwitchExpression is null)
        {
            switchType = CheckExpression(statement.Expression);
        }
        else
        {
            var previousExpression = _capturedTypeofSwitchExpression;
            var previousOperandType = _capturedTypeofSwitchOperandType;
            _capturedTypeofSwitchExpression = typeofSwitchExpression;
            _capturedTypeofSwitchOperandType = null;
            try
            {
                switchType = CheckExpression(statement.Expression);
                typeofSwitchOperandType = _capturedTypeofSwitchOperandType;
            }
            finally
            {
                _capturedTypeofSwitchExpression = previousExpression;
                _capturedTypeofSwitchOperandType = previousOperandType;
            }
        }

        var entryState = _flow.Clone();
        if (IsTrueSwitchExpression(statement.Expression))
        {
            return CheckTrueSwitchStatement(statement, switchType, entryState);
        }

        var result = new FlowResult();
        FlowState? fallthrough = null;
        var noMatchState = entryState.Clone();
        var hasDefault = false;
        var allCaseTypesUnit = true;
        var exhaustiveTypeofSwitch = IsExhaustiveTypeofSwitch(statement, typeofSwitchOperandType);
        _localScopes.Push(new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
        _jumpContexts.Push(new JumpContext(JumpContextKind.Switch));
        try
        {
            for (var clauseIndex = 0; clauseIndex < statement.Clauses.Count; clauseIndex++)
            {
                var clause = statement.Clauses[clauseIndex];
                var clauseEntry = noMatchState.Clone();
                if (clause is CaseClauseSyntax caseClause)
                {
                    _flow = entryState.Clone();
                    var checkedCaseType = CheckExpression(caseClause.Expression);
                    ReportNonComparableSwitchCase(caseClause.Expression, checkedCaseType, switchType);

                    var evaluatedConstant =
                        TryEvalComparisonValue(caseClause.Expression, out var literalCaseValue);
                    var caseTypeIsUnit = evaluatedConstant ||
                        IsDiscriminantLiteralFlowType(checkedCaseType);
                    allCaseTypesUnit &= caseTypeIsUnit;
                    if (caseTypeIsUnit)
                    {
                        var caseValue = evaluatedConstant ? literalCaseValue : checkedCaseType;
                        ApplySwitchCaseNarrowing(
                            clauseEntry,
                            statement.Expression,
                            caseValue,
                            equal: true,
                            caseClause.Expression);
                        ApplySwitchCaseNarrowing(
                            noMatchState,
                            statement.Expression,
                            caseValue,
                            equal: false,
                            caseClause.Expression);
                    }
                }
                else if (clause is DefaultClauseSyntax defaultClause)
                {
                    if (hasDefault)
                    {
                        Report(defaultClause.Span, 1113, DiagnosticMessages.Format(1113));
                    }
                    else
                    {
                        hasDefault = true;
                    }
                }

                _flow = fallthrough is null
                    ? clauseEntry
                    : MergeStates([clauseEntry, fallthrough]) ?? fallthrough.Clone();
                var clauseNormals = new List<FlowState> { _flow.Clone() };
                var reportedUnreachable = false;
                var preserveLabelReferences = clauseNormals.Any(static state =>
                    state.IsUnreachable && state.PreserveLabelReferencesWhenUnreachable);
                foreach (var child in clause.Statements)
                {
                    if (clauseNormals.Count == 0 || clauseNormals.All(static state => state.IsUnreachable))
                    {
                        var preserveForChild = clauseNormals.Count > 0
                            ? clauseNormals.Any(static state =>
                                state.IsUnreachable && state.PreserveLabelReferencesWhenUnreachable)
                            : preserveLabelReferences;
                        preserveLabelReferences = preserveForChild;
                        CheckUnreachableStatement(child, ref reportedUnreachable, preserveForChild, _flow);
                        clauseNormals.Clear();
                        continue;
                    }

                    reportedUnreachable = false;

                    _flow = MergeStates(clauseNormals) ?? new FlowState { IsUnreachable = true };
                    var childResult = CheckStatement(child);
                    var checkerOnlyTermination = childResult.Terminating.Any(static state =>
                        state.PreserveLabelReferencesWhenUnreachable);
                    result.Terminating.AddRange(childResult.Terminating);
                    result.Breaks.AddRange(childResult.Breaks);
                    result.Continues.AddRange(childResult.Continues);
                    clauseNormals = childResult.Normals.ToList();
                    if (clauseNormals.Count == 0)
                    {
                        preserveLabelReferences = checkerOnlyTermination;
                    }
                }

                fallthrough = MergeStates(clauseNormals);
                if (Options?.NoFallthroughCasesInSwitch == true &&
                    clauseIndex + 1 < statement.Clauses.Count &&
                    clause.Statements.Count > 0 &&
                    clauseNormals.Any(static state => !state.IsUnreachable))
                {
                    Report(clause.Span, 7029, DiagnosticMessages.Format(7029));
                }
            }

            // Only normal completion of the final clause (including fallthrough from earlier
            // clauses) reaches the statement after the switch. Empty case labels are merely
            // entry labels for the next clause and must not become switch exits by themselves.
            if (fallthrough is not null)
            {
                result.Normals.Add(fallthrough);
            }

            var passThroughBreaks = new List<FlowState>();
            foreach (var breakState in result.Breaks)
            {
                if (breakState.JumpLabel is not null)
                {
                    passThroughBreaks.Add(breakState);
                    continue;
                }

                ClearJumpTarget(breakState);
                result.Normals.Add(breakState);
            }

            result.Breaks.Clear();
            result.Breaks.AddRange(passThroughBreaks);
            if (!hasDefault &&
                !exhaustiveTypeofSwitch &&
                (!allCaseTypesUnit ||
                 !IsFlowExpressionUnreachable(noMatchState, statement.Expression)))
            {
                result.Normals.Add(noMatchState);
            }

            if (MergeStates(result.Normals) is { } mergedNormal)
            {
                _flow = mergedNormal;
            }
            else
            {
                _flow = noMatchState.Clone();
                _flow.IsUnreachable = true;
            }

            return result;
        }
        finally
        {
            _jumpContexts.Pop();
            _localScopes.Pop();
        }
    }

    private static bool IsTrueSwitchExpression(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression is LiteralExpressionSyntax { Kind: SyntaxKind.TrueLiteralExpression };
    }

    private static PrefixUnaryExpressionSyntax? GetTypeofSwitchExpression(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression is PrefixUnaryExpressionSyntax { OperatorToken: SyntaxKind.TypeOfKeyword } typeofExpression
            ? typeofExpression
            : null;
    }

    // Provenance: pinned typescript-go internal/checker/flow.go
    // computeExhaustiveSwitchStatement/getSwitchClauseTypeOfWitnesses. Any non-string-literal-like
    // case invalidates the witness set, and top-type operands require every typeof witness.
    private static bool IsExhaustiveTypeofSwitch(SwitchStatementSyntax statement, TsType? operandType)
    {
        if (operandType is null)
        {
            return false;
        }

        var constraint = TypeRelations.Materialize(operandType);
        for (var depth = 0;
             depth < 64 && constraint is TypeParameterType { Constraint: not null } typeParameter;
             depth++)
        {
            constraint = TypeRelations.Materialize(typeParameter.Constraint);
        }

        var isTopType = constraint.IsAny ||
            constraint is PrimitiveType { DisplayName: "unknown" } ||
            constraint is UnionType union &&
            union.Types.Any(member =>
            {
                var materialized = TypeRelations.Materialize(member);
                return materialized.IsAny || materialized is PrimitiveType { DisplayName: "unknown" };
            });
        if (!isTopType)
        {
            return false;
        }

        var witnesses = new HashSet<string>(StringComparer.Ordinal);
        foreach (var clause in statement.Clauses)
        {
            if (clause is not CaseClauseSyntax caseClause)
            {
                continue;
            }

            if (caseClause.Expression is not LiteralExpressionSyntax literal ||
                literal.Kind is not (SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral))
            {
                return false;
            }

            var value = literal.CookedValue;
            if (value is "undefined" or "object" or "boolean" or "number" or
                "bigint" or "string" or "symbol" or "function")
            {
                witnesses.Add(value);
            }
        }

        return witnesses.Count == 8;
    }

    private FlowResult CheckTrueSwitchStatement(
        SwitchStatementSyntax statement,
        TsType switchType,
        FlowState entryState)
    {
        var result = new FlowResult();
        _localScopes.Push(new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
        _jumpContexts.Push(new JumpContext(JumpContextKind.Switch));
        try
        {
            var caseEqualStates = new Dictionary<CaseClauseSyntax, FlowState>();
            var noMatchState = entryState.Clone();
            var hasDefault = false;
            var hasLiteralTrueCase = false;
            for (var clauseIndex = 0; clauseIndex < statement.Clauses.Count; clauseIndex++)
            {
                var clause = statement.Clauses[clauseIndex];
                if (clause is not CaseClauseSyntax caseClause)
                {
                    if (clause is DefaultClauseSyntax defaultClause)
                    {
                        if (hasDefault)
                        {
                            Report(defaultClause.Span, 1113, DiagnosticMessages.Format(1113));
                        }
                        else
                        {
                            hasDefault = true;
                        }
                    }

                    continue;
                }

                _flow = entryState.Clone();
                var checkedCaseType = CheckExpression(caseClause.Expression);
                ReportNonComparableSwitchCase(caseClause.Expression, checkedCaseType, switchType);
                if (TryEvalComparisonValue(caseClause.Expression, out var evaluatedLiteralCase) &&
                    TypeRelations.Materialize(evaluatedLiteralCase) is LiteralType
                    {
                        BaseType.DisplayName: "boolean",
                        Value: "true",
                    })
                {
                    hasLiteralTrueCase = true;
                }

                var afterCaseExpression = noMatchState.Clone();
                caseEqualStates[caseClause] = NarrowCheckerStateForCondition(
                    afterCaseExpression,
                    caseClause.Expression,
                    whenTrue: true);
                noMatchState = NarrowCheckerStateForCondition(
                    afterCaseExpression,
                    caseClause.Expression,
                    whenTrue: false);
            }

            var defaultEntry = noMatchState.Clone();
            FlowState? fallthrough = null;
            for (var clauseIndex = 0; clauseIndex < statement.Clauses.Count; clauseIndex++)
            {
                var clause = statement.Clauses[clauseIndex];
                var directEntry = clause is CaseClauseSyntax caseClause
                    ? caseEqualStates[caseClause]
                    : defaultEntry;
                _flow = fallthrough is null
                    ? directEntry.Clone()
                    : MergeStates([directEntry.Clone(), fallthrough]) ?? fallthrough.Clone();
                var clauseNormals = new List<FlowState> { _flow.Clone() };
                var reportedUnreachable = false;
                var preserveLabelReferences = clauseNormals.Any(static state =>
                    state.IsUnreachable && state.PreserveLabelReferencesWhenUnreachable);
                foreach (var child in clause.Statements)
                {
                    if (clauseNormals.Count == 0 || clauseNormals.All(static state => state.IsUnreachable))
                    {
                        var preserveForChild = clauseNormals.Count > 0
                            ? clauseNormals.Any(static state =>
                                state.IsUnreachable && state.PreserveLabelReferencesWhenUnreachable)
                            : preserveLabelReferences;
                        preserveLabelReferences = preserveForChild;
                        CheckUnreachableStatement(child, ref reportedUnreachable, preserveForChild, _flow);
                        clauseNormals.Clear();
                        continue;
                    }

                    reportedUnreachable = false;

                    _flow = MergeStates(clauseNormals) ?? new FlowState { IsUnreachable = true };
                    var childResult = CheckStatement(child);
                    var checkerOnlyTermination = childResult.Terminating.Any(static state =>
                        state.PreserveLabelReferencesWhenUnreachable);
                    result.Terminating.AddRange(childResult.Terminating);
                    result.Breaks.AddRange(childResult.Breaks);
                    result.Continues.AddRange(childResult.Continues);
                    clauseNormals = childResult.Normals.ToList();
                    if (clauseNormals.Count == 0)
                    {
                        preserveLabelReferences = checkerOnlyTermination;
                    }
                }

                fallthrough = MergeStates(clauseNormals);
                if (Options?.NoFallthroughCasesInSwitch == true &&
                    clauseIndex + 1 < statement.Clauses.Count &&
                    clause.Statements.Count > 0 &&
                    clauseNormals.Any(static state => !state.IsUnreachable))
                {
                    Report(clause.Span, 7029, DiagnosticMessages.Format(7029));
                }
            }

            if (fallthrough is not null)
            {
                result.Normals.Add(fallthrough);
            }

            var passThroughBreaks = new List<FlowState>();
            foreach (var breakState in result.Breaks)
            {
                if (breakState.JumpLabel is not null)
                {
                    passThroughBreaks.Add(breakState);
                    continue;
                }

                ClearJumpTarget(breakState);
                result.Normals.Add(breakState);
            }

            result.Breaks.Clear();
            result.Breaks.AddRange(passThroughBreaks);
            if (!hasDefault && !hasLiteralTrueCase)
            {
                result.Normals.Add(noMatchState);
            }

            _flow = MergeStates(result.Normals) ?? new FlowState { IsUnreachable = true };
            return result;
        }
        finally
        {
            _jumpContexts.Pop();
            _localScopes.Pop();
        }
    }

    private static bool IsFlowStateImpossible(FlowState state)
    {
        if (state.IsUnreachable)
        {
            return true;
        }

        foreach (var type in state.Narrowed.Values)
        {
            if (TypeRelations.Materialize(type) is PrimitiveType { IsNever: true })
            {
                return true;
            }
        }

        foreach (var type in state.Paths.Values)
        {
            if (TypeRelations.Materialize(type) is PrimitiveType { IsNever: true })
            {
                return true;
            }
        }

        return false;
    }

    private void ReportNonComparableSwitchCase(
        ExpressionSyntax caseExpression,
        TsType checkedCaseType,
        TsType switchType)
    {
        if (TypeRelations.AreComparable(switchType, checkedCaseType))
        {
            return;
        }

        var message = DiagnosticMessages.Format(
            2678,
            checkedCaseType.DisplayName,
            switchType.DisplayName);
        if (TypeRelations.Materialize(checkedCaseType) is UnionType union)
        {
            for (var i = union.Types.Count - 1; i >= 0; i--)
            {
                var member = union.Types[i];
                if (!TypeRelations.AreComparable(switchType, member))
                {
                    message += "\n  " + DiagnosticMessages.Format(
                        2678,
                        member.DisplayName,
                        switchType.DisplayName);
                    break;
                }
            }
        }

        Report(caseExpression.Span, 2678, message);
    }

    private bool IsFlowExpressionUnreachable(FlowState state, ExpressionSyntax expression)
    {
        if (TryUnwrapTypeof(expression, out var typeofOperand))
        {
            expression = typeofOperand;
        }

        if (!TryGetFlowPath(expression, out var path) || path.Root is null)
        {
            return false;
        }

        if (state.Narrowed.TryGetValue(path.Root, out var rootType) &&
            TypeRelations.Materialize(rootType) is PrimitiveType { IsNever: true })
        {
            return true;
        }

        return path.Property is not null &&
            state.Paths.TryGetValue(path, out var propertyType) &&
            TypeRelations.Materialize(propertyType) is PrimitiveType { IsNever: true };
    }

    private bool ValidateJumpStatement(StatementSyntax statement, IdentifierNameSyntax? label, bool isContinue)
    {
        _flow.JumpKind = isContinue ? FlowJumpKind.Continue : FlowJumpKind.Break;
        _flow.JumpLabel = label?.Value;
        // Mirrors checkGrammarBreakOrContinueStatement in the pinned typescript-go checker:
        // walk outward from the jump until a matching target is found or a function-like
        // boundary is crossed.
        foreach (var context in _jumpContexts)
        {
            switch (context.Kind)
            {
                case JumpContextKind.FunctionBoundary:
                    Report(statement.Span, 1107, DiagnosticMessages.Format(1107));
                    return false;
                case JumpContextKind.Label when label is not null && context.Label == label.Value:
                    if (!_flow.IsUnreachable || _flow.PreserveLabelReferencesWhenUnreachable)
                    {
                        context.Referenced = true;
                    }

                    if (isContinue && !context.LabelTargetsIteration)
                    {
                        Report(statement.Span, 1115, DiagnosticMessages.Format(1115));
                        return false;
                    }

                    return true;
                case JumpContextKind.Switch when !isContinue && label is null:
                    return true;
                case JumpContextKind.Iteration when label is null:
                    return true;
            }
        }

        if (label is not null)
        {
            var code = isContinue ? 1115 : 1116;
            Report(statement.Span, code, DiagnosticMessages.Format(code));
        }
        else
        {
            var code = isContinue ? 1104 : 1105;
            Report(statement.Span, code, DiagnosticMessages.Format(code));
        }

        return false;
    }

    private static bool IsIterationStatement(StatementSyntax statement)
    {
        while (statement is LabeledStatementSyntax labeled)
        {
            statement = labeled.Statement;
        }

        return statement is WhileStatementSyntax or DoStatementSyntax or ForStatementSyntax or
            ForInStatementSyntax or ForOfStatementSyntax;
    }

    private JumpContext PushIterationContext()
    {
        var labels = new List<string>();
        foreach (var context in _jumpContexts)
        {
            if (context.Kind != JumpContextKind.Label ||
                !context.LabelTargetsIteration ||
                context.Label is null)
            {
                break;
            }

            labels.Add(context.Label);
        }

        var iteration = new JumpContext(
            JumpContextKind.Iteration,
            loopLabels: labels.Count == 0 ? null : labels.ToArray());
        _jumpContexts.Push(iteration);
        return iteration;
    }

    private bool IsContinueConsumedByCurrentIteration(FlowState state)
    {
        if (state.JumpLabel is null)
        {
            return true;
        }

        return _jumpContexts.Count > 0 &&
            _jumpContexts.Peek().LoopLabels?.Contains(state.JumpLabel, StringComparer.Ordinal) == true;
    }

    private static void ClearJumpTarget(FlowState state)
    {
        state.JumpKind = FlowJumpKind.None;
        state.JumpLabel = null;
    }
}
