using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private readonly Dictionary<SyntaxNode, string> _logicalCaptureTemps = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, string> _logicalResultTemps = new(ReferenceEqualityComparer.Instance);
    private readonly List<string> _logicalAssignmentTempDeclarations = [];
    private readonly List<string> _nullishTempDeclarations = [];
    private readonly List<AssignmentExpressionSyntax> _pendingNullishAssignments = [];
    private readonly List<ExpressionSyntax> _pendingLogicalCaptures = [];
    private readonly HashSet<SyntaxNode> _pendingLogicalCaptureSet = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, BlockSyntax?> _logicalPendingScopes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<BlockSyntax, List<string>> _scopedNullishTempDeclarations = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<BlockSyntax, List<string>> _scopedLogicalTempDeclarations = new(ReferenceEqualityComparer.Instance);
    private BlockSyntax? _logicalFunctionScope;

    private sealed class LogicalTempScope
    {
        public int NextIndex;
        public HashSet<string> GeneratedNames { get; } = new(StringComparer.Ordinal);
    }

    private readonly Dictionary<BlockSyntax, LogicalTempScope> _scopedLogicalTempSequences =
        new(ReferenceEqualityComparer.Instance);
    private LogicalTempScope? _topLevelLogicalTempSequence;

    private void PrepareLogicalAssignments(SourceFileSyntax sourceFile)
    {
        _logicalCaptureTemps.Clear();
        _logicalResultTemps.Clear();
        _logicalAssignmentTempDeclarations.Clear();
        _nullishTempDeclarations.Clear();
        _pendingNullishAssignments.Clear();
        _pendingLogicalCaptures.Clear();
        _pendingLogicalCaptureSet.Clear();
        _logicalPendingScopes.Clear();
        _scopedNullishTempDeclarations.Clear();
        _scopedLogicalTempDeclarations.Clear();
        _scopedLogicalTempSequences.Clear();
        _topLevelLogicalTempSequence = null;
        _logicalFunctionScope = null;

        // The pinned estransforms chain applies the ES2021 logical-assignment transformer for
        // targets below ES2021, so &&=, ||=, and ??= all need lowering in that range.
        if (_options.IsTargetAtLeast(2021))
        {
            return;
        }

        foreach (var statement in sourceFile.Statements)
        {
            VisitLogicalStatement(statement);
        }

        // Printer-generated names for the later ES2020 nullish pass are numbered ahead of the
        // ES2021 logical-assignment captures and emitted as a separate leading declaration group.
        if (!_options.IsTargetAtLeast(2020))
        {
            foreach (var assignment in _pendingNullishAssignments)
            {
                var temp = AllocateLogicalTempName(_logicalPendingScopes[assignment]);
                if (_logicalPendingScopes.TryGetValue(assignment, out var scope) && scope is not null)
                {
                    AddScopedTemp(_scopedNullishTempDeclarations, scope, temp);
                }
                else
                {
                    _nullishTempDeclarations.Add(temp);
                }

                _logicalResultTemps[assignment] = temp;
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
    }

    private string AllocateLogicalTempName(BlockSyntax? scope)
    {
        var state = scope is null
            ? (_topLevelLogicalTempSequence ??= new LogicalTempScope())
            : GetScopedLogicalTempSequence(scope);
        while (true)
        {
            var index = state.NextIndex++;
            if (IsReservedTempSlot(index))
            {
                continue;
            }

            var name = FormatTempVariableName(index);
            // User identifiers and class-feature temporaries are file-level reservations.
            // Logical-assignment temporaries are local to their function scope and may reuse
            // the same short names in sibling/nested scopes, matching the oracle name generator.
            if (_reservedIdentifiers.Contains(name) ||
                (scope is null && _objectRestFileHoistedTempNames.Contains(name)) ||
                !state.GeneratedNames.Add(name))
            {
                continue;
            }

            return name;
        }
    }

    private LogicalTempScope GetScopedLogicalTempSequence(BlockSyntax scope)
    {
        if (!_scopedLogicalTempSequences.TryGetValue(scope, out var state))
        {
            state = new LogicalTempScope();
            _scopedLogicalTempSequences[scope] = state;
        }

        return state;
    }

    private static void AddScopedTemp(Dictionary<BlockSyntax, List<string>> scopes, BlockSyntax block, string temp)
    {
        if (!scopes.TryGetValue(block, out var names))
        {
            names = [];
            scopes[block] = names;
        }

        names.Add(temp);
    }

    private void EmitScopedLogicalTempDeclarations(BlockSyntax block)
    {
        _scopedNullishTempDeclarations.TryGetValue(block, out var nullish);
        _scopedLogicalTempDeclarations.TryGetValue(block, out var logical);
        if (nullish is null && logical is null)
        {
            return;
        }

        var names = new List<string>((nullish?.Count ?? 0) + (logical?.Count ?? 0));
        if (nullish is not null)
        {
            names.AddRange(nullish);
        }

        if (logical is not null)
        {
            names.AddRange(logical);
        }

        _writer.Write("var ");
        _writer.Write(string.Join(", ", names));
        _writer.WriteLine(";");
    }

    private void EmitLogicalTempDeclarations()
    {
        if (_nullishTempDeclarations.Count > 0)
        {
            _writer.Write("var ");
            _writer.Write(string.Join(", ", _nullishTempDeclarations));
            _writer.WriteLine(";");
        }

        if (_logicalAssignmentTempDeclarations.Count > 0)
        {
            _writer.Write("var ");
            _writer.Write(string.Join(", ", _logicalAssignmentTempDeclarations));
            _writer.WriteLine(";");
        }
    }

    private bool TryWriteLoweredLogicalAssignment(AssignmentExpressionSyntax assignment)
    {
        if (_options.IsTargetAtLeast(2021) ||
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
        // property/index receivers are cached in hoisted temporaries.
        var left = UnwrapParentheses(assignment.Left);
        var right = UnwrapParentheses(assignment.Right);
        var logicalOperator = assignment.OperatorToken switch
        {
            SyntaxKind.AmpersandAmpersandEqualsToken => "&&",
            SyntaxKind.BarBarEqualsToken => "||",
            _ => "??",
        };

        if (assignment.OperatorToken == SyntaxKind.QuestionQuestionEqualsToken && !_options.IsTargetAtLeast(2020))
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
        WriteExpression(right);
        _writer.Write(')');
    }

    private void WriteLogicalConditionLeft(ExpressionSyntax left)
    {
        switch (left)
        {
            case PropertyAccessExpressionSyntax access:
                WriteLogicalConditionReceiver(access.Expression);
                _writer.Write(access.IsOptional ? "?." : ".");
                WriteIdentifier(access.Name);
                break;
            case ElementAccessExpressionSyntax element:
                WriteLogicalConditionReceiver(element.Expression);
                _writer.Write(element.IsOptional ? "?.[" : "[");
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
                _writer.Write(access.IsOptional ? "?." : ".");
                WriteIdentifier(access.Name);
                break;
            case ElementAccessExpressionSyntax element:
                WriteLogicalAssignmentReceiver(element.Expression);
                _writer.Write(element.IsOptional ? "?.[" : "[");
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
        foreach (var parameter in parameters)
        {
            VisitLogicalName(parameter.Name);
            if (parameter.Initializer is not null) VisitLogicalExpression(parameter.Initializer);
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
                    VisitLogicalInFunctionScope(constructor.Body, () =>
                    {
                        VisitLogicalParameters(constructor.Parameters);
                        if (constructor.Body is not null) VisitLogicalStatement(constructor.Body);
                    });
                    break;
                case MethodDeclarationSyntax method:
                    VisitLogicalName(method.Name);
                    VisitLogicalInFunctionScope(method.Body, () =>
                    {
                        VisitLogicalParameters(method.Parameters);
                        if (method.Body is not null) VisitLogicalStatement(method.Body);
                    });
                    break;
                case GetAccessorDeclarationSyntax getter:
                    VisitLogicalName(getter.Name);
                    VisitLogicalInFunctionScope(getter.Body, () =>
                    {
                        VisitLogicalParameters(getter.Parameters);
                        if (getter.Body is not null) VisitLogicalStatement(getter.Body);
                    });
                    break;
                case SetAccessorDeclarationSyntax setter:
                    VisitLogicalName(setter.Name);
                    VisitLogicalInFunctionScope(setter.Body, () =>
                    {
                        VisitLogicalParameters(setter.Parameters);
                        if (setter.Body is not null) VisitLogicalStatement(setter.Body);
                    });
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

    private void VisitLogicalInFunctionScope(BlockSyntax? body, Action visit)
    {
        var previous = _logicalFunctionScope;
        if (body is not null)
        {
            _logicalFunctionScope = body;
        }

        try
        {
            visit();
        }
        finally
        {
            _logicalFunctionScope = previous;
        }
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
                if (arrow.Body is BlockSyntax arrowBlock)
                {
                    VisitLogicalInFunctionScope(arrowBlock, () =>
                    {
                        VisitLogicalParameters(arrow.Parameters);
                        VisitLogicalStatement(arrowBlock);
                    });
                }
                else
                {
                    VisitLogicalParameters(arrow.Parameters);
                    if (arrow.Body is ExpressionSyntax arrowExpression) VisitLogicalExpression(arrowExpression);
                }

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
            !_options.IsTargetAtLeast(2020) &&
            !IsSimpleCopiableExpression(left))
        {
            _pendingNullishAssignments.Add(assignment);
            _logicalPendingScopes[assignment] = _logicalFunctionScope;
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
    }
}
