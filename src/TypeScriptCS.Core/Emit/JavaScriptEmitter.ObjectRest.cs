using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    // The upstream object-rest transform flattens binding patterns only below ES2018.
    // ES2018 and newer preserve native object rest syntax in the pinned oracle.
    private enum ObjectRestFlattenLevel
    {
        All = 0,
        ObjectRest = 1,
    }

    private sealed class ObjectRestTempScope
    {
        public int NextIndex { get; set; }

        public BlockSyntax? LogicalScopeBlock { get; set; }

        public HashSet<string> Used { get; } = new(StringComparer.Ordinal);
    }

    private enum ObjectRestParameterActionKind
    {
        FirstRestPattern,
        FollowingPattern,
        FollowingSimpleDefault,
    }

    private sealed record ObjectRestParameterAction(
        ObjectRestParameterActionKind Kind,
        ParameterSyntax Parameter);

    private sealed record ObjectRestParameterRewrite(
        bool ReplaceWithTemp,
        bool DropInitializer);

    private sealed record ObjectRestParameterPlan(
        IReadOnlyList<ObjectRestParameterAction> Actions);

    private bool _objectRestTransformActive;
    private ObjectRestTempScope? _objectRestFileScope;
    private Stack<ObjectRestTempScope>? _objectRestScopeStackStorage;
    private Dictionary<BlockSyntax, ObjectRestTempScope>? _objectRestScopesByBlockStorage;
    private Dictionary<ArrowFunctionSyntax, ObjectRestTempScope>? _objectRestScopesByArrowStorage;
    private Dictionary<BlockSyntax, ObjectRestParameterPlan>? _objectRestParameterPlansByBlockStorage;
    private Dictionary<ArrowFunctionSyntax, ObjectRestParameterPlan>? _objectRestParameterPlansByArrowStorage;
    private Dictionary<ParameterSyntax, ObjectRestParameterRewrite>? _objectRestParameterRewritesStorage;
    private Dictionary<ParameterSyntax, ObjectRestTempScope>? _objectRestParameterScopesStorage;
    private Dictionary<ParameterSyntax, string>? _objectRestParameterTempsStorage;
    private Stack<ObjectRestTempScope> _objectRestScopeStack => _objectRestScopeStackStorage ??= new();
    private Dictionary<BlockSyntax, ObjectRestTempScope> _objectRestScopesByBlock => _objectRestScopesByBlockStorage ??= [];
    private Dictionary<ArrowFunctionSyntax, ObjectRestTempScope> _objectRestScopesByArrow => _objectRestScopesByArrowStorage ??= [];
    private Dictionary<BlockSyntax, ObjectRestParameterPlan> _objectRestParameterPlansByBlock => _objectRestParameterPlansByBlockStorage ??= [];
    private Dictionary<ArrowFunctionSyntax, ObjectRestParameterPlan> _objectRestParameterPlansByArrow => _objectRestParameterPlansByArrowStorage ??= [];
    private Dictionary<ParameterSyntax, ObjectRestParameterRewrite> _objectRestParameterRewrites => _objectRestParameterRewritesStorage ??= [];
    private Dictionary<ParameterSyntax, ObjectRestTempScope> _objectRestParameterScopes => _objectRestParameterScopesStorage ??= [];
    private Dictionary<ParameterSyntax, string> _objectRestParameterTemps => _objectRestParameterTempsStorage ??= [];

    private sealed class ObjectRestSyntaxScanner(JavaScriptEmitter emitter)
    {
        private readonly JavaScriptEmitter _emitter = emitter;

        public bool HasObjectRest { get; private set; }

        public void ScanSourceFile(SourceFileSyntax sourceFile) => ScanStatements(sourceFile.Statements);

        private ObjectRestTempScope RegisterFunction(
            IReadOnlyList<ParameterSyntax> parameters,
            BlockSyntax? body,
            ArrowFunctionSyntax? arrow = null)
        {
            var scope = new ObjectRestTempScope();
            scope.LogicalScopeBlock = body;
            if (body is not null)
            {
                _emitter._objectRestScopesByBlock[body] = scope;
            }

            if (arrow is not null)
            {
                _emitter._objectRestScopesByArrow[arrow] = scope;
            }

            ObjectRestParameterPlan? plan = null;
            var actions = new List<ObjectRestParameterAction>();
            var foundLeadingRestPattern = false;
            foreach (var parameter in parameters)
            {
                _emitter._objectRestParameterScopes[parameter] = scope;
                var containsObjectRest = NameContainsObjectRest(parameter.Name);
                if (containsObjectRest)
                {
                    HasObjectRest = true;
                }

                if (!foundLeadingRestPattern)
                {
                    if (containsObjectRest)
                    {
                        foundLeadingRestPattern = true;
                        _emitter._objectRestParameterRewrites[parameter] = new ObjectRestParameterRewrite(
                            ReplaceWithTemp: true,
                            DropInitializer: false);
                        actions.Add(new ObjectRestParameterAction(ObjectRestParameterActionKind.FirstRestPattern, parameter));
                    }

                    continue;
                }

                if (parameter.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax)
                {
                    _emitter._objectRestParameterRewrites[parameter] = new ObjectRestParameterRewrite(
                        ReplaceWithTemp: true,
                        DropInitializer: true);
                    actions.Add(new ObjectRestParameterAction(ObjectRestParameterActionKind.FollowingPattern, parameter));
                }
                else
                {
                    _emitter._objectRestParameterRewrites[parameter] = new ObjectRestParameterRewrite(
                        ReplaceWithTemp: false,
                        DropInitializer: true);
                    if (parameter.Initializer is not null)
                    {
                        actions.Add(new ObjectRestParameterAction(ObjectRestParameterActionKind.FollowingSimpleDefault, parameter));
                    }
                }
            }

            if (foundLeadingRestPattern)
            {
                plan = new ObjectRestParameterPlan(actions);
                if (body is not null)
                {
                    _emitter._objectRestParameterPlansByBlock[body] = plan;
                }

                if (arrow is not null)
                {
                    _emitter._objectRestParameterPlansByArrow[arrow] = plan;
                }
            }

            return scope;
        }

        private void ScanParameters(IReadOnlyList<ParameterSyntax> parameters)
        {
            foreach (var parameter in parameters)
            {
                ScanExpression(parameter.Initializer);
            }
        }

        private void ScanStatements(IReadOnlyList<StatementSyntax> statements)
        {
            foreach (var statement in statements)
            {
                ScanStatement(statement);
            }
        }

        private void ScanStatement(StatementSyntax statement)
        {
            switch (statement)
            {
                case BlockSyntax block:
                    ScanStatements(block.Statements);
                    break;
                case VariableStatementSyntax variable:
                    if ((variable.Modifiers & SyntaxModifiers.Declare) != 0)
                    {
                        break;
                    }

                    foreach (var declaration in variable.DeclarationList.Declarations)
                    {
                        if (NameContainsObjectRest(declaration.Name))
                        {
                            HasObjectRest = true;
                        }

                        ScanExpression(declaration.Initializer);
                    }

                    break;
                case FunctionDeclarationSyntax function:
                    if ((function.Modifiers & SyntaxModifiers.Declare) != 0 || function.Body is null)
                    {
                        break;
                    }

                    RegisterFunction(function.Parameters, function.Body);
                    ScanParameters(function.Parameters);
                    ScanStatements(function.Body.Statements);
                    break;
                case ClassDeclarationSyntax classDeclaration:
                    if ((classDeclaration.Modifiers & SyntaxModifiers.Declare) != 0)
                    {
                        break;
                    }

                    ScanClass(classDeclaration.HeritageClauses, classDeclaration.Members);
                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    if ((enumDeclaration.Modifiers & SyntaxModifiers.Declare) == 0)
                    {
                        foreach (var member in enumDeclaration.Members)
                        {
                            ScanExpression(member.Initializer);
                        }
                    }

                    break;
                case ModuleDeclarationSyntax module:
                    if ((module.Modifiers & SyntaxModifiers.Declare) == 0 && module.ModuleBlock is { } moduleBlock)
                    {
                        ScanStatements(moduleBlock.Statements);
                    }

                    break;
                case ExpressionStatementSyntax expression:
                    ScanExpression(expression.Expression);
                    break;
                case ReturnStatementSyntax returnStatement:
                    ScanExpression(returnStatement.Expression);
                    break;
                case ThrowStatementSyntax throwStatement:
                    ScanExpression(throwStatement.Expression);
                    break;
                case IfStatementSyntax ifStatement:
                    ScanExpression(ifStatement.Condition);
                    ScanStatement(ifStatement.ThenStatement);
                    if (ifStatement.ElseStatement is not null)
                    {
                        ScanStatement(ifStatement.ElseStatement);
                    }

                    break;
                case WhileStatementSyntax whileStatement:
                    ScanExpression(whileStatement.Condition);
                    ScanStatement(whileStatement.Statement);
                    break;
                case DoStatementSyntax doStatement:
                    ScanStatement(doStatement.Statement);
                    ScanExpression(doStatement.Condition);
                    break;
                case ForStatementSyntax forStatement:
                    if (forStatement.InitializerDeclaration is { } forInitializer)
                    {
                        ScanDeclarationList(forInitializer);
                    }

                    ScanExpression(forStatement.InitializerExpression);
                    ScanExpression(forStatement.Condition);
                    ScanExpression(forStatement.Incrementor);
                    ScanStatement(forStatement.Statement);
                    break;
                case ForInStatementSyntax forIn:
                    if (forIn.InitializerDeclaration is { } forInInitializer)
                    {
                        ScanDeclarationList(forInInitializer);
                    }

                    ScanExpression(forIn.InitializerExpression);
                    ScanExpression(forIn.Expression);
                    ScanStatement(forIn.Statement);
                    break;
                case ForOfStatementSyntax forOf:
                    if (forOf.InitializerDeclaration is { } forOfInitializer)
                    {
                        ScanDeclarationList(forOfInitializer);
                    }

                    ScanExpression(forOf.InitializerExpression);
                    ScanExpression(forOf.Expression);
                    ScanStatement(forOf.Statement);
                    break;
                case SwitchStatementSyntax switchStatement:
                    ScanExpression(switchStatement.Expression);
                    foreach (var clause in switchStatement.Clauses)
                    {
                        if (clause is CaseClauseSyntax caseClause)
                        {
                            ScanExpression(caseClause.Expression);
                        }

                        ScanStatements(clause.Statements);
                    }

                    break;
                case TryStatementSyntax tryStatement:
                    ScanStatement(tryStatement.TryBlock);
                    if (tryStatement.CatchClause is { } catchClause)
                    {
                        if (catchClause.VariableDeclaration is { } catchVariable && NameContainsObjectRest(catchVariable.Name))
                        {
                            HasObjectRest = true;
                        }

                        ScanStatement(catchClause.Block);
                    }

                    if (tryStatement.FinallyBlock is not null)
                    {
                        ScanStatement(tryStatement.FinallyBlock);
                    }

                    break;
                case LabeledStatementSyntax labeled:
                    ScanStatement(labeled.Statement);
                    break;
                case WithStatementSyntax withStatement:
                    ScanExpression(withStatement.Expression);
                    ScanStatement(withStatement.Statement);
                    break;
                case ExportAssignmentSyntax exportAssignment:
                    ScanExpression(exportAssignment.Expression);
                    break;
            }
        }

        private void ScanDeclarationList(VariableDeclarationListSyntax list)
        {
            foreach (var declaration in list.Declarations)
            {
                if (NameContainsObjectRest(declaration.Name))
                {
                    HasObjectRest = true;
                }

                ScanExpression(declaration.Initializer);
            }
        }

        private void ScanClass(
            IReadOnlyList<HeritageClauseSyntax> heritageClauses,
            IReadOnlyList<ClassElementSyntax> members)
        {
            foreach (var clause in heritageClauses)
            {
                foreach (var type in clause.Types)
                {
                    ScanExpression(type.Expression);
                }
            }

            foreach (var member in members)
            {
                switch (member)
                {
                    case ConstructorDeclarationSyntax { Body: not null } constructor:
                        RegisterFunction(constructor.Parameters, constructor.Body);
                        ScanParameters(constructor.Parameters);
                        ScanStatements(constructor.Body.Statements);
                        break;
                    case MethodDeclarationSyntax { Body: not null } method:
                        RegisterFunction(method.Parameters, method.Body);
                        ScanParameters(method.Parameters);
                        ScanStatements(method.Body.Statements);
                        break;
                    case GetAccessorDeclarationSyntax { Body: not null } getter:
                        RegisterFunction(getter.Parameters, getter.Body);
                        ScanParameters(getter.Parameters);
                        ScanStatements(getter.Body.Statements);
                        break;
                    case SetAccessorDeclarationSyntax { Body: not null } setter:
                        RegisterFunction(setter.Parameters, setter.Body);
                        ScanParameters(setter.Parameters);
                        ScanStatements(setter.Body.Statements);
                        break;
                    case ClassStaticBlockDeclarationSyntax staticBlock:
                        RegisterFunction([], staticBlock.Body);
                        ScanStatements(staticBlock.Body.Statements);
                        break;
                    case PropertyDeclarationSyntax property:
                        ScanExpression(property.Initializer);
                        break;
                }
            }
        }

        private void ScanExpression(ExpressionSyntax? expression)
        {
            if (expression is null)
            {
                return;
            }

            switch (expression)
            {
                case ObjectLiteralExpressionSyntax objectLiteral:
                    foreach (var property in objectLiteral.Properties)
                    {
                        switch (property)
                        {
                            case PropertyAssignmentSyntax assignment:
                                ScanExpression(assignment.Initializer);
                                break;
                            case ShorthandPropertyAssignmentSyntax shorthand:
                                ScanExpression(shorthand.Initializer);
                                break;
                            case SpreadAssignmentSyntax spread:
                                ScanExpression(spread.Expression);
                                break;
                            case MethodDeclarationSyntax { Body: not null } method:
                                RegisterFunction(method.Parameters, method.Body);
                                ScanParameters(method.Parameters);
                                ScanStatements(method.Body.Statements);
                                break;
                            case GetAccessorDeclarationSyntax { Body: not null } getter:
                                RegisterFunction(getter.Parameters, getter.Body);
                                ScanParameters(getter.Parameters);
                                ScanStatements(getter.Body.Statements);
                                break;
                            case SetAccessorDeclarationSyntax { Body: not null } setter:
                                RegisterFunction(setter.Parameters, setter.Body);
                                ScanParameters(setter.Parameters);
                                ScanStatements(setter.Body.Statements);
                                break;
                        }
                    }

                    break;
                case ArrayLiteralExpressionSyntax arrayLiteral:
                    foreach (var element in arrayLiteral.Elements)
                    {
                        ScanExpression(element);
                    }

                    break;
                case ParenthesizedExpressionSyntax parenthesized:
                    ScanExpression(parenthesized.Expression);
                    break;
                case PrefixUnaryExpressionSyntax prefix:
                    ScanExpression(prefix.Operand);
                    break;
                case PostfixUnaryExpressionSyntax postfix:
                    ScanExpression(postfix.Operand);
                    break;
                case AssignmentExpressionSyntax assignment:
                    if (assignment.OperatorToken == SyntaxKind.EqualsToken &&
                        assignment.Left is ObjectLiteralExpressionSyntax or ArrayLiteralExpressionSyntax &&
                        AssignmentPatternContainsObjectRest(assignment.Left))
                    {
                        HasObjectRest = true;
                    }

                    ScanExpression(assignment.Left);
                    ScanExpression(assignment.Right);
                    break;
                case BinaryExpressionSyntax binary:
                    ScanExpression(binary.Left);
                    ScanExpression(binary.Right);
                    break;
                case ConditionalExpressionSyntax conditional:
                    ScanExpression(conditional.Condition);
                    ScanExpression(conditional.WhenTrue);
                    ScanExpression(conditional.WhenFalse);
                    break;
                case PropertyAccessExpressionSyntax access:
                    ScanExpression(access.Expression);
                    break;
                case ElementAccessExpressionSyntax elementAccess:
                    ScanExpression(elementAccess.Expression);
                    ScanExpression(elementAccess.ArgumentExpression);
                    break;
                case CallExpressionSyntax call:
                    ScanExpression(call.Expression);
                    foreach (var argument in call.Arguments)
                    {
                        ScanExpression(argument);
                    }

                    break;
                case NewExpressionSyntax newExpression:
                    ScanExpression(newExpression.Expression);
                    foreach (var argument in newExpression.Arguments)
                    {
                        ScanExpression(argument);
                    }

                    break;
                case SpreadElementSyntax spreadElement:
                    ScanExpression(spreadElement.Expression);
                    break;
                case AsExpressionSyntax asExpression:
                    ScanExpression(asExpression.Expression);
                    break;
                case TypeAssertionExpressionSyntax typeAssertion:
                    ScanExpression(typeAssertion.Expression);
                    break;
                case NonNullExpressionSyntax nonNull:
                    ScanExpression(nonNull.Expression);
                    break;
                case InstantiationExpressionSyntax instantiation:
                    ScanExpression(instantiation.Expression);
                    break;
                case ArrowFunctionSyntax arrow:
                    if (arrow.Body is BlockSyntax arrowBlock)
                    {
                        RegisterFunction(arrow.Parameters, arrowBlock, arrow);
                        ScanParameters(arrow.Parameters);
                        ScanStatements(arrowBlock.Statements);
                    }
                    else
                    {
                        RegisterFunction(arrow.Parameters, null, arrow);
                        ScanParameters(arrow.Parameters);
                        ScanExpression((ExpressionSyntax)arrow.Body);
                    }

                    break;
                case FunctionExpressionSyntax functionExpression:
                    if (functionExpression.Declaration.Body is { } functionBody)
                    {
                        RegisterFunction(functionExpression.Declaration.Parameters, functionBody);
                        ScanParameters(functionExpression.Declaration.Parameters);
                        ScanStatements(functionBody.Statements);
                    }

                    break;
                case ClassExpressionSyntax classExpression:
                    ScanClass(classExpression.HeritageClauses, classExpression.Members);
                    break;
                case TemplateExpressionSyntax template:
                    foreach (var span in template.Spans)
                    {
                        ScanExpression(span.Expression);
                    }

                    break;
                case TaggedTemplateExpressionSyntax taggedTemplate:
                    ScanExpression(taggedTemplate.Tag);
                    ScanExpression(taggedTemplate.Template);
                    break;
                case YieldExpressionSyntax yieldExpression:
                    ScanExpression(yieldExpression.Expression);
                    break;
                case JsxElementSyntax jsxElement:
                    ScanExpression(jsxElement.OpeningElement.TagName);
                    ScanJsxAttributes(jsxElement.OpeningElement.Attributes);
                    foreach (var child in jsxElement.Children)
                    {
                        ScanExpression(child);
                    }

                    break;
                case JsxSelfClosingElementSyntax jsxSelfClosing:
                    ScanExpression(jsxSelfClosing.TagName);
                    ScanJsxAttributes(jsxSelfClosing.Attributes);
                    break;
                case JsxFragmentSyntax jsxFragment:
                    foreach (var child in jsxFragment.Children)
                    {
                        ScanExpression(child);
                    }

                    break;
                case JsxExpressionSyntax jsxExpression:
                    ScanExpression(jsxExpression.Expression);
                    break;
            }
        }

        private void ScanJsxAttributes(JsxAttributesSyntax attributes)
        {
            foreach (var property in attributes.Properties)
            {
                switch (property)
                {
                    case JsxAttributeSyntax attribute:
                        ScanExpression(attribute.Initializer);
                        break;
                    case JsxSpreadAttributeSyntax spread:
                        ScanExpression(spread.Expression);
                        break;
                }
            }
        }
    }

    private static bool NameContainsObjectRest(NameSyntax name) => name switch
    {
        ObjectBindingPatternSyntax objectPattern => objectPattern.Elements.Any(static element =>
            element.IsRest || NameContainsObjectRest(element.Name)),
        ArrayBindingPatternSyntax arrayPattern => arrayPattern.Elements.Any(static element =>
            NameContainsObjectRest(element.Name)),
        _ => false,
    };

    private static bool AssignmentPatternContainsObjectRest(ExpressionSyntax expression) => expression switch
    {
        ObjectLiteralExpressionSyntax objectLiteral => objectLiteral.Properties.Any(static property => property switch
        {
            SpreadAssignmentSyntax => true,
            PropertyAssignmentSyntax assignment => AssignmentElementTargetContainsObjectRest(assignment.Initializer),
            ShorthandPropertyAssignmentSyntax => false,
            _ => false,
        }),
        ArrayLiteralExpressionSyntax arrayLiteral => arrayLiteral.Elements.Any(static element =>
            element is not SpreadElementSyntax and not OmittedExpressionSyntax &&
            AssignmentPatternContainsObjectRest(element)),
        AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignment =>
            AssignmentPatternContainsObjectRest(assignment.Left),
        _ => false,
    };

    private static bool AssignmentElementTargetContainsObjectRest(ExpressionSyntax expression) => expression switch
    {
        AssignmentExpressionSyntax { OperatorToken: SyntaxKind.EqualsToken } assignment =>
            AssignmentPatternContainsObjectRest(assignment.Left),
        ObjectLiteralExpressionSyntax or ArrayLiteralExpressionSyntax =>
            AssignmentPatternContainsObjectRest(expression),
        ParenthesizedExpressionSyntax parenthesized =>
            AssignmentPatternContainsObjectRest(parenthesized.Expression),
        _ => false,
    };
}
