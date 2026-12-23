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
        CheckExpression(statement.Expression);
        var entryState = _flow.Clone();
        var result = new FlowResult();
        FlowState? fallthrough = null;
        _localScopes.Push(new Dictionary<string, ValueSymbol>(StringComparer.Ordinal));
        _jumpContexts.Push(new JumpContext(JumpContextKind.Switch));
        try
        {
            foreach (var clause in statement.Clauses)
            {
                if (clause is CaseClauseSyntax caseClause)
                {
                    _flow = entryState.Clone();
                    CheckExpression(caseClause.Expression);
                }

                _flow = fallthrough is null
                    ? entryState.Clone()
                    : MergeStates([entryState, fallthrough]) ?? fallthrough.Clone();
                var clauseNormals = new List<FlowState> { _flow.Clone() };
                foreach (var child in clause.Statements)
                {
                    _flow = MergeStates(clauseNormals) ?? new FlowState { IsUnreachable = true };
                    var childResult = CheckStatement(child);
                    result.Terminating.AddRange(childResult.Terminating);
                    result.Breaks.AddRange(childResult.Breaks);
                    result.Continues.AddRange(childResult.Continues);
                    clauseNormals = childResult.Normals;
                    if (clauseNormals.Count == 0)
                    {
                        break;
                    }
                }

                result.Normals.AddRange(clauseNormals);
                fallthrough = MergeStates(clauseNormals);
            }

            result.Normals.AddRange(result.Breaks);
            result.Breaks.Clear();
            result.Normals.Add(entryState.Clone());
            _flow = MergeStates(result.Normals) ?? new FlowState { IsUnreachable = true };
            return result;
        }
        finally
        {
            _jumpContexts.Pop();
            _localScopes.Pop();
        }
    }

    private void ValidateJumpStatement(StatementSyntax statement, IdentifierNameSyntax? label, bool isContinue)
    {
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
