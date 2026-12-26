using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private Dictionary<SyntaxNode, string>? _logicalCaptureTempsStorage;
    private Dictionary<SyntaxNode, string>? _logicalResultTempsStorage;
    private List<string>? _logicalAssignmentTempDeclarationsStorage;
    private List<string>? _nullishTempDeclarationsStorage;
    private List<AssignmentExpressionSyntax>? _pendingNullishAssignmentsStorage;
    private List<ExpressionSyntax>? _pendingLogicalCapturesStorage;
    private HashSet<SyntaxNode>? _pendingLogicalCaptureSetStorage;
    private Dictionary<SyntaxNode, object?>? _logicalPendingScopesStorage;
    private Dictionary<object, List<string>>? _scopedNullishTempDeclarationsStorage;
    private Dictionary<object, List<string>>? _scopedLogicalTempDeclarationsStorage;
    private HashSet<object>? _logicalParameterHoistScopesStorage;
    private Dictionary<SyntaxNode, string> _logicalCaptureTemps => _logicalCaptureTempsStorage ??= new(ReferenceEqualityComparer.Instance);
    private Dictionary<SyntaxNode, string> _logicalResultTemps => _logicalResultTempsStorage ??= new(ReferenceEqualityComparer.Instance);
    private List<string> _logicalAssignmentTempDeclarations => _logicalAssignmentTempDeclarationsStorage ??= [];
    private List<string> _nullishTempDeclarations => _nullishTempDeclarationsStorage ??= [];
    private List<AssignmentExpressionSyntax> _pendingNullishAssignments => _pendingNullishAssignmentsStorage ??= [];
    private List<ExpressionSyntax> _pendingLogicalCaptures => _pendingLogicalCapturesStorage ??= [];
    private HashSet<SyntaxNode> _pendingLogicalCaptureSet => _pendingLogicalCaptureSetStorage ??= new(ReferenceEqualityComparer.Instance);
    private Dictionary<SyntaxNode, object?> _logicalPendingScopes => _logicalPendingScopesStorage ??= new(ReferenceEqualityComparer.Instance);
    private Dictionary<object, List<string>> _scopedNullishTempDeclarations => _scopedNullishTempDeclarationsStorage ??= new(ReferenceEqualityComparer.Instance);
    private Dictionary<object, List<string>> _scopedLogicalTempDeclarations => _scopedLogicalTempDeclarationsStorage ??= new(ReferenceEqualityComparer.Instance);
    private HashSet<object> _logicalParameterHoistScopes =>
        _logicalParameterHoistScopesStorage ??= new(ReferenceEqualityComparer.Instance);
    private object? _logicalFunctionScope;
    private bool _planningLogicalParameterInitializer;

    private void PrepareLogicalAssignments(SourceFileSyntax sourceFile)
    {
        _logicalCaptureTempsStorage?.Clear();
        _logicalAssignmentTempDeclarationsStorage?.Clear();
        _pendingNullishAssignmentsStorage?.Clear();
        _pendingLogicalCapturesStorage?.Clear();
        _pendingLogicalCaptureSetStorage?.Clear();
        _logicalPendingScopesStorage?.Clear();
        _scopedLogicalTempDeclarationsStorage?.Clear();
        _logicalParameterHoistScopesStorage?.Clear();
        _logicalFunctionScope = null;
        _planningLogicalParameterInitializer = false;

        // The pinned estransforms chain applies the ES2021 logical-assignment transformer for
        // targets below ES2021, so &&=, ||=, and ??= all need lowering in that range.
        if (IsTargetAtLeast(2021))
        {
            return;
        }

        foreach (var statement in sourceFile.Statements)
        {
            VisitLogicalStatement(statement);
        }

        // The ES2020 nullish pass allocates names ahead of logical-assignment captures.
        // Normal planning already populated these entries; keep a fallback for malformed or
        // synthetic trees that bypassed the nullish pre-pass.
        if (!IsTargetAtLeast(2020))
        {
            foreach (var assignment in _pendingNullishAssignments)
            {
                if (!_logicalResultTemps.ContainsKey(assignment))
                {
                    var scope = _logicalPendingScopes.TryGetValue(assignment, out var pendingScope)
                        ? pendingScope
                        : null;
                    _logicalResultTemps[assignment] = AllocateNullishTempNameForScope(scope);
                }
            }
        }

        foreach (var expression in _pendingLogicalCaptures)
        {
            var temp = AllocateLogicalTempName(_logicalPendingScopes[expression]);
            if (_logicalPendingScopes.TryGetValue(expression, out var scope) && scope is not null)
            {
                AddScopedTemp(_scopedLogicalTempDeclarations, scope, temp);
            }
            else
            {
                _logicalAssignmentTempDeclarations.Add(temp);
            }

            _logicalCaptureTemps[expression] = temp;
        }

        if (_logicalParameterHoistScopesStorage is { Count: > 0 } hoistScopes)
        {
            foreach (var scope in hoistScopes)
            {
                _legacyScopesNeedingParameterHoist.Add(scope);
                if (_legacyParameterListsByScope.TryGetValue(scope, out var parameters))
                {
                    FinalizeHoistedParameterPlansForScope(scope, parameters);
                }
            }
        }
    }

    private string AllocateLogicalTempName(object? scope)
    {
        return AllocateLegacyTempName(scope);
    }

    private void EmitScopedLogicalTempDeclarations(object scopeKey)
    {
        EmitScopeTempDeclarations(scopeKey);
    }

    private void EmitLogicalTempDeclarations()
    {
        EmitOptionalChainTempDeclarations();
        if (_nullishTempDeclarationsStorage is { Count: > 0 } nullish)
        {
            WriteTempDeclarationLine(nullish);
        }

        if (_logicalAssignmentTempDeclarationsStorage is { Count: > 0 } logical)
        {
            WriteTempDeclarationLine(logical);
        }
    }

    private bool TryWriteLoweredLogicalAssignment(AssignmentExpressionSyntax assignment)
    {
        if (IsTargetAtLeast(2021) ||
            assignment.OperatorToken is not (
                SyntaxKind.AmpersandAmpersandEqualsToken or
                SyntaxKind.BarBarEqualsToken or
                SyntaxKind.QuestionQuestionEqualsToken))
        {
            return false;
        }

        WriteLoweredLogicalAssignment(assignment);
        return true;
    }

    private void WriteLoweredLogicalAssignment(AssignmentExpressionSyntax assignment)
    {
        // Mirrors internal/transformers/estransforms/logicalassignment.go and
        // nullishcoalescing.go in the pinned typescript-go checkout. Parentheses around the
        // operand are removed before the synthetic assignment is formed, and non-copiable
        // property/index receivers are cached in hoisted temporaries. The transformer also
        // rebuilds property/index access targets with NodeFlagsNone, dropping optional markers
        // from the target link itself.
        var left = UnwrapParentheses(assignment.Left);
        var right = UnwrapParentheses(assignment.Right);
        var logicalOperator = assignment.OperatorToken switch
        {
            SyntaxKind.AmpersandAmpersandEqualsToken => "&&",
            SyntaxKind.BarBarEqualsToken => "||",
            _ => "??",
        };

        if (assignment.OperatorToken == SyntaxKind.QuestionQuestionEqualsToken && !IsTargetAtLeast(2020))
        {
            if (IsSimpleCopiableExpression(left))
            {
                WriteExpression(left);
                _writer.Write(" !== null && ");
                WriteExpression(left);
                _writer.Write(" !== void 0 ? ");
                WriteExpression(left);
                _writer.Write(" : (");
            }
            else
            {
                var resultTemp = _logicalResultTemps[assignment];
                _writer.Write('(');
                _writer.Write(resultTemp);
                _writer.Write(" = ");
                WriteLogicalConditionLeft(left);
                _writer.Write(") !== null && ");
                _writer.Write(resultTemp);
                _writer.Write(" !== void 0 ? ");
                _writer.Write(resultTemp);
                _writer.Write(" : (");
            }
        }
        else
        {
            WriteLogicalConditionLeft(left);
            _writer.Write(' ');
            _writer.Write(logicalOperator);
            _writer.Write(" (");
        }

        WriteLogicalAssignmentTarget(left);
        _writer.Write(" = ");
        if (right is BinaryExpressionSyntax { OperatorToken: SyntaxKind.CommaToken })
        {
            // The comma operator has lower precedence than assignment; unwrapping the
            // source parentheses above must not let it escape the synthesized assignment.
            _writer.Write('(');
            WriteExpression(right);
            _writer.Write(')');
        }
        else
        {
            WriteExpression(right);
        }
        _writer.Write(')');
    }

    private void WriteLogicalConditionLeft(ExpressionSyntax left)
    {
        switch (left)
        {
            case PropertyAccessExpressionSyntax access:
                WriteLogicalConditionReceiver(access.Expression);
                _writer.Write('.');
                WriteIdentifier(access.Name);
                break;
            case ElementAccessExpressionSyntax element:
                WriteLogicalConditionReceiver(element.Expression);
                _writer.Write('[');
                WriteLogicalConditionIndex(element.ArgumentExpression);
                _writer.Write(']');
                break;
            default:
                WriteExpression(left);
                break;
        }
    }

    private void WriteLogicalAssignmentTarget(ExpressionSyntax left)
    {
        switch (left)
        {
            case PropertyAccessExpressionSyntax access:
                WriteLogicalAssignmentReceiver(access.Expression);
                _writer.Write('.');
                WriteIdentifier(access.Name);
                break;
            case ElementAccessExpressionSyntax element:
                WriteLogicalAssignmentReceiver(element.Expression);
                _writer.Write('[');
                WriteLogicalAssignmentIndex(element.ArgumentExpression);
                _writer.Write(']');
                break;
            default:
                WriteExpression(left);
                break;
        }
    }

    private void WriteLogicalConditionReceiver(ExpressionSyntax receiver)
    {
        if (IsSimpleCopiableExpression(receiver))
        {
            WriteExpression(receiver);
            return;
        }

        _writer.Write('(');
        _writer.Write(_logicalCaptureTemps[receiver]);
        _writer.Write(" = ");
        WriteExpression(receiver);
        _writer.Write(')');
    }

    private void WriteLogicalAssignmentReceiver(ExpressionSyntax receiver)
    {
        if (IsSimpleCopiableExpression(receiver))
        {
            WriteExpression(receiver);
        }
        else
        {
            _writer.Write(_logicalCaptureTemps[receiver]);
        }
    }

    private void WriteLogicalConditionIndex(ExpressionSyntax index)
    {
        if (IsSimpleCopiableExpression(index))
        {
            WriteExpression(index);
            return;
        }

        _writer.Write(_logicalCaptureTemps[index]);
        _writer.Write(" = ");
        WriteExpression(index);
    }

    private void WriteLogicalAssignmentIndex(ExpressionSyntax index)
    {
        if (IsSimpleCopiableExpression(index))
        {
            WriteExpression(index);
        }
        else
        {
            _writer.Write(_logicalCaptureTemps[index]);
        }
    }

    private static ExpressionSyntax UnwrapParentheses(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression;
    }

    private static bool IsSimpleCopiableExpression(ExpressionSyntax expression) => expression is
        IdentifierExpressionSyntax or ThisExpressionSyntax or SuperExpressionSyntax or LiteralExpressionSyntax;

    private void VisitLogicalStatement(StatementSyntax statement)
    {
        switch (statement)
        {
            case BlockSyntax block:
                VisitLogicalStatements(block.Statements);
                break;
            case VariableStatementSyntax variable:
                VisitLogicalDeclarationList(variable.DeclarationList);
                break;
            case ExpressionStatementSyntax expression:
                VisitLogicalExpression(expression.Expression);
                break;
            case ReturnStatementSyntax { Expression: not null } returnStatement:
                VisitLogicalExpression(returnStatement.Expression);
                break;
            case IfStatementSyntax ifStatement:
                VisitLogicalExpression(ifStatement.Condition);
                VisitLogicalStatement(ifStatement.ThenStatement);
                if (ifStatement.ElseStatement is not null) VisitLogicalStatement(ifStatement.ElseStatement);
                break;
            case WhileStatementSyntax whileStatement:
                VisitLogicalExpression(whileStatement.Condition);
                VisitLogicalStatement(whileStatement.Statement);
                break;
            case DoStatementSyntax doStatement:
                VisitLogicalStatement(doStatement.Statement);
                VisitLogicalExpression(doStatement.Condition);
                break;
            case ForStatementSyntax forStatement:
                if (forStatement.InitializerDeclaration is not null) VisitLogicalDeclarationList(forStatement.InitializerDeclaration);
                if (forStatement.InitializerExpression is not null) VisitLogicalExpression(forStatement.InitializerExpression);
                if (forStatement.Condition is not null) VisitLogicalExpression(forStatement.Condition);
                if (forStatement.Incrementor is not null) VisitLogicalExpression(forStatement.Incrementor);
                VisitLogicalStatement(forStatement.Statement);
                break;
            case ForInStatementSyntax forIn:
                if (forIn.InitializerDeclaration is not null) VisitLogicalDeclarationList(forIn.InitializerDeclaration);
                if (forIn.InitializerExpression is not null) VisitLogicalExpression(forIn.InitializerExpression);
                VisitLogicalExpression(forIn.Expression);
                VisitLogicalStatement(forIn.Statement);
                break;
            case ForOfStatementSyntax forOf:
                if (forOf.InitializerDeclaration is not null) VisitLogicalDeclarationList(forOf.InitializerDeclaration);
                if (forOf.InitializerExpression is not null) VisitLogicalExpression(forOf.InitializerExpression);
                VisitLogicalExpression(forOf.Expression);
                VisitLogicalStatement(forOf.Statement);
                break;
            case ThrowStatementSyntax throwStatement:
                VisitLogicalExpression(throwStatement.Expression);
                break;
            case LabeledStatementSyntax labeled:
                VisitLogicalStatement(labeled.Statement);
                break;
            case WithStatementSyntax withStatement:
                VisitLogicalExpression(withStatement.Expression);
                VisitLogicalStatement(withStatement.Statement);
                break;
            case SwitchStatementSyntax switchStatement:
                VisitLogicalExpression(switchStatement.Expression);
                foreach (var clause in switchStatement.CaseBlock.Clauses)
                {
                    if (clause is CaseClauseSyntax caseClause) VisitLogicalExpression(caseClause.Expression);
                    VisitLogicalStatements(clause.Statements);
                }

                break;
            case TryStatementSyntax tryStatement:
                VisitLogicalStatement(tryStatement.TryBlock);
                if (tryStatement.CatchClause is not null) VisitLogicalStatement(tryStatement.CatchClause.Block);
                if (tryStatement.FinallyBlock is not null) VisitLogicalStatement(tryStatement.FinallyBlock);
                break;
            case FunctionDeclarationSyntax function:
                VisitLogicalInFunctionScope(function.Body, () =>
                {
                    VisitLogicalParameters(function.Parameters);
                    if (function.Body is not null) VisitLogicalStatement(function.Body);
                });
                break;
            case ClassDeclarationSyntax classDeclaration:
                VisitLogicalClass(classDeclaration.HeritageClauses, classDeclaration.Members);
                break;
            case EnumDeclarationSyntax enumDeclaration:
                foreach (var member in enumDeclaration.Members)
                {
                    VisitLogicalName(member.Name);
                    if (member.Initializer is not null) VisitLogicalExpression(member.Initializer);
                }

                break;
            case ModuleDeclarationSyntax { Body: ModuleBlockSyntax moduleBlock }:
                VisitLogicalStatements(moduleBlock.Statements);
                break;
            case ModuleDeclarationSyntax { Body: ModuleDeclarationSyntax nested }:
                VisitLogicalStatement(nested);
                break;
            case ExportAssignmentSyntax exportAssignment:
                VisitLogicalExpression(exportAssignment.Expression);
                break;
            case ExportDeclarationSyntax { ModuleSpecifier: not null } exportDeclaration:
                VisitLogicalImportAttributes(exportDeclaration.ImportAttributes);
                break;
            case ImportDeclarationSyntax importDeclaration:
                VisitLogicalImportAttributes(importDeclaration.ImportAttributes);
                break;
            case ImportEqualsDeclarationSyntax { ModuleReference: ExternalModuleReferenceSyntax externalModuleReference }:
                VisitLogicalExpression(externalModuleReference.Expression);
                break;
        }
    }

    private void VisitLogicalStatements(IReadOnlyList<StatementSyntax> statements)
    {
        foreach (var statement in statements)
        {
            VisitLogicalStatement(statement);
        }
    }

    private void VisitLogicalDeclarationList(VariableDeclarationListSyntax list)
    {
        foreach (var declaration in list.Declarations)
        {
            VisitLogicalName(declaration.Name);
            if (declaration.Initializer is not null) VisitLogicalExpression(declaration.Initializer);
        }
    }

    private void VisitLogicalParameters(IReadOnlyList<ParameterSyntax> parameters)
    {
        if (_logicalFunctionScope is { } scope)
        {
            RecordLegacyParameterList(scope, parameters);
        }

        var previous = _planningLogicalParameterInitializer;
        _planningLogicalParameterInitializer = true;
        try
        {
            foreach (var parameter in parameters)
            {
                VisitLogicalName(parameter.Name);
                if (parameter.Initializer is not null) VisitLogicalExpression(parameter.Initializer);
            }
        }
        finally
        {
            _planningLogicalParameterInitializer = previous;
        }
    }

    private void VisitLogicalClass(IReadOnlyList<HeritageClauseSyntax> heritageClauses, IReadOnlyList<ClassElementSyntax> members)
    {
        foreach (var clause in heritageClauses)
        {
            foreach (var type in clause.Types) VisitLogicalExpression(type.Expression);
        }

        foreach (var member in members)
        {
            switch (member)
            {
                case PropertyDeclarationSyntax property:
                    VisitLogicalName(property.Name);
                    if (property.Initializer is not null) VisitLogicalExpression(property.Initializer);
                    break;
                case ConstructorDeclarationSyntax constructor:
                    VisitLogicalFunctionBody(constructor.Body, constructor.Parameters);
                    break;
                case MethodDeclarationSyntax method:
                    VisitLogicalName(method.Name);
                    VisitLogicalFunctionBody(method.Body, method.Parameters);
                    break;
                case GetAccessorDeclarationSyntax getter:
                    VisitLogicalName(getter.Name);
                    VisitLogicalFunctionBody(getter.Body, getter.Parameters);
                    break;
                case SetAccessorDeclarationSyntax setter:
                    VisitLogicalName(setter.Name);
                    VisitLogicalFunctionBody(setter.Body, setter.Parameters);
                    break;
                case ClassStaticBlockDeclarationSyntax staticBlock:
                    VisitLogicalInFunctionScope(staticBlock.Body, () => VisitLogicalStatement(staticBlock.Body));
                    break;
            }
        }
    }

    private void VisitLogicalName(NameSyntax name)
    {
        switch (name)
        {
            case ComputedPropertyNameSyntax computed:
                VisitLogicalExpression(computed.Expression);
                break;
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    if (element.PropertyName is not null) VisitLogicalName(element.PropertyName);
                    VisitLogicalName(element.Name);
                    if (element.Initializer is not null) VisitLogicalExpression(element.Initializer);
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    if (element.PropertyName is not null) VisitLogicalName(element.PropertyName);
                    VisitLogicalName(element.Name);
                    if (element.Initializer is not null) VisitLogicalExpression(element.Initializer);
                }

                break;
        }
    }

    private void VisitLogicalImportAttributes(ImportAttributesSyntax? attributes)
    {
        if (attributes is null) return;
        foreach (var attribute in attributes.Attributes)
        {
            VisitLogicalExpression(attribute.Value);
        }
    }

    private void VisitLogicalInFunctionScope(object? functionScope, Action visit)
    {
        var previous = _logicalFunctionScope;
        var previousPlanningParameterInitializer = _planningLogicalParameterInitializer;
        if (functionScope is not null)
        {
            _logicalFunctionScope = functionScope;
        }

        _planningLogicalParameterInitializer = false;

        try
        {
            visit();
        }
        finally
        {
            _logicalFunctionScope = previous;
            _planningLogicalParameterInitializer = previousPlanningParameterInitializer;
        }
    }

    private void VisitLogicalFunctionBody(BlockSyntax? body, IReadOnlyList<ParameterSyntax> parameters)
    {
        VisitLogicalInFunctionScope(body, () =>
        {
            VisitLogicalParameters(parameters);
            if (body is not null) VisitLogicalStatement(body);
        });
    }

    private void VisitLogicalExpression(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case IdentifierExpressionSyntax or ThisExpressionSyntax or SuperExpressionSyntax or LiteralExpressionSyntax or RegularExpressionLiteralSyntax or OmittedExpressionSyntax or JsxTextSyntax:
                break;
            case PropertyAccessExpressionSyntax access:
                VisitLogicalExpression(access.Expression);
                break;
            case ElementAccessExpressionSyntax element:
                VisitLogicalExpression(element.Expression);
                VisitLogicalExpression(element.ArgumentExpression);
                break;
            case CallExpressionSyntax call:
                VisitLogicalExpression(call.Expression);
                foreach (var argument in call.Arguments) VisitLogicalExpression(argument);
                break;
            case NewExpressionSyntax newExpression:
                VisitLogicalExpression(newExpression.Expression);
                foreach (var argument in newExpression.Arguments) VisitLogicalExpression(argument);
                break;
            case ArrayLiteralExpressionSyntax array:
                foreach (var element in array.Elements) VisitLogicalExpression(element);
                break;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax assignment:
                            VisitLogicalName(assignment.Name);
                            VisitLogicalExpression(assignment.Initializer);
                            break;
                        case ShorthandPropertyAssignmentSyntax { Initializer: not null } shorthand:
                            VisitLogicalExpression(shorthand.Initializer);
                            break;
                        case SpreadAssignmentSyntax spread:
                            VisitLogicalExpression(spread.Expression);
                            break;
                        case MethodDeclarationSyntax method:
                            VisitLogicalName(method.Name);
                            VisitLogicalFunctionBody(method.Body, method.Parameters);
                            break;
                        case GetAccessorDeclarationSyntax getter:
                            VisitLogicalName(getter.Name);
                            VisitLogicalFunctionBody(getter.Body, getter.Parameters);
                            break;
                        case SetAccessorDeclarationSyntax setter:
                            VisitLogicalName(setter.Name);
                            VisitLogicalFunctionBody(setter.Body, setter.Parameters);
                            break;
                    }
                }

                break;
            case ParenthesizedExpressionSyntax parenthesized:
                VisitLogicalExpression(parenthesized.Expression);
                break;
            case PrefixUnaryExpressionSyntax prefix:
                VisitLogicalExpression(prefix.Operand);
                break;
            case PostfixUnaryExpressionSyntax postfix:
                VisitLogicalExpression(postfix.Operand);
                break;
            case BinaryExpressionSyntax binary:
                VisitLogicalExpression(binary.Left);
                VisitLogicalExpression(binary.Right);
                break;
            case AssignmentExpressionSyntax assignment:
                VisitLogicalExpression(assignment.Left);
                VisitLogicalExpression(assignment.Right);
                PlanLogicalAssignment(assignment);
                break;
            case ConditionalExpressionSyntax conditional:
                VisitLogicalExpression(conditional.Condition);
                VisitLogicalExpression(conditional.WhenTrue);
                VisitLogicalExpression(conditional.WhenFalse);
                break;
            case SpreadElementSyntax spread:
                VisitLogicalExpression(spread.Expression);
                break;
            case TemplateExpressionSyntax template:
                foreach (var span in template.Spans) VisitLogicalExpression(span.Expression);
                break;
            case TaggedTemplateExpressionSyntax tagged:
                VisitLogicalExpression(tagged.Tag);
                VisitLogicalExpression(tagged.Template);
                break;
            case ArrowFunctionSyntax arrow:
                var arrowScope = arrow.Body is BlockSyntax arrowBlock ? (object)arrowBlock : arrow;
                VisitLogicalInFunctionScope(arrowScope, () =>
                {
                    VisitLogicalParameters(arrow.Parameters);
                    if (arrow.Body is BlockSyntax blockBody)
                    {
                        VisitLogicalStatement(blockBody);
                    }
                    else if (arrow.Body is ExpressionSyntax arrowExpression)
                    {
                        VisitLogicalExpression(arrowExpression);
                    }
                });

                break;
            case FunctionExpressionSyntax function:
                VisitLogicalInFunctionScope(function.Declaration.Body, () =>
                {
                    VisitLogicalParameters(function.Declaration.Parameters);
                    if (function.Declaration.Body is not null) VisitLogicalStatement(function.Declaration.Body);
                });
                break;
            case ClassExpressionSyntax classExpression:
                VisitLogicalClass(classExpression.HeritageClauses, classExpression.Members);
                break;
            case AsExpressionSyntax asExpression:
                VisitLogicalExpression(asExpression.Expression);
                break;
            case TypeAssertionExpressionSyntax assertion:
                VisitLogicalExpression(assertion.Expression);
                break;
            case NonNullExpressionSyntax nonNull:
                VisitLogicalExpression(nonNull.Expression);
                break;
            case InstantiationExpressionSyntax instantiation:
                VisitLogicalExpression(instantiation.Expression);
                break;
            case YieldExpressionSyntax { Expression: not null } yield:
                VisitLogicalExpression(yield.Expression);
                break;
            case JsxElementSyntax element:
                VisitLogicalExpression(element.OpeningElement);
                foreach (var child in element.Children) VisitLogicalExpression(child);
                VisitLogicalExpression(element.ClosingElement);
                break;
            case JsxSelfClosingElementSyntax selfClosing:
                VisitLogicalExpression(selfClosing.TagName);
                VisitLogicalExpression(selfClosing.Attributes);
                break;
            case JsxOpeningElementSyntax opening:
                VisitLogicalExpression(opening.TagName);
                VisitLogicalExpression(opening.Attributes);
                break;
            case JsxClosingElementSyntax closing:
                VisitLogicalExpression(closing.TagName);
                break;
            case JsxAttributesSyntax attributes:
                foreach (var property in attributes.Attributes)
                {
                    switch (property)
                    {
                        case JsxAttributeSyntax { Initializer: not null } attribute:
                            VisitLogicalExpression(attribute.Initializer);
                            break;
                        case JsxSpreadAttributeSyntax spread:
                            VisitLogicalExpression(spread.Expression);
                            break;
                    }
                }

                break;
            case JsxFragmentSyntax fragment:
                foreach (var child in fragment.Children) VisitLogicalExpression(child);
                break;
            case JsxExpressionSyntax { Expression: not null } jsxExpression:
                VisitLogicalExpression(jsxExpression.Expression);
                break;
        }
    }

    private void PlanLogicalAssignment(AssignmentExpressionSyntax assignment)
    {
        if (assignment.OperatorToken is not (
            SyntaxKind.AmpersandAmpersandEqualsToken or
            SyntaxKind.BarBarEqualsToken or
            SyntaxKind.QuestionQuestionEqualsToken))
        {
            return;
        }

        var left = UnwrapParentheses(assignment.Left);
        switch (left)
        {
            case PropertyAccessExpressionSyntax access:
                PlanLogicalCapture(access.Expression);
                break;
            case ElementAccessExpressionSyntax element:
                PlanLogicalCapture(element.Expression);
                PlanLogicalCapture(element.ArgumentExpression);
                break;
        }

        if (assignment.OperatorToken == SyntaxKind.QuestionQuestionEqualsToken &&
            !IsTargetAtLeast(2020) &&
            !IsSimpleCopiableExpression(left))
        {
            _pendingNullishAssignments.Add(assignment);
            _logicalPendingScopes[assignment] = _logicalFunctionScope;
            MarkLogicalParameterHoistScope();
        }
    }

    private void PlanLogicalCapture(ExpressionSyntax expression)
    {
        if (IsSimpleCopiableExpression(expression) || !_pendingLogicalCaptureSet.Add(expression))
        {
            return;
        }

        _pendingLogicalCaptures.Add(expression);
        _logicalPendingScopes[expression] = _logicalFunctionScope;
        MarkLogicalParameterHoistScope();
    }

    private void MarkLogicalParameterHoistScope()
    {
        if (_planningLogicalParameterInitializer && _logicalFunctionScope is { } scope)
        {
            _logicalParameterHoistScopes.Add(scope);
        }
    }
}
