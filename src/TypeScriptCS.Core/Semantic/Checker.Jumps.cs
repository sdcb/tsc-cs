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

    private readonly record struct JumpContext(
        JumpContextKind Kind,
        string? Label = null,
        bool LabelTargetsIteration = false);

    private readonly Stack<JumpContext> _jumpContexts = new();

    private FlowResult CheckLabeledStatement(LabeledStatementSyntax statement)
    {
        _jumpContexts.Push(new JumpContext(
            JumpContextKind.Label,
            statement.Label.Value,
            IsIterationStatement(statement.Statement)));
        try
        {
            var result = CheckStatement(statement.Statement);
            if (result.Breaks.Count > 0)
            {
                // A break targeting this label resumes after the labeled statement.
                foreach (var breakState in result.Breaks)
                {
                    breakState.JumpKind = FlowJumpKind.None;
                }

                result.Normals.AddRange(result.Breaks);
                result.Breaks.Clear();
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
        var switchType = CheckExpression(statement.Expression);
        var entryState = _flow.Clone();
        if (IsTrueSwitchExpression(statement.Expression))
        {
            return CheckTrueSwitchStatement(statement, switchType, entryState);
        }

        var result = new FlowResult();
        FlowState? fallthrough = null;
        var priorCaseValues = new List<TsType>();
        var hasDefault = false;
        _localScopes.Push(new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
        _jumpContexts.Push(new JumpContext(JumpContextKind.Switch));
        try
        {
            foreach (var clause in statement.Clauses)
            {
                var clauseEntry = entryState.Clone();
                foreach (var priorValue in priorCaseValues)
                {
                    ApplySwitchCaseNarrowing(clauseEntry, statement.Expression, priorValue, equal: false);
                }

                if (clause is CaseClauseSyntax caseClause)
                {
                    _flow = entryState.Clone();
                    var checkedCaseType = CheckExpression(caseClause.Expression);
                    if (!TypeRelations.AreComparable(switchType, checkedCaseType))
                    {
                        Report(
                            caseClause.Expression.Span,
                            2678,
                            DiagnosticMessages.Format(2678, checkedCaseType.DisplayName, switchType.DisplayName));
                    }

                    var caseValue = TryEvalComparisonValue(caseClause.Expression, out var literalCaseValue)
                        ? literalCaseValue
                        : checkedCaseType;
                    ApplySwitchCaseNarrowing(clauseEntry, statement.Expression, caseValue, equal: true);
                    priorCaseValues.Add(caseValue);
                }
                else
                {
                    hasDefault = true;
                }

                _flow = fallthrough is null
                    ? clauseEntry
                    : MergeStates([clauseEntry, fallthrough]) ?? fallthrough.Clone();
                var clauseNormals = new List<FlowState> { _flow.Clone() };
                foreach (var child in clause.Statements)
                {
                    _flow = MergeStates(clauseNormals) ?? new FlowState { IsUnreachable = true };
                    var childResult = CheckStatement(child);
                    result.Terminating.AddRange(childResult.Terminating);
                    result.Breaks.AddRange(childResult.Breaks);
                    result.Continues.AddRange(childResult.Continues);
                    clauseNormals = childResult.Normals.ToList();
                    if (clauseNormals.Count == 0)
                    {
                        break;
                    }
                }

                fallthrough = MergeStates(clauseNormals);
            }

            // Only normal completion of the final clause (including fallthrough from earlier
            // clauses) reaches the statement after the switch. Empty case labels are merely
            // entry labels for the next clause and must not become switch exits by themselves.
            if (fallthrough is not null)
            {
                result.Normals.Add(fallthrough);
            }

            foreach (var breakState in result.Breaks)
            {
                breakState.JumpKind = FlowJumpKind.None;
            }

            result.Normals.AddRange(result.Breaks);
            result.Breaks.Clear();
            if (!hasDefault)
            {
                var residual = entryState.Clone();
                foreach (var value in priorCaseValues)
                {
                    ApplySwitchCaseNarrowing(residual, statement.Expression, value, equal: false);
                }

                if (!IsFlowExpressionUnreachable(residual, statement.Expression))
                {
                    result.Normals.Add(residual);
                }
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

    private static bool IsTrueSwitchExpression(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression is LiteralExpressionSyntax { Kind: SyntaxKind.TrueLiteralExpression };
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
            foreach (var clause in statement.Clauses)
            {
                if (clause is not CaseClauseSyntax caseClause)
                {
                    hasDefault = true;
                    continue;
                }

                _flow = noMatchState.Clone();
                var checkedCaseType = CheckExpression(caseClause.Expression);
                if (!TypeRelations.AreComparable(switchType, checkedCaseType))
                {
                    Report(
                        caseClause.Expression.Span,
                        2678,
                        DiagnosticMessages.Format(2678, checkedCaseType.DisplayName, switchType.DisplayName));
                }

                var afterCaseExpression = _flow.Clone();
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
            foreach (var clause in statement.Clauses)
            {
                var directEntry = clause is CaseClauseSyntax caseClause
                    ? caseEqualStates[caseClause]
                    : defaultEntry;
                _flow = fallthrough is null
                    ? directEntry.Clone()
                    : MergeStates([directEntry.Clone(), fallthrough]) ?? fallthrough.Clone();
                var clauseNormals = new List<FlowState> { _flow.Clone() };
                foreach (var child in clause.Statements)
                {
                    _flow = MergeStates(clauseNormals) ?? new FlowState { IsUnreachable = true };
                    var childResult = CheckStatement(child);
                    result.Terminating.AddRange(childResult.Terminating);
                    result.Breaks.AddRange(childResult.Breaks);
                    result.Continues.AddRange(childResult.Continues);
                    clauseNormals = childResult.Normals.ToList();
                    if (clauseNormals.Count == 0)
                    {
                        break;
                    }
                }

                fallthrough = MergeStates(clauseNormals);
            }

            if (fallthrough is not null)
            {
                result.Normals.Add(fallthrough);
            }

            foreach (var breakState in result.Breaks)
            {
                breakState.JumpKind = FlowJumpKind.None;
            }

            result.Normals.AddRange(result.Breaks);
            result.Breaks.Clear();
            if (!hasDefault && !IsFlowStateImpossible(noMatchState))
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

    private bool IsFlowExpressionUnreachable(FlowState state, ExpressionSyntax expression)
    {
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

    private void ValidateJumpStatement(StatementSyntax statement, IdentifierNameSyntax? label, bool isContinue)
    {
        _flow.JumpKind = isContinue ? FlowJumpKind.Continue : FlowJumpKind.Break;
        // Mirrors checkGrammarBreakOrContinueStatement in the pinned typescript-go checker:
        // walk outward from the jump until a matching target is found or a function-like
        // boundary is crossed.
        foreach (var context in _jumpContexts)
        {
            switch (context.Kind)
            {
                case JumpContextKind.FunctionBoundary:
                    Report(statement.Span, 1107, DiagnosticMessages.Format(1107));
                    return;
                case JumpContextKind.Label when label is not null && context.Label == label.Value:
                    if (isContinue && !context.LabelTargetsIteration)
                    {
                        Report(statement.Span, 1115, DiagnosticMessages.Format(1115));
                    }

                    return;
                case JumpContextKind.Switch when !isContinue && label is null:
                    return;
                case JumpContextKind.Iteration when label is null:
                    return;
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
}
