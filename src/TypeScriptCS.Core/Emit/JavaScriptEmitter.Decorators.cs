using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private bool _legacyDecorators;
    private bool _preserveDecorators;
    private int _legacyDefaultCounter;

    private void PrepareDecoratorFeatures(SourceFileSyntax sourceFile)
    {
        _legacyDecorators = _options.ExperimentalDecorators;
        _preserveDecorators = !_legacyDecorators;
        _legacyDefaultCounter = 0;
        if (!ContainsDecorators(sourceFile))
        {
            return;
        }

        if (_legacyDecorators)
        {
            RequestHelper(EmitHelperKind.Decorate);
            if (ContainsParameterDecorators(sourceFile))
            {
                RequestHelper(EmitHelperKind.Param);
            }
        }
    }

    private static bool ContainsDecorators(SyntaxNode node)
    {
        if (node.HasDecorators)
        {
            return true;
        }

        switch (node)
        {
            case SourceFileSyntax sourceFile:
                return sourceFile.Statements.Any(ContainsDecorators);
            case ModuleDeclarationSyntax { Body: not null } module:
                return ContainsDecorators(module.Body);
            case ModuleBlockSyntax block:
                return block.Statements.Any(ContainsDecorators);
            case ClassDeclarationSyntax classDeclaration:
                return classDeclaration.Members.Any(ContainsDecorators) ||
                    classDeclaration.Members.Any(static member => member is ConstructorDeclarationSyntax constructor && constructor.Parameters.Any(static parameter => parameter.HasDecorators));
            case ClassExpressionSyntax classExpression:
                return classExpression.Members.Any(ContainsDecorators);
            case PropertyDeclarationSyntax property:
                return property.Initializer is not null && ContainsDecorators(property.Initializer);
            case MethodDeclarationSyntax method:
                return method.Parameters.Any(ContainsDecorators) || (method.Body is not null && ContainsDecorators(method.Body));
            case GetAccessorDeclarationSyntax getter:
                return getter.Parameters.Any(ContainsDecorators) || (getter.Body is not null && ContainsDecorators(getter.Body));
            case SetAccessorDeclarationSyntax setter:
                return setter.Parameters.Any(ContainsDecorators) || (setter.Body is not null && ContainsDecorators(setter.Body));
            case ConstructorDeclarationSyntax constructor:
                return constructor.Parameters.Any(ContainsDecorators) || (constructor.Body is not null && ContainsDecorators(constructor.Body));
            case BlockSyntax block:
                return block.Statements.Any(ContainsDecorators);
            case FunctionDeclarationSyntax function:
                return function.Parameters.Any(ContainsDecorators) || (function.Body is not null && ContainsDecorators(function.Body));
            case VariableStatementSyntax variable:
                return variable.DeclarationList.Declarations.Any(static declaration => declaration.Initializer is not null && ContainsDecorators(declaration.Initializer));
            case ParameterSyntax parameter:
                return parameter.Initializer is not null && ContainsDecorators(parameter.Initializer);
            case ExpressionStatementSyntax expression:
                return ContainsDecorators(expression.Expression);
            case CallExpressionSyntax call:
                return ContainsDecorators(call.Expression) || call.Arguments.Any(ContainsDecorators);
            case NewExpressionSyntax newExpression:
                return ContainsDecorators(newExpression.Expression) || newExpression.Arguments.Any(ContainsDecorators);
            case ObjectLiteralExpressionSyntax objectLiteral:
                return objectLiteral.Properties.Any(ContainsDecorators);
            case PropertyAssignmentSyntax assignment:
                return ContainsDecorators(assignment.Initializer);
            case ArrayLiteralExpressionSyntax array:
                return array.Elements.Any(ContainsDecorators);
            case ParenthesizedExpressionSyntax parenthesized:
                return ContainsDecorators(parenthesized.Expression);
            case BinaryExpressionSyntax binary:
                return ContainsDecorators(binary.Left) || ContainsDecorators(binary.Right);
            case AssignmentExpressionSyntax assignment:
                return ContainsDecorators(assignment.Left) || ContainsDecorators(assignment.Right);
            case ConditionalExpressionSyntax conditional:
                return ContainsDecorators(conditional.Condition) || ContainsDecorators(conditional.WhenTrue) || ContainsDecorators(conditional.WhenFalse);
            case ReturnStatementSyntax returnStatement:
                return returnStatement.Expression is not null && ContainsDecorators(returnStatement.Expression);
            case IfStatementSyntax ifStatement:
                return ContainsDecorators(ifStatement.ThenStatement) || (ifStatement.ElseStatement is not null && ContainsDecorators(ifStatement.ElseStatement));
            case ForStatementSyntax forStatement:
                return ContainsDecorators(forStatement.Statement);
            case ForOfStatementSyntax forOf:
                return ContainsDecorators(forOf.Statement);
            case ForInStatementSyntax forIn:
                return ContainsDecorators(forIn.Statement);
            case WhileStatementSyntax whileStatement:
                return ContainsDecorators(whileStatement.Statement);
            case DoStatementSyntax doStatement:
                return ContainsDecorators(doStatement.Statement);
            case TryStatementSyntax tryStatement:
                return ContainsDecorators(tryStatement.TryBlock) ||
                    (tryStatement.CatchClause is not null && ContainsDecorators(tryStatement.CatchClause.Block)) ||
                    (tryStatement.FinallyBlock is not null && ContainsDecorators(tryStatement.FinallyBlock));
            case ArrowFunctionSyntax arrow:
                return ContainsDecorators(arrow.Body);
            case FunctionExpressionSyntax function:
                return ContainsDecorators(function.Declaration);
            case SpreadElementSyntax spread:
                return ContainsDecorators(spread.Expression);
            case SpreadAssignmentSyntax spreadAssignment:
                return ContainsDecorators(spreadAssignment.Expression);
            case AsExpressionSyntax asExpression:
                return ContainsDecorators(asExpression.Expression);
            case TypeAssertionExpressionSyntax assertion:
                return ContainsDecorators(assertion.Expression);
            case NonNullExpressionSyntax nonNull:
                return ContainsDecorators(nonNull.Expression);
            case PrefixUnaryExpressionSyntax prefix:
                return ContainsDecorators(prefix.Operand);
            case PostfixUnaryExpressionSyntax postfix:
                return ContainsDecorators(postfix.Operand);
            case PropertyAccessExpressionSyntax access:
                return ContainsDecorators(access.Expression);
            case ElementAccessExpressionSyntax element:
                return ContainsDecorators(element.Expression) || ContainsDecorators(element.ArgumentExpression);
            default:
                return false;
        }
    }

    private static bool ContainsParameterDecorators(SyntaxNode node)
    {
        switch (node)
        {
            case ClassDeclarationSyntax classDeclaration:
                return classDeclaration.Members.Any(ContainsParameterDecoratorsOnMember) || classDeclaration.Members.Any(ContainsParameterDecorators);
            case ClassExpressionSyntax classExpression:
                return classExpression.Members.Any(ContainsParameterDecoratorsOnMember) || classExpression.Members.Any(ContainsParameterDecorators);
            case SourceFileSyntax sourceFile:
                return sourceFile.Statements.Any(ContainsParameterDecorators);
            case ModuleDeclarationSyntax { Body: not null } module:
                return ContainsParameterDecorators(module.Body);
            case ModuleBlockSyntax block:
                return block.Statements.Any(ContainsParameterDecorators);
            case FunctionDeclarationSyntax function:
                return function.Parameters.Any(static parameter => parameter.HasDecorators);
            case MethodDeclarationSyntax method:
                return method.Parameters.Any(static parameter => parameter.HasDecorators);
            case ConstructorDeclarationSyntax constructor:
                return constructor.Parameters.Any(static parameter => parameter.HasDecorators);
            case GetAccessorDeclarationSyntax getter:
                return getter.Parameters.Any(static parameter => parameter.HasDecorators);
            case SetAccessorDeclarationSyntax setter:
                return setter.Parameters.Any(static parameter => parameter.HasDecorators);
            default:
                return false;
        }
    }

    private static bool ContainsParameterDecoratorsOnMember(ClassElementSyntax member)
    {
        static bool Check(IReadOnlyList<ParameterSyntax> parameters) => parameters.Any(static parameter => parameter.HasDecorators);
        return member switch
        {
            MethodDeclarationSyntax method => Check(method.Parameters),
            ConstructorDeclarationSyntax constructor => Check(constructor.Parameters),
            GetAccessorDeclarationSyntax getter => Check(getter.Parameters),
            SetAccessorDeclarationSyntax setter => Check(setter.Parameters),
            _ => false,
        };
    }

    private static bool HasMemberOrClassDecorators(ClassDeclarationSyntax declaration) =>
        declaration.HasDecorators || declaration.Members.Any(static member => member.HasDecorators || ContainsParameterDecoratorsOnMember(member));

    private static bool HasMemberOrClassDecorators(ClassExpressionSyntax expression) =>
        expression.HasDecorators || expression.Members.Any(static member => member.HasDecorators || ContainsParameterDecoratorsOnMember(member));

    private string AllocateLegacyDefaultName()
    {
        while (true)
        {
            var candidate = "default_" + (++_legacyDefaultCounter).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (_reservedIdentifiers.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private void EmitDecoratorSyntaxLines(IReadOnlyList<DecoratorSyntax> decorators)
    {
        foreach (var decorator in decorators)
        {
            _writer.Write('@');
            WriteExpression(decorator.Expression);
            _writer.WriteLine();
        }
    }

    private void EmitParameterDecoratorLines(IReadOnlyList<ParameterSyntax> parameters, int index)
    {
        if (index < parameters.Count && parameters[index].HasDecorators)
        {
            EmitDecoratorSyntaxLines(parameters[index].Decorators);
        }
    }

    private bool HasDecoratedParameters(IReadOnlyList<ParameterSyntax> parameters) =>
        _preserveDecorators && parameters.Any(static parameter => parameter.HasDecorators);

    private void WriteParameterListPreservingDecorators(IReadOnlyList<ParameterSyntax> parameters)
    {
        _writer.Write('(');
        if (HasDecoratedParameters(parameters))
        {
            _writer.WriteLine();
            for (var i = 0; i < parameters.Count; i++)
            {
                if (i > 0)
                {
                    if (parameters[i].HasDecorators)
                    {
                        _writer.Write(',');
                        _writer.WriteLine();
                    }
                    else
                    {
                        _writer.Write(", ");
                    }
                }

                EmitParameterDecoratorLines(parameters, i);
                EmitParameter(parameters[i]);
            }
        }
        else
        {
            for (var i = 0; i < parameters.Count; i++)
            {
                if (i > 0)
                {
                    _writer.Write(", ");
                }

                EmitParameter(parameters[i]);
            }
        }

        _writer.Write(')');
    }

    private void EmitLegacyMemberDecorators(ClassElementSyntax member, string localName)
    {
        var expressions = new List<Action>();
        foreach (var decorator in member.Decorators)
        {
            var expression = decorator.Expression;
            expressions.Add(() => WriteExpression(expression));
        }

        IReadOnlyList<ParameterSyntax> parameters = member switch
        {
            MethodDeclarationSyntax method => method.Parameters,
            GetAccessorDeclarationSyntax getter => getter.Parameters,
            SetAccessorDeclarationSyntax setter => setter.Parameters,
            _ => [],
        };
        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            var index = i;
            foreach (var decorator in parameter.Decorators)
            {
                var expression = decorator.Expression;
                expressions.Add(() =>
                {
                    _writer.Write("__param(");
                    _writer.Write(index.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    _writer.Write(", ");
                    WriteExpression(expression);
                    _writer.Write(')');
                });
            }
        }

        if (expressions.Count == 0 || member is ConstructorDeclarationSyntax or ClassStaticBlockDeclarationSyntax)
        {
            return;
        }

        _writer.WriteLine("__decorate([");
        _writer.Indent();
        for (var i = 0; i < expressions.Count; i++)
        {
            expressions[i]();
            if (i + 1 < expressions.Count) _writer.Write(',');
            _writer.WriteLine();
        }

        _writer.Unindent();
        _writer.Write("], ");
        _writer.Write(localName);
        var isStatic = member switch
        {
            PropertyDeclarationSyntax property => (property.Modifiers & SyntaxModifiers.Static) != 0,
            MethodDeclarationSyntax method => (method.Modifiers & SyntaxModifiers.Static) != 0,
            GetAccessorDeclarationSyntax getter => (getter.Modifiers & SyntaxModifiers.Static) != 0,
            SetAccessorDeclarationSyntax setter => (setter.Modifiers & SyntaxModifiers.Static) != 0,
            _ => false,
        };
        if (!isStatic)
        {
            _writer.Write(".prototype");
        }

        _writer.Write(", ");
        var name = member switch
        {
            PropertyDeclarationSyntax property => property.Name,
            MethodDeclarationSyntax method => method.Name,
            GetAccessorDeclarationSyntax getter => getter.Name,
            SetAccessorDeclarationSyntax setter => setter.Name,
            _ => null,
        };
        if (name is ComputedPropertyNameSyntax computed)
        {
            WriteExpression(computed.Expression);
        }
        else if (name is not null)
        {
            var rawName = name is LiteralNameSyntax ? UnquoteString(name.Value) : name.Value;
            _writer.Write(QuoteJavaScriptStringStatic(rawName));
        }
        else
        {
            _writer.Write("\"\"");
        }

        _writer.Write(", ");
        _writer.Write(member is PropertyDeclarationSyntax ? "void 0" : "null");
        _writer.WriteLine(");");
    }

    private void EmitLegacyClassDecorators(ClassDeclarationSyntax declaration, string localName)
    {
        var expressions = new List<Action>();
        foreach (var decorator in declaration.Decorators)
        {
            var expression = decorator.Expression;
            expressions.Add(() => WriteExpression(expression));
        }

        var constructor = declaration.Members.OfType<ConstructorDeclarationSyntax>().FirstOrDefault();
        if (constructor is not null)
        {
            for (var i = 0; i < constructor.Parameters.Count; i++)
            {
                var parameter = constructor.Parameters[i];
                var index = i;
                foreach (var decorator in parameter.Decorators)
                {
                    var expression = decorator.Expression;
                    expressions.Add(() =>
                    {
                        _writer.Write("__param(");
                        _writer.Write(index.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        _writer.Write(", ");
                        WriteExpression(expression);
                        _writer.Write(')');
                    });
                }
            }
        }

        if (expressions.Count > 0)
        {
            _writer.Write(localName);
            _writer.WriteLine(" = __decorate([");
            _writer.Indent();
            for (var i = 0; i < expressions.Count; i++)
            {
                expressions[i]();
                if (i + 1 < expressions.Count) _writer.Write(',');
                _writer.WriteLine();
            }

            _writer.Unindent();
            _writer.Write("], ");
            _writer.Write(localName);
            _writer.WriteLine(");");
        }
    }
}
