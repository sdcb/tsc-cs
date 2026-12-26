namespace TypeScriptCS.Semantic;

using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;

public sealed partial class Checker
{
    // Provenance: pinned typescript-go internal/checker/checker.go
    // checkThisExpression / checkThisBeforeSuper. A derived constructor body is
    // flow-walked in evaluation order; this expressions reached before a
    // definitely executed super() call report TS17009.
    private void CheckDerivedClassConstructorThisBeforeSuper(
        IReadOnlyList<HeritageClauseSyntax> heritageClauses,
        IReadOnlyList<ClassElementSyntax> members)
    {
        var extendsHeritage = heritageClauses
            .Where(static clause => clause.Token == SyntaxKind.ExtendsKeyword)
            .SelectMany(static clause => clause.Types)
            .FirstOrDefault();
        if (extendsHeritage is null || IsNullHeritageExpression(extendsHeritage.Expression))
        {
            return;
        }

        foreach (var constructor in members.OfType<ConstructorDeclarationSyntax>())
        {
            if (constructor.Body is { } body)
            {
                _ = AnalyzeSuperCallStatement(body, superCalled: false);
            }
        }
    }

    private bool AnalyzeSuperCallStatement(StatementSyntax statement, bool superCalled)
    {
        switch (statement)
        {
            case BlockSyntax block:
                return AnalyzeSuperCallStatements(block.Statements, superCalled);
            case VariableStatementSyntax variableStatement:
                return AnalyzeSuperCallVariableList(variableStatement.DeclarationList, superCalled);
            case ExpressionStatementSyntax expressionStatement:
                return AnalyzeSuperCallExpression(expressionStatement.Expression, superCalled);
            case ReturnStatementSyntax returnStatement:
                return returnStatement.Expression is { } returnExpression
                    ? AnalyzeSuperCallExpression(returnExpression, superCalled)
                    : superCalled;
            case ThrowStatementSyntax throwStatement:
                return AnalyzeSuperCallExpression(throwStatement.Expression, superCalled);
            case IfStatementSyntax ifStatement:
                var conditionState = AnalyzeSuperCallExpression(ifStatement.Condition, superCalled);
                var whenTrue = AnalyzeSuperCallStatement(ifStatement.ThenStatement, conditionState);
                var whenFalse = ifStatement.ElseStatement is { } elseStatement
                    ? AnalyzeSuperCallStatement(elseStatement, conditionState)
                    : conditionState;
                return whenTrue && whenFalse;
            case WhileStatementSyntax whileStatement:
                _ = AnalyzeSuperCallExpression(whileStatement.Condition, superCalled);
                _ = AnalyzeSuperCallStatement(whileStatement.Statement, superCalled);
                return superCalled;
            case ForStatementSyntax forStatement:
                var afterInitializer = superCalled;
                if (forStatement.InitializerDeclaration is { } initializerDeclaration)
                {
                    afterInitializer = AnalyzeSuperCallVariableList(initializerDeclaration, afterInitializer);
                }
                else if (forStatement.InitializerExpression is { } initializerExpression)
                {
                    afterInitializer = AnalyzeSuperCallExpression(initializerExpression, afterInitializer);
                }

                if (forStatement.Condition is { } forCondition)
                {
                    _ = AnalyzeSuperCallExpression(forCondition, afterInitializer);
                }

                _ = AnalyzeSuperCallStatement(forStatement.Statement, afterInitializer);
                if (forStatement.Incrementor is { } incrementor)
                {
                    _ = AnalyzeSuperCallExpression(incrementor, afterInitializer);
                }

                return afterInitializer;
            case ForInStatementSyntax forInStatement:
                var afterForInExpression = AnalyzeSuperCallExpression(forInStatement.Expression, superCalled);
                var afterForInInitializer = forInStatement.InitializerDeclaration is { } forInDeclaration
                    ? AnalyzeSuperCallVariableList(forInDeclaration, afterForInExpression)
                    : forInStatement.InitializerExpression is { } forInExpression
                        ? AnalyzeSuperCallExpression(forInExpression, afterForInExpression)
                        : afterForInExpression;
                _ = AnalyzeSuperCallStatement(forInStatement.Statement, afterForInInitializer);
                return afterForInExpression;
            case ForOfStatementSyntax forOfStatement:
                var afterForOfExpression = AnalyzeSuperCallExpression(forOfStatement.Expression, superCalled);
                var afterForOfInitializer = forOfStatement.InitializerDeclaration is { } forOfDeclaration
                    ? AnalyzeSuperCallVariableList(forOfDeclaration, afterForOfExpression)
                    : forOfStatement.InitializerExpression is { } forOfExpression
                        ? AnalyzeSuperCallExpression(forOfExpression, afterForOfExpression)
                        : afterForOfExpression;
                _ = AnalyzeSuperCallStatement(forOfStatement.Statement, afterForOfInitializer);
                return afterForOfExpression;
            case DoStatementSyntax doStatement:
                var afterBody = AnalyzeSuperCallStatement(doStatement.Statement, superCalled);
                _ = AnalyzeSuperCallExpression(doStatement.Condition, afterBody);
                return afterBody;
            case LabeledStatementSyntax labeledStatement:
                return AnalyzeSuperCallStatement(labeledStatement.Statement, superCalled);
            case ClassDeclarationSyntax classDeclaration:
                return AnalyzeSuperCallClassEvaluation(
                    classDeclaration.HeritageClauses,
                    classDeclaration.Members,
                    superCalled);
            case WithStatementSyntax withStatement:
                var afterWithExpression = AnalyzeSuperCallExpression(withStatement.Expression, superCalled);
                return AnalyzeSuperCallStatement(withStatement.Statement, afterWithExpression);
            case SwitchStatementSyntax switchStatement:
                var afterSwitchExpression = AnalyzeSuperCallExpression(switchStatement.Expression, superCalled);
                return AnalyzeSuperCallSwitch(switchStatement.CaseBlock, afterSwitchExpression);
            case TryStatementSyntax tryStatement:
                var tryState = AnalyzeSuperCallStatement(tryStatement.TryBlock, superCalled);
                var catchState = superCalled;
                if (tryStatement.CatchClause is { } catchClause)
                {
                    if (catchClause.VariableDeclaration is { } catchVariable)
                    {
                        catchState = AnalyzeSuperCallName(catchVariable.Name, catchState);
                        if (catchVariable.Initializer is { } catchInitializer)
                        {
                            catchState = AnalyzeSuperCallExpression(catchInitializer, catchState);
                        }
                    }

                    catchState = AnalyzeSuperCallStatement(catchClause.Block, catchState);
                }
                var combinedState = tryState && catchState;
                return tryStatement.FinallyBlock is { } finallyBlock
                    ? AnalyzeSuperCallStatement(finallyBlock, combinedState)
                    : combinedState;
            default:
                return superCalled;
        }
    }

