using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private sealed record StaticBlockSuperUpdatePlan(
        ExpressionSyntax Target,
        string? KeyTempName,
        string? ResultTempName,
        string OperationTempName,
        bool IsPrefix,
        string Operator);

    private bool _needsAwaiterHelper;
    private int _asyncArgumentsIndex;
    private string? _asyncArgumentsCaptureName;
    private int _asyncAwaitDownlevelDepth;
    private Dictionary<object, List<string>>? _staticBlockSuperArrowTempDeclarations;
    private Dictionary<AssignmentExpressionSyntax, string>? _staticBlockSuperNullishTemps;

    private const string AwaiterHelperText =
        "var __awaiter = (this && this.__awaiter) || function (thisArg, _arguments, P, generator) {\n" +
        "    function adopt(value) { return value instanceof P ? value : new P(function (resolve) { resolve(value); }); }\n" +
        "    return new (P || (P = Promise))(function (resolve, reject) {\n" +
        "        function fulfilled(value) { try { step(generator.next(value)); } catch (e) { reject(e); } }\n" +
        "        function rejected(value) { try { step(generator[\"throw\"](value)); } catch (e) { reject(e); } }\n" +
        "        function step(result) { result.done ? resolve(result.value) : adopt(result.value).then(fulfilled, rejected); }\n" +
        "        step((generator = generator.apply(thisArg, _arguments || [])).next());\n" +
        "    });\n" +
        "};";

    private bool ShouldDownlevelAsyncFunctions => _targetVersion < 2017;

    private bool ShouldDownlevelAwaitExpression() =>
        _targetVersion < 2017 &&
        (_asyncAwaitDownlevelDepth > 0 || _classStaticBlockAwaitDepth > 0);

    private void ScanForAwaiterHelper(SourceFileSyntax sourceFile)
    {
        _needsAwaiterHelper = false;
        if (!ShouldDownlevelAsyncFunctions)
        {
            return;
        }

        var scanner = new Scanner(sourceFile.Source, new TypeScriptCS.Diagnostics.DiagnosticBag());
        scanner.NextToken();
        var previousWasAsync = false;
        while (scanner.Token.Kind != SyntaxKind.EndOfFileToken)
        {
            var kind = scanner.Token.Kind;
            if (previousWasAsync && kind == SyntaxKind.FunctionKeyword)
            {
                _needsAwaiterHelper = true;
                return;
            }

            previousWasAsync = kind == SyntaxKind.AsyncKeyword;
            scanner.NextToken();
        }
    }

    private string AllocateAsyncArgumentsName()
    {
        while (true)
        {
            var candidate = "arguments_" + _asyncArgumentsIndex++;
            if (_reservedIdentifiers.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private static bool ContainsDirectArguments(SyntaxNode body) =>
        ContainsDirectMatching(body, static current => current is IdentifierExpressionSyntax { Value: "arguments" });

    private static bool ContainsDirectThis(SyntaxNode body) =>
        ContainsDirectMatching(body, static current => current is ThisExpressionSyntax);

    private static bool ContainsDirectMatching(SyntaxNode body, Func<SyntaxNode, bool> predicate)
    {
        var found = false;
        Walk(body, current =>
        {
            if (current is ClassDeclarationSyntax or ClassExpressionSyntax or
                FunctionDeclarationSyntax or FunctionExpressionSyntax or
                ClassStaticBlockDeclarationSyntax)
            {
                return false;
            }

            if (predicate(current))
            {
                found = true;
                return false;
            }

            return true;
        });
        return found;
    }

    private void EmitDownleveledAsyncFunctionDeclaration(FunctionDeclarationSyntax function, string? nameOverride)
    {
        _writer.Write("function");
        if (nameOverride is not null)
        {
            _writer.Write(' ');
            _writer.Write(nameOverride);
        }
        else if (function.Name.Span.Length > 0)
        {
            _writer.Write(' ');
            WriteIdentifier(function.Name);
        }
        else
        {
            _writer.Write(' ');
        }

        WriteParameterListPreservingDecorators(function.Parameters, function);
        if (function.Body is null)
        {
            _writer.Write(';');
            return;
        }

        _writer.WriteLine(" {");
        _writer.Indent();
        PushCjsShadowScope(function.Parameters);
        _legacyFunctionBodyDepth++;
        try
        {
            var argumentsCapture = ContainsDirectArguments(function.Body)
                ? AllocateAsyncArgumentsName()
                : null;
            if (argumentsCapture is not null)
            {
                _writer.Write("var ");
                _writer.Write(argumentsCapture);
                _writer.WriteLine(" = arguments;");
            }

            WriteAsyncAwaiterCall("this", function.Body, argumentsCapture);
        }
        finally
        {
            _legacyFunctionBodyDepth--;
            PopCjsShadowScope();
        }

        _writer.Unindent();
        _writer.Write('}');
    }

    private void EmitLoweredStaticBlockStatements(BlockSyntax body)
    {
        var statements = body.Statements;
        for (var i = 0; i < statements.Count; i++)
        {
            var statement = statements[i];
            if (statement is ExpressionStatementSyntax first &&
                IsStandaloneYieldStatement(first) &&
                i + 1 < statements.Count &&
                statements[i + 1] is ExpressionStatementSyntax second &&
                AreStatementsAdjacentOnSameLine(first, second))
            {
                EnterNode(statement);
                _writer.Write(string.Empty);
                _writer.Write("yield ");
                WriteExpression(second.Expression);
                _writer.Write(';');
                ExitNode(statement);
                _writer.WriteLine();
                WriteTrailingLineComment(second);
                i++;
                continue;
            }

            WriteLeadingLineComments(statement);
            EmitStatement(statement);
            WriteTrailingLineComment(statement);
        }
    }

    private static bool IsStandaloneYieldStatement(ExpressionStatementSyntax statement) =>
        statement.Expression is IdentifierExpressionSyntax { Value: "yield" } or
            YieldExpressionSyntax { Expression: null };

    private static bool AreStatementsAdjacentOnSameLine(StatementSyntax first, StatementSyntax second)
    {
        var source = first.Source;
        var bytes = source.Bytes;
        var start = first.Span.End;
        var end = second.Span.Start;
        if (start < 0 || end < start || end > bytes.Length)
        {
            return false;
        }

        for (var position = start; position < end; position++)
        {
            if (bytes[position] is not ((byte)' ') and not ((byte)'\t'))
            {
                return false;
            }
        }

        return true;
    }

    private void EmitDeferredClassScopeTempDeclarations(IReadOnlyList<StatementSyntax> statements)
    {
        var names = new List<string>();
        CollectDeferredClassScopeTemps(statements, names);
        if (names.Count == 0)
        {
            return;
        }

        _writer.Write("var ");
        _writer.Write(string.Join(", ", names));
        _writer.WriteLine(";");
    }

    private void CollectDeferredClassScopeTemps(IReadOnlyList<StatementSyntax> statements, List<string> names)
    {
        foreach (var statement in statements)
        {
            CollectDeferredClassScopeTempsInStatement(statement, names);
        }
    }

    private void CollectDeferredClassScopeTempsInStatement(StatementSyntax statement, List<string> names)
    {
        switch (statement)
        {
            case ClassDeclarationSyntax classDeclaration:
                if (_classPlans.TryGetValue(classDeclaration, out var plan) && plan.ClassScopeTempsDeferred)
                {
                    EnsureDeferredClassScopeTemps(plan, names);
                }

                break;
            case BlockSyntax block:
                CollectDeferredClassScopeTemps(block.Statements, names);
                break;
            case IfStatementSyntax ifStatement:
                CollectDeferredClassScopeTempsInStatement(ifStatement.ThenStatement, names);
                if (ifStatement.ElseStatement is not null)
                {
                    CollectDeferredClassScopeTempsInStatement(ifStatement.ElseStatement, names);
                }

                break;
            case WhileStatementSyntax whileStatement:
                CollectDeferredClassScopeTempsInStatement(whileStatement.Statement, names);
                break;
            case DoStatementSyntax doStatement:
                CollectDeferredClassScopeTempsInStatement(doStatement.Statement, names);
                break;
            case ForStatementSyntax forStatement:
                CollectDeferredClassScopeTempsInStatement(forStatement.Statement, names);
                break;
            case ForInStatementSyntax forInStatement:
                CollectDeferredClassScopeTempsInStatement(forInStatement.Statement, names);
                break;
            case ForOfStatementSyntax forOfStatement:
                CollectDeferredClassScopeTempsInStatement(forOfStatement.Statement, names);
                break;
            case LabeledStatementSyntax labeled:
                CollectDeferredClassScopeTempsInStatement(labeled.Statement, names);
                break;
            case TryStatementSyntax tryStatement:
                CollectDeferredClassScopeTemps(tryStatement.TryBlock.Statements, names);
                if (tryStatement.CatchClause is not null)
                {
                    CollectDeferredClassScopeTemps(tryStatement.CatchClause.Block.Statements, names);
                }

                if (tryStatement.FinallyBlock is not null)
                {
                    CollectDeferredClassScopeTemps(tryStatement.FinallyBlock.Statements, names);
                }

                break;
            case SwitchStatementSyntax switchStatement:
                foreach (var clause in switchStatement.Clauses)
                {
                    CollectDeferredClassScopeTemps(clause.Statements, names);
                }

                break;
        }
    }

    private void EnsureDeferredClassScopeTemps(ClassFieldPlan plan, List<string> names)
    {
        if (plan.RequiresConstructorTemp && plan.ConstructorTempName is null)
        {
            plan.ConstructorTempName = AllocateTempName();
            names.Add(plan.ConstructorTempName);
        }

        if (plan.RequiresSuperClassTemp && plan.SuperClassTempName is null)
        {
            plan.SuperClassTempName = AllocateTempName();
            names.Add(plan.SuperClassTempName);
        }
    }

    private List<string> PrepareStaticBlockSuperRewrite(
        SyntaxNode body,
        ClassFieldPlan plan,
        string? classTempName)
    {
        _staticBlockSuperTempName = null;
        _staticBlockClassTempName = null;
        _staticBlockSuperValueTemps = null;
        _staticBlockSuperKeyTemps = null;
        _staticBlockSuperUpdatePlans = null;
        _staticBlockSuperArrowTempDeclarations = null;
        _staticBlockSuperNullishTemps = null;
        var allocatedTemps = new List<string>();
        if (plan.SuperClassTempName is null || classTempName is null)
        {
            return allocatedTemps;
        }

        _staticBlockSuperTempName = plan.SuperClassTempName;
        _staticBlockClassTempName = classTempName;
        PlanSuperRewriteExpressions(body, allocatedTemps, plan: null);
        return allocatedTemps;
    }

    private void PlanStaticFieldSuperRewrite(
        ExpressionSyntax expression,
        ClassFieldPlan plan,
        string? classTempName)
    {
        if (plan.SuperClassTempName is null || classTempName is null)
        {
            return;
        }

        PlanSuperRewriteExpressions(expression, _hoistedTempDeclarations, plan);
    }

    private void PlanSuperRewriteExpressions(
        SyntaxNode root,
        List<string> rootTemps,
        ClassFieldPlan? plan)
    {
        void VisitScope(SyntaxNode scope, List<string> tempSink)
        {
            var discardedExpressions = new HashSet<ExpressionSyntax>(ReferenceEqualityComparer.Instance);
            Walk(scope, node =>
            {
                if (node is ClassDeclarationSyntax or ClassExpressionSyntax or
                    FunctionDeclarationSyntax or FunctionExpressionSyntax or ArrowFunctionSyntax)
                {
                    return false;
                }

                if (node is ExpressionStatementSyntax expressionStatement)
                {
                    discardedExpressions.Add(expressionStatement.Expression);
                }

                return true;
            });

            Walk(scope, node =>
            {
                if (node is ClassDeclarationSyntax or ClassExpressionSyntax or
                    FunctionDeclarationSyntax or FunctionExpressionSyntax)
                {
                    return false;
                }

                if (node is ArrowFunctionSyntax arrow)
                {
                    var arrowTemps = new List<string>();
                    var arrowScopeKey = arrow.Body is BlockSyntax arrowBlock ? (object)arrowBlock : arrow;
                    var map = plan is null
                        ? (_staticBlockSuperArrowTempDeclarations ??= new(ReferenceEqualityComparer.Instance))
                        : (plan.SuperArrowTempDeclarations ??= new(ReferenceEqualityComparer.Instance));
                    map[arrowScopeKey] = arrowTemps;
                    VisitScope(arrow.Body, arrowTemps);
                    return false;
                }

                if (node is AssignmentExpressionSyntax assignment &&
                    IsStaticBlockSuperProperty(assignment.Left))
                {
                    var isCompound = assignment.OperatorToken != SyntaxKind.EqualsToken;
                    if (isCompound &&
                        assignment.Left is ElementAccessExpressionSyntax element &&
                        !IsSimpleInlineableSuperExpression(element.ArgumentExpression))
                    {
                        var keyTemp = AllocateSuperRewriteTemp(tempSink);
                        if (plan is null)
                        {
                            (_staticBlockSuperKeyTemps ??= []).Add(assignment, keyTemp);
                        }
                        else
                        {
                            (plan.SuperKeyTemps ??= new(ReferenceEqualityComparer.Instance))[assignment] = keyTemp;
                        }
                    }

                    if (!discardedExpressions.Contains(assignment))
                    {
                        var valueTemp = AllocateSuperRewriteTemp(tempSink);
                        if (plan is null)
                        {
                            (_staticBlockSuperValueTemps ??= []).Add(assignment, valueTemp);
                        }
                        else
                        {
                            (plan.SuperValueTemps ??= new(ReferenceEqualityComparer.Instance))[assignment] = valueTemp;
                        }
                    }

                    if (assignment.OperatorToken == SyntaxKind.QuestionQuestionEqualsToken &&
                        !IsTargetAtLeast(2020))
                    {
                        var nullishTemp = _logicalResultTempsStorage?.TryGetValue(assignment, out var preplannedTemp) == true
                            ? preplannedTemp
                            : AllocateSuperRewriteTemp(tempSink);
                        if (plan is null)
                        {
                            (_staticBlockSuperNullishTemps ??= new(ReferenceEqualityComparer.Instance))[assignment] = nullishTemp;
                        }
                        else
                        {
                            (plan.SuperNullishTemps ??= new(ReferenceEqualityComparer.Instance))[assignment] = nullishTemp;
                        }
                    }
                }

                if (node is PrefixUnaryExpressionSyntax prefix &&
                    prefix.OperatorToken is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken)
                {
                    var operand = SkipParentheses(prefix.Operand);
                    if (IsStaticBlockSuperProperty(operand))
                    {
                        PlanSuperRewriteUpdate(
                            prefix,
                            operand,
                            prefix.OperatorToken.GetText(),
                            isPrefix: true,
                            discardedExpressions,
                            tempSink,
                            plan);
                    }
                }

                if (node is PostfixUnaryExpressionSyntax postfix &&
                    postfix.OperatorToken is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken)
                {
                    var operand = SkipParentheses(postfix.Operand);
                    if (IsStaticBlockSuperProperty(operand))
                    {
                        PlanSuperRewriteUpdate(
                            postfix,
                            operand,
                            postfix.OperatorToken.GetText(),
                            isPrefix: false,
                            discardedExpressions,
                            tempSink,
                            plan);
                    }
                }

                return true;
            });
        }

        VisitScope(root, rootTemps);
    }

    private string AllocateSuperRewriteTemp(List<string> tempSink)
    {
        var tempName = AllocateTempName();
        tempSink.Add(tempName);
        return tempName;
    }

    private void PlanSuperRewriteUpdate(
        ExpressionSyntax node,
        ExpressionSyntax operand,
        string operatorText,
        bool isPrefix,
        HashSet<ExpressionSyntax> discardedExpressions,
        List<string> tempSink,
        ClassFieldPlan? plan)
    {
        string? keyTempName = null;
        if (operand is ElementAccessExpressionSyntax element &&
            !IsSimpleInlineableSuperExpression(element.ArgumentExpression))
        {
            keyTempName = AllocateSuperRewriteTemp(tempSink);
        }

        string? resultTempName = null;
        if (!discardedExpressions.Contains(node))
        {
            resultTempName = AllocateSuperRewriteTemp(tempSink);
        }

        var operationTempName = AllocateSuperRewriteTemp(tempSink);
        var updatePlan = new StaticBlockSuperUpdatePlan(
            operand,
            keyTempName,
            resultTempName,
            operationTempName,
            isPrefix,
            operatorText);
        if (plan is null)
        {
            (_staticBlockSuperUpdatePlans ??= new(ReferenceEqualityComparer.Instance))[node] = updatePlan;
        }
        else
        {
            (plan.SuperUpdatePlans ??= new(ReferenceEqualityComparer.Instance))[node] = updatePlan;
        }
    }

    private static bool IsStaticBlockSuperProperty(ExpressionSyntax expression) => expression is
        PropertyAccessExpressionSyntax { Expression: SuperExpressionSyntax } or
        ElementAccessExpressionSyntax { Expression: SuperExpressionSyntax };

    private static bool IsSimpleInlineableSuperExpression(ExpressionSyntax expression) =>
        expression is not IdentifierExpressionSyntax &&
        IsSimpleCopiableExpression(expression);

    private IReadOnlyList<string>? GetSuperArrowTempDeclarations(object scopeKey)
    {
        if (_staticBlockSuperArrowTempDeclarations?.TryGetValue(scopeKey, out var staticBlockTemps) == true)
        {
            return staticBlockTemps;
        }

        return _currentClassPlan?.SuperArrowTempDeclarations?.TryGetValue(scopeKey, out var fieldTemps) == true
            ? fieldTemps
            : null;
    }

    private bool TryWriteStaticBlockSuperPropertyAccess(PropertyAccessExpressionSyntax access)
    {
        if (_staticBlockSuperTempName is null ||
            _staticBlockClassTempName is null ||
            access.Expression is not SuperExpressionSyntax)
        {
            return false;
        }

        WriteStaticBlockReflectGet(_staticBlockSuperTempName, access.Name.Value, null, _staticBlockClassTempName);
        return true;
    }

    private bool TryWriteStaticBlockSuperElementAccess(ElementAccessExpressionSyntax element)
    {
        if (_staticBlockSuperTempName is null ||
            _staticBlockClassTempName is null ||
            element.Expression is not SuperExpressionSyntax)
        {
            return false;
        }

        WriteStaticBlockReflectGet(_staticBlockSuperTempName, null, element.ArgumentExpression, _staticBlockClassTempName);
        return true;
    }

    private void WriteStaticBlockReflectGet(
        string superTemp,
        string? propertyName,
        ExpressionSyntax? keyExpression,
        string classTemp)
    {
        _writer.Write("Reflect.get(");
        _writer.Write(superTemp);
        _writer.Write(", ");
        if (propertyName is not null)
        {
            _writer.Write(QuoteJavaScriptString(propertyName));
        }
        else
        {
            WriteExpression(keyExpression!);
        }

        _writer.Write(", ");
        _writer.Write(classTemp);
        _writer.Write(')');
    }

    private bool TryWriteStaticBlockSuperUpdate(ExpressionSyntax node, bool parenthesizeResult)
    {
        if (_staticBlockSuperTempName is null ||
            _staticBlockClassTempName is null ||
            _staticBlockSuperUpdatePlans is null ||
            !_staticBlockSuperUpdatePlans.TryGetValue(node, out var plan))
        {
            return false;
        }

        var propertyAccess = plan.Target as PropertyAccessExpressionSyntax;
        var elementAccess = plan.Target as ElementAccessExpressionSyntax;
        if (propertyAccess is null && elementAccess is null)
        {
            return false;
        }

        void WriteKey(bool setter)
        {
            if (propertyAccess is not null)
            {
                _writer.Write(QuoteJavaScriptString(propertyAccess.Name.Value));
                return;
            }

            if (plan.KeyTempName is not null)
            {
                if (setter)
                {
                    _writer.Write(plan.KeyTempName);
                    _writer.Write(" = ");
                    WriteExpression(elementAccess!.ArgumentExpression);
                }
                else
                {
                    _writer.Write(plan.KeyTempName);
                }

                return;
            }

            WriteExpression(elementAccess!.ArgumentExpression);
        }

        var wrapResult = plan.ResultTempName is not null && parenthesizeResult;
        if (wrapResult)
        {
            _writer.Write('(');
        }

        _writer.Write("Reflect.set(");
        _writer.Write(_staticBlockSuperTempName!);
        _writer.Write(", ");
        WriteKey(setter: true);
        _writer.Write(", (");
        _writer.Write(plan.OperationTempName);
        _writer.Write(" = Reflect.get(");
        _writer.Write(_staticBlockSuperTempName);
        _writer.Write(", ");
        WriteKey(setter: false);
        _writer.Write(", ");
        _writer.Write(_staticBlockClassTempName!);
        _writer.Write("), ");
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

        _writer.Write("), ");
        _writer.Write(_staticBlockClassTempName);
        _writer.Write(')');
        if (plan.ResultTempName is not null)
        {
            _writer.Write(", ");
            _writer.Write(plan.ResultTempName);
            if (wrapResult)
            {
                _writer.Write(')');
            }
        }

        return true;
    }

    private bool TryWriteStaticBlockSuperCall(CallExpressionSyntax call)
    {
        if (_staticBlockSuperTempName is null || _staticBlockClassTempName is null)
        {
            return false;
        }

        if (call.Expression is PropertyAccessExpressionSyntax { Expression: SuperExpressionSyntax } propertyAccess)
        {
            WriteStaticBlockReflectGet(
                _staticBlockSuperTempName,
                propertyAccess.Name.Value,
                null,
                _staticBlockClassTempName);
        }
        else if (call.Expression is ElementAccessExpressionSyntax { Expression: SuperExpressionSyntax } elementAccess)
        {
            WriteStaticBlockReflectGet(
                _staticBlockSuperTempName,
                null,
                elementAccess.ArgumentExpression,
                _staticBlockClassTempName);
        }
        else
        {
            return false;
        }

        _writer.Write(".call(");
        _writer.Write(_staticBlockClassTempName);
        if (call.Arguments.Count > 0)
        {
            _writer.Write(", ");
            WriteExpressionList(call.Arguments, call);
        }

        _writer.Write(')');
        return true;
    }

    private bool TryWriteStaticBlockSuperTaggedTemplate(TaggedTemplateExpressionSyntax tagged)
    {
        if (_staticBlockSuperTempName is null || _staticBlockClassTempName is null)
        {
            return false;
        }

        if (tagged.Tag is PropertyAccessExpressionSyntax { Expression: SuperExpressionSyntax } propertyAccess)
        {
            WriteStaticBlockReflectGet(
                _staticBlockSuperTempName,
                propertyAccess.Name.Value,
                null,
                _staticBlockClassTempName);
        }
        else if (tagged.Tag is ElementAccessExpressionSyntax { Expression: SuperExpressionSyntax } elementAccess)
        {
            WriteStaticBlockReflectGet(
                _staticBlockSuperTempName,
                null,
                elementAccess.ArgumentExpression,
                _staticBlockClassTempName);
        }
        else
        {
            return false;
        }

        _writer.Write(".bind(");
        _writer.Write(_staticBlockClassTempName);
        _writer.Write(") ");
        WriteExpression(tagged.Template);
        return true;
    }

    private bool TryWriteStaticBlockSuperAssignment(AssignmentExpressionSyntax assignment, bool needsValue)
    {
        if (_staticBlockSuperTempName is null ||
            _staticBlockClassTempName is null ||
            !IsStaticBlockSuperProperty(assignment.Left))
        {
            return false;
        }

        var isCompound = assignment.OperatorToken != SyntaxKind.EqualsToken;
        var propertyAccess = assignment.Left as PropertyAccessExpressionSyntax;
        var elementAccess = assignment.Left as ElementAccessExpressionSyntax;
        string? keyTemp = null;
        if (isCompound && elementAccess is not null)
        {
            _staticBlockSuperKeyTemps?.TryGetValue(assignment, out keyTemp);
        }

        string? valueTemp = null;
        if (needsValue)
        {
            _staticBlockSuperValueTemps?.TryGetValue(assignment, out valueTemp);
        }

        void WriteSetterKey()
        {
            if (propertyAccess is not null)
            {
                _writer.Write(QuoteJavaScriptString(propertyAccess.Name.Value));
                return;
            }

            if (isCompound && keyTemp is not null)
            {
                _writer.Write(keyTemp);
                _writer.Write(" = ");
                WriteExpression(elementAccess!.ArgumentExpression);
                return;
            }

            WriteExpression(elementAccess!.ArgumentExpression);
        }

        void WriteGetterKey()
        {
            if (propertyAccess is not null)
            {
                _writer.Write(QuoteJavaScriptString(propertyAccess.Name.Value));
            }
            else if (isCompound && keyTemp is not null)
            {
                _writer.Write(keyTemp);
            }
            else
            {
                WriteExpression(elementAccess!.ArgumentExpression);
            }
        }

        var operatorText = assignment.OperatorToken.GetText();
        var binaryOperator = isCompound ? operatorText[..^1] : null;
        string? nullishTemp = null;
        if (operatorText == "??=")
        {
            if (_staticBlockSuperNullishTemps?.TryGetValue(assignment, out var blockTemp) == true)
            {
                nullishTemp = blockTemp;
            }
            else if (_currentClassPlan?.SuperNullishTemps?.TryGetValue(assignment, out var fieldTemp) == true)
            {
                nullishTemp = fieldTemp;
            }
        }

        void WriteSuperGet()
        {
            _writer.Write("Reflect.get(");
            _writer.Write(_staticBlockSuperTempName);
            _writer.Write(", ");
            WriteGetterKey();
            _writer.Write(", ");
            _writer.Write(_staticBlockClassTempName);
            _writer.Write(')');
        }

        void WriteValue()
        {
            if (valueTemp is not null)
            {
                _writer.Write(valueTemp);
                _writer.Write(" = ");
            }

            if (isCompound && binaryOperator == "**" && !IsTargetAtLeast(2016))
            {
                _writer.Write("Math.pow(");
                WriteSuperGet();
                _writer.Write(", ");
                WriteExpression(assignment.Right);
                _writer.Write(')');
                return;
            }

            if (isCompound && binaryOperator == "??" && !IsTargetAtLeast(2020) && nullishTemp is not null)
            {
                _writer.Write('(');
                _writer.Write(nullishTemp);
                _writer.Write(" = ");
                WriteSuperGet();
                _writer.Write(") !== null && ");
                _writer.Write(nullishTemp);
                _writer.Write(" !== void 0 ? ");
                _writer.Write(nullishTemp);
                _writer.Write(" : ");
                WriteExpression(assignment.Right);
                return;
            }

            if (isCompound)
            {
                WriteSuperGet();
                _writer.Write(' ');
                _writer.Write(binaryOperator!);
                _writer.Write(' ');
            }

            WriteExpression(assignment.Right);
        }

        var wrapResult = needsValue && !_suppressStaticBlockSuperAssignmentParens;
        if (wrapResult)
        {
            _writer.Write('(');
        }

        _writer.Write("Reflect.set(");
        _writer.Write(_staticBlockSuperTempName);
        _writer.Write(", ");
        WriteSetterKey();
        _writer.Write(", ");
        WriteValue();
        _writer.Write(", ");
        _writer.Write(_staticBlockClassTempName);
        _writer.Write(')');

        if (needsValue)
        {
            _writer.Write(", ");
            if (valueTemp is not null)
            {
                _writer.Write(valueTemp);
            }
            else
            {
                _writer.Write("void 0");
            }

            if (wrapResult)
            {
                _writer.Write(')');
            }
        }

        return true;
    }

    private bool TryWriteStaticBlockSuperDestructuringAssignment(AssignmentExpressionSyntax assignment)
    {
        if (_staticBlockSuperTempName is null ||
            _staticBlockClassTempName is null ||
            assignment.OperatorToken != SyntaxKind.EqualsToken)
        {
            return false;
        }

        var left = assignment.Left;
        while (left is ParenthesizedExpressionSyntax parenthesized)
        {
            left = parenthesized.Expression;
        }

        if (left is not (ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax) ||
            !ContainsStaticBlockSuperTarget(left))
        {
            return false;
        }

        WriteStaticBlockSuperAssignmentTarget(left);
        _writer.Write(" = ");
        WriteExpression(assignment.Right);
        return true;
    }

    private static bool ContainsStaticBlockSuperTarget(SyntaxNode node)
    {
        var found = false;
        Walk(node, current =>
        {
            if (current is PropertyAccessExpressionSyntax { Expression: SuperExpressionSyntax } or
                ElementAccessExpressionSyntax { Expression: SuperExpressionSyntax })
            {
                found = true;
                return false;
            }

            return true;
        });
        return found;
    }

    private void WriteStaticBlockSuperAssignmentTarget(ExpressionSyntax target)
    {
        while (target is ParenthesizedExpressionSyntax parenthesized)
        {
            target = parenthesized.Expression;
        }

        switch (target)
        {
            case ArrayLiteralExpressionSyntax arrayLiteral:
                _writer.Write('[');
                for (var i = 0; i < arrayLiteral.Elements.Count; i++)
                {
                    if (i > 0)
                    {
                        _writer.Write(", ");
                    }

                    if (arrayLiteral.Elements[i] is SpreadElementSyntax spread)
                    {
                        _writer.Write("...");
                        WriteStaticBlockSuperAssignmentTarget(spread.Expression);
                    }
                    else if (arrayLiteral.Elements[i] is not OmittedExpressionSyntax)
                    {
                        WriteStaticBlockSuperAssignmentTarget(arrayLiteral.Elements[i]);
                    }
                }

                _writer.Write(']');
                return;
            case ObjectLiteralExpressionSyntax objectLiteral:
                _writer.Write("{ ");
                for (var i = 0; i < objectLiteral.Properties.Count; i++)
                {
                    if (i > 0)
                    {
                        _writer.Write(", ");
                    }

                    switch (objectLiteral.Properties[i])
                    {
                        case PropertyAssignmentSyntax assignment:
                            WritePropertyName(assignment.Name);
                            _writer.Write(": ");
                            WriteStaticBlockSuperAssignmentTarget(assignment.Initializer);
                            break;
                        case ShorthandPropertyAssignmentSyntax shorthand:
                            WriteIdentifier(shorthand.Name);
                            break;
                        case SpreadAssignmentSyntax spread:
                            _writer.Write("...");
                            WriteStaticBlockSuperAssignmentTarget(spread.Expression);
                            break;
                    }
                }

                _writer.Write(" }");
                return;
            case PropertyAccessExpressionSyntax { Expression: SuperExpressionSyntax } propertyAccess:
                WriteStaticBlockSuperAssignmentTargetWrapper(
                    QuoteJavaScriptString(propertyAccess.Name.Value),
                    null);
                return;
            case ElementAccessExpressionSyntax { Expression: SuperExpressionSyntax } elementAccess:
                WriteStaticBlockSuperAssignmentTargetWrapper(
                    null,
                    elementAccess.ArgumentExpression);
                return;
            default:
                WriteExpression(target);
                return;
        }
    }

    private void WriteStaticBlockSuperAssignmentTargetWrapper(
        string? propertyName,
        ExpressionSyntax? keyExpression)
    {
        var valueParameter = GetStaticBlockSuperAssignmentValueParameterName();
        _writer.Write("({ set value(");
        _writer.Write(valueParameter);
        _writer.Write(") { Reflect.set(");
        _writer.Write(_staticBlockSuperTempName!);
        _writer.Write(", ");
        if (propertyName is not null)
        {
            _writer.Write(propertyName);
        }
        else
        {
            WriteExpression(keyExpression!);
        }

        _writer.Write(", ");
        _writer.Write(valueParameter);
        _writer.Write(", ");
        _writer.Write(_staticBlockClassTempName!);
        _writer.Write("); } }).value");
    }

    private string GetStaticBlockSuperAssignmentValueParameterName()
    {
        for (var index = 0; ; index++)
        {
            if (IsReservedTempSlot(index))
            {
                continue;
            }

            var candidate = FormatTempVariableName(index);
            if (candidate != _staticBlockSuperTempName && candidate != _staticBlockClassTempName)
            {
                return candidate;
            }
        }
    }
}