    private bool AnalyzeSuperCallStatements(IReadOnlyList<StatementSyntax> statements, bool superCalled)
    {
        foreach (var statement in statements)
        {
            superCalled = AnalyzeSuperCallStatement(statement, superCalled);
        }

        return superCalled;
    }

    private bool AnalyzeSuperCallVariableList(VariableDeclarationListSyntax list, bool superCalled)
    {
        foreach (var declaration in list.Declarations)
        {
            superCalled = AnalyzeSuperCallName(declaration.Name, superCalled);
            if (declaration.Initializer is { } initializer)
            {
                superCalled = AnalyzeSuperCallExpression(initializer, superCalled);
            }
        }

        return superCalled;
    }

    private bool AnalyzeSuperCallName(NameSyntax name, bool superCalled)
    {
        switch (name)
        {
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    superCalled = AnalyzeSuperCallBindingElement(element, superCalled);
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    if (IsOmittedArrayBindingElement(element))
                    {
                        continue;
                    }

                    superCalled = AnalyzeSuperCallBindingElement(element, superCalled);
                }

                break;
            case ComputedPropertyNameSyntax computedName:
                superCalled = AnalyzeSuperCallExpression(computedName.Expression, superCalled);
                break;
        }

        return superCalled;
    }

    private bool AnalyzeSuperCallBindingElement(BindingElementSyntax element, bool superCalled)
    {
        if (element.PropertyName is ComputedPropertyNameSyntax computedName)
        {
            superCalled = AnalyzeSuperCallExpression(computedName.Expression, superCalled);
        }

        superCalled = AnalyzeSuperCallName(element.Name, superCalled);
        if (element.Initializer is { } initializer)
        {
            superCalled = AnalyzeSuperCallExpression(initializer, superCalled);
        }

        return superCalled;
    }

    private bool AnalyzeSuperCallClassEvaluation(
        IReadOnlyList<HeritageClauseSyntax> heritageClauses,
        IReadOnlyList<ClassElementSyntax> members,
        bool superCalled)
    {
        foreach (var heritageClause in heritageClauses)
        {
            if (heritageClause.Token != SyntaxKind.ExtendsKeyword)
            {
                continue;
            }

            foreach (var heritageType in heritageClause.Types)
            {
                superCalled = AnalyzeSuperCallExpression(heritageType.Expression, superCalled);
            }
        }

        foreach (var member in members)
        {
            NameSyntax? name = member switch
            {
                MethodDeclarationSyntax method => method.Name,
                GetAccessorDeclarationSyntax getter => getter.Name,
                SetAccessorDeclarationSyntax setter => setter.Name,
                PropertyDeclarationSyntax property => property.Name,
                _ => null,
            };
            if (name is ComputedPropertyNameSyntax computedName)
            {
                superCalled = AnalyzeSuperCallExpression(computedName.Expression, superCalled);
            }
        }

        return superCalled;
    }

    private bool AnalyzeSuperCallSwitch(CaseBlockSyntax caseBlock, bool superCalled)
    {
        var hasDefault = false;
        var allClausesCallSuper = true;
        foreach (var clause in caseBlock.Clauses)
        {
            if (clause is CaseClauseSyntax caseClause)
            {
                _ = AnalyzeSuperCallExpression(caseClause.Expression, superCalled);
                var clauseState = AnalyzeSuperCallStatements(caseClause.Statements, superCalled);
                allClausesCallSuper &= clauseState;
            }
            else if (clause is DefaultClauseSyntax defaultClause)
            {
                hasDefault = true;
                var clauseState = AnalyzeSuperCallStatements(defaultClause.Statements, superCalled);
                allClausesCallSuper &= clauseState;
            }
        }

        return hasDefault && allClausesCallSuper ? true : superCalled;
    }

    private bool AnalyzeSuperCallExpression(ExpressionSyntax expression, bool superCalled)
    {
        switch (expression)
        {
            case ThisExpressionSyntax thisExpression:
                if (!superCalled)
                {
                    Report(thisExpression.Span, 17009, DiagnosticMessages.Format(17009));
                }

                return superCalled;
            case SuperExpressionSyntax:
            case IdentifierExpressionSyntax:
            case LiteralExpressionSyntax:
            case RegularExpressionLiteralSyntax:
            case OmittedExpressionSyntax:
            case MetaPropertySyntax:
                return superCalled;
            case ParenthesizedExpressionSyntax parenthesized:
                return AnalyzeSuperCallExpression(parenthesized.Expression, superCalled);
            case AsExpressionSyntax asExpression:
                return AnalyzeSuperCallExpression(asExpression.Expression, superCalled);
            case TypeAssertionExpressionSyntax typeAssertion:
                return AnalyzeSuperCallExpression(typeAssertion.Expression, superCalled);
            case NonNullExpressionSyntax nonNull:
                return AnalyzeSuperCallExpression(nonNull.Expression, superCalled);
            case InstantiationExpressionSyntax instantiation:
                return AnalyzeSuperCallExpression(instantiation.Expression, superCalled);
            case SpreadElementSyntax spreadElement:
                return AnalyzeSuperCallExpression(spreadElement.Expression, superCalled);
            case YieldExpressionSyntax yieldExpression:
                return yieldExpression.Expression is { } yielded
                    ? AnalyzeSuperCallExpression(yielded, superCalled)
                    : superCalled;
            case PrefixUnaryExpressionSyntax prefixUnary:
                return AnalyzeSuperCallExpression(prefixUnary.Operand, superCalled);
            case PostfixUnaryExpressionSyntax postfixUnary:
                return AnalyzeSuperCallExpression(postfixUnary.Operand, superCalled);
            case ConditionalExpressionSyntax conditional:
                var afterCondition = AnalyzeSuperCallExpression(conditional.Condition, superCalled);
                var whenTrue = AnalyzeSuperCallExpression(conditional.WhenTrue, afterCondition);
                var whenFalse = AnalyzeSuperCallExpression(conditional.WhenFalse, afterCondition);
                return whenTrue && whenFalse;
            case BinaryExpressionSyntax binary:
                var afterLeft = AnalyzeSuperCallExpression(binary.Left, superCalled);
                if (binary.OperatorToken is SyntaxKind.AmpersandAmpersandToken or
                    SyntaxKind.BarBarToken or
                    SyntaxKind.QuestionQuestionToken)
                {
                    _ = AnalyzeSuperCallExpression(binary.Right, afterLeft);
                    return afterLeft;
                }

                return AnalyzeSuperCallExpression(binary.Right, afterLeft);
            case AssignmentExpressionSyntax assignment:
                var afterAssignmentLeft = AnalyzeSuperCallExpression(assignment.Left, superCalled);
                return AnalyzeSuperCallExpression(assignment.Right, afterAssignmentLeft);
            case CallExpressionSyntax call:
                if (call.Expression is SuperExpressionSyntax)
                {
                    foreach (var argument in call.Arguments)
                    {
                        _ = AnalyzeSuperCallExpression(argument, superCalled);
                    }

                    return true;
                }

                var afterCallee = AnalyzeSuperCallExpression(call.Expression, superCalled);
                foreach (var argument in call.Arguments)
                {
                    afterCallee = AnalyzeSuperCallExpression(argument, afterCallee);
                }

                return afterCallee;
            case NewExpressionSyntax newExpression:
                var afterNewCallee = AnalyzeSuperCallExpression(newExpression.Expression, superCalled);
                foreach (var argument in newExpression.Arguments)
                {
                    afterNewCallee = AnalyzeSuperCallExpression(argument, afterNewCallee);
                }

                return afterNewCallee;
            case PropertyAccessExpressionSyntax propertyAccess:
                return AnalyzeSuperCallExpression(propertyAccess.Expression, superCalled);
            case ElementAccessExpressionSyntax elementAccess:
                var afterElementBase = AnalyzeSuperCallExpression(elementAccess.Expression, superCalled);
                return AnalyzeSuperCallExpression(elementAccess.ArgumentExpression, afterElementBase);
            case ArrayLiteralExpressionSyntax arrayLiteral:
                var afterArrayElement = superCalled;
                foreach (var element in arrayLiteral.Elements)
                {
                    afterArrayElement = AnalyzeSuperCallExpression(element, afterArrayElement);
                }

                return afterArrayElement;
            case ObjectLiteralExpressionSyntax objectLiteral:
                var afterObjectProperty = superCalled;
                foreach (var property in objectLiteral.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax assignment:
                            if (assignment.Name is ComputedPropertyNameSyntax computedName)
                            {
                                afterObjectProperty = AnalyzeSuperCallExpression(computedName.Expression, afterObjectProperty);
                            }

                            afterObjectProperty = AnalyzeSuperCallExpression(assignment.Initializer, afterObjectProperty);
                            break;
                        case ShorthandPropertyAssignmentSyntax shorthand:
                            if (shorthand.Initializer is { } shorthandInitializer)
                            {
                                afterObjectProperty = AnalyzeSuperCallExpression(shorthandInitializer, afterObjectProperty);
                            }

                            break;
                        case SpreadAssignmentSyntax spread:
                            afterObjectProperty = AnalyzeSuperCallExpression(spread.Expression, afterObjectProperty);
                            break;
                        case MethodDeclarationSyntax method:
                            if (method.Name is ComputedPropertyNameSyntax methodComputedName)
                            {
                                afterObjectProperty = AnalyzeSuperCallExpression(
                                    methodComputedName.Expression,
                                    afterObjectProperty);
                            }

                            break;
                        case GetAccessorDeclarationSyntax getter:
                            if (getter.Name is ComputedPropertyNameSyntax getterComputedName)
                            {
                                afterObjectProperty = AnalyzeSuperCallExpression(
                                    getterComputedName.Expression,
                                    afterObjectProperty);
                            }

                            break;
                        case SetAccessorDeclarationSyntax setter:
                            if (setter.Name is ComputedPropertyNameSyntax setterComputedName)
                            {
                                afterObjectProperty = AnalyzeSuperCallExpression(
                                    setterComputedName.Expression,
                                    afterObjectProperty);
                            }

                            break;
                    }
                }

                return afterObjectProperty;
            case TemplateExpressionSyntax template:
                var afterTemplateSpan = superCalled;
                foreach (var span in template.Spans)
                {
                    afterTemplateSpan = AnalyzeSuperCallExpression(span.Expression, afterTemplateSpan);
                }

                return afterTemplateSpan;
            case TaggedTemplateExpressionSyntax taggedTemplate:
                var afterTag = AnalyzeSuperCallExpression(taggedTemplate.Tag, superCalled);
                return AnalyzeSuperCallExpression(taggedTemplate.Template, afterTag);
            case JsxElementSyntax jsxElement:
            {
                var afterJsxOpen = AnalyzeSuperCallExpression(jsxElement.OpeningElement, superCalled);
                foreach (var child in jsxElement.Children)
                {
                    afterJsxOpen = AnalyzeSuperCallExpression(child, afterJsxOpen);
                }

                return AnalyzeSuperCallExpression(jsxElement.ClosingElement, afterJsxOpen);
            }
            case JsxSelfClosingElementSyntax jsxSelfClosing:
            {
                var afterTagName = AnalyzeSuperCallExpression(jsxSelfClosing.TagName, superCalled);
                return AnalyzeSuperCallJsxAttributes(jsxSelfClosing.Attributes, afterTagName);
            }
            case JsxOpeningElementSyntax jsxOpening:
            {
                var afterTagName = AnalyzeSuperCallExpression(jsxOpening.TagName, superCalled);
                return AnalyzeSuperCallJsxAttributes(jsxOpening.Attributes, afterTagName);
            }
            case JsxClosingElementSyntax jsxClosing:
                return AnalyzeSuperCallExpression(jsxClosing.TagName, superCalled);
            case JsxFragmentSyntax jsxFragment:
            {
                var afterFragment = superCalled;
                foreach (var child in jsxFragment.Children)
                {
                    afterFragment = AnalyzeSuperCallExpression(child, afterFragment);
                }

                return afterFragment;
            }
            case JsxAttributesSyntax jsxAttributes:
                return AnalyzeSuperCallJsxAttributes(jsxAttributes, superCalled);
            case JsxExpressionSyntax { Expression: { } jsxExpression }:
                return AnalyzeSuperCallExpression(jsxExpression, superCalled);
            case ArrowFunctionSyntax:
            case FunctionExpressionSyntax:
                return superCalled;
            case ClassExpressionSyntax classExpression:
                return AnalyzeSuperCallClassEvaluation(
                    classExpression.HeritageClauses,
                    classExpression.Members,
                    superCalled);
            default:
                return superCalled;
        }
    }

    private bool AnalyzeSuperCallJsxAttributes(JsxAttributesSyntax attributes, bool superCalled)
    {
        foreach (var attribute in attributes.Properties)
        {
            switch (attribute)
            {
                case JsxAttributeSyntax { Initializer: { } initializer }:
                    superCalled = AnalyzeSuperCallExpression(initializer, superCalled);
                    break;
                case JsxSpreadAttributeSyntax spread:
                    superCalled = AnalyzeSuperCallExpression(spread.Expression, superCalled);
                    break;
            }
        }

        return superCalled;
    }
}
