using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private bool _hasUsingTransform;
    private bool _hasUsingInSource;

    private void PrepareUsingFeatures(SourceFileSyntax sourceFile)
    {
        _hasUsingTransform = false;
        _hasUsingInSource = false;
        if (_options.IsTargetEsNext)
        {
            return;
        }

        foreach (var statement in sourceFile.Statements)
        {
            if (ContainsUsing(statement))
            {
                _hasUsingInSource = true;
                break;
            }
        }

        if (!_hasUsingInSource)
        {
            return;
        }

        _hasUsingTransform = true;
        RequestHelper(EmitHelperKind.AddDisposableResource);
        RequestHelper(EmitHelperKind.DisposeResources);
    }

    private static bool ContainsUsing(SyntaxNode node)
    {
        switch (node)
        {
            case VariableStatementSyntax variable:
                return variable.DeclarationList.IsUsing ||
                    variable.DeclarationList.Declarations.Any(static declaration => declaration.Initializer is not null && ContainsUsing(declaration.Initializer));
            case ForOfStatementSyntax forOf:
                return forOf.InitializerDeclaration?.IsUsing == true ||
                    ContainsUsing(forOf.Expression) || ContainsUsing(forOf.Statement);
            case ForInStatementSyntax forIn:
                return ContainsUsing(forIn.Expression) || ContainsUsing(forIn.Statement);
            case ForStatementSyntax forStatement:
                return forStatement.InitializerDeclaration?.IsUsing == true ||
                    ContainsUsing(forStatement.Statement);
            case BlockSyntax block:
                return block.Statements.Any(ContainsUsing);
            case FunctionDeclarationSyntax function:
                return function.Body is not null && ContainsUsing(function.Body);
            case ModuleDeclarationSyntax module:
                return module.Body is not null && ContainsUsing(module.Body);
            case ModuleBlockSyntax moduleBlock:
                return moduleBlock.Statements.Any(ContainsUsing);
            case ClassDeclarationSyntax classDeclaration:
                return classDeclaration.Members.Any(ContainsUsing);
            case ClassExpressionSyntax classExpression:
                return classExpression.Members.Any(ContainsUsing);
            case MethodDeclarationSyntax method:
                return method.Body is not null && ContainsUsing(method.Body);
            case GetAccessorDeclarationSyntax getter:
                return getter.Body is not null && ContainsUsing(getter.Body);
            case SetAccessorDeclarationSyntax setter:
                return setter.Body is not null && ContainsUsing(setter.Body);
            case ConstructorDeclarationSyntax constructor:
                return constructor.Body is not null && ContainsUsing(constructor.Body);
            case ClassStaticBlockDeclarationSyntax staticBlock:
                return ContainsUsing(staticBlock.Body);
            case PropertyDeclarationSyntax property:
                return property.Initializer is not null && ContainsUsing(property.Initializer);
            case IfStatementSyntax ifStatement:
                return ContainsUsing(ifStatement.ThenStatement) || (ifStatement.ElseStatement is not null && ContainsUsing(ifStatement.ElseStatement));
            case WhileStatementSyntax whileStatement:
                return ContainsUsing(whileStatement.Statement);
            case DoStatementSyntax doStatement:
                return ContainsUsing(doStatement.Statement);
            case LabeledStatementSyntax labeled:
                return ContainsUsing(labeled.Statement);
            case WithStatementSyntax withStatement:
                return ContainsUsing(withStatement.Statement);
            case SwitchStatementSyntax switchStatement:
                return switchStatement.Clauses.Any(static clause => clause.Statements.Any(ContainsUsing));
            case TryStatementSyntax tryStatement:
                return ContainsUsing(tryStatement.TryBlock) ||
                    (tryStatement.CatchClause is not null && ContainsUsing(tryStatement.CatchClause.Block)) ||
                    (tryStatement.FinallyBlock is not null && ContainsUsing(tryStatement.FinallyBlock));
            case ArrowFunctionSyntax arrow:
                return ContainsUsing(arrow.Body);
            case FunctionExpressionSyntax functionExpression:
                return ContainsUsing(functionExpression.Declaration);
            case CallExpressionSyntax call:
                return call.Arguments.Any(ContainsUsing) || ContainsUsing(call.Expression);
            case NewExpressionSyntax newExpression:
                return newExpression.Arguments.Any(ContainsUsing) || ContainsUsing(newExpression.Expression);
            case ObjectLiteralExpressionSyntax objectLiteral:
                return objectLiteral.Properties.Any(ContainsUsing);
            case PropertyAssignmentSyntax propertyAssignment:
                return ContainsUsing(propertyAssignment.Initializer);
            case SpreadAssignmentSyntax spreadAssignment:
                return ContainsUsing(spreadAssignment.Expression);
            case ArrayLiteralExpressionSyntax arrayLiteral:
                return arrayLiteral.Elements.Any(ContainsUsing);
            case ParenthesizedExpressionSyntax parenthesized:
                return ContainsUsing(parenthesized.Expression);
            case AsExpressionSyntax asExpression:
                return ContainsUsing(asExpression.Expression);
            case TypeAssertionExpressionSyntax assertion:
                return ContainsUsing(assertion.Expression);
            case NonNullExpressionSyntax nonNull:
                return ContainsUsing(nonNull.Expression);
            default:
                return false;
        }
    }

    private bool StatementsContainUsing(IReadOnlyList<StatementSyntax> statements) =>
        _hasUsingTransform && statements.Any(ContainsUsing);

    private void EmitStatementList(IReadOnlyList<StatementSyntax> statements, bool isTopLevel)
    {
        EmitStatementListFrom(statements, isTopLevel, startIndex: 0, usingScratch: false);
    }

    private void EmitStatementListFrom(IReadOnlyList<StatementSyntax> statements, bool isTopLevel, int startIndex, bool usingScratch)
    {
        var firstUsing = -1;
        if (_hasUsingTransform)
        {
            for (var i = startIndex; i < statements.Count; i++)
            {
                if (statements[i] is VariableStatementSyntax { DeclarationList.IsUsing: true })
                {
                    firstUsing = i;
                    break;
                }
            }
        }

        if (firstUsing < 0)
        {
            for (var i = startIndex; i < statements.Count; i++)
            {
                WriteLeadingLineComments(statements[i]);
                EmitStatement(statements[i]);
                WriteTrailingLineComment(statements[i]);
            }

            return;
        }

        for (var i = startIndex; i < firstUsing; i++)
        {
            WriteLeadingLineComments(statements[i]);
            EmitStatement(statements[i]);
            WriteTrailingLineComment(statements[i]);
        }

        var asyncFlag = statements.Skip(firstUsing).Any(static statement => statement is VariableStatementSyntax { DeclarationList.IsAwaitUsing: true });
        var envName = AllocateNumericName("env");
        var catchName = AllocateNumericName("e");
        var resultName = asyncFlag ? AllocateNumericName("result") : null;

        if (isTopLevel)
        {
            var hoistedNames = new List<string>();
            foreach (var statement in statements.Skip(firstUsing))
            {
                if (statement is VariableStatementSyntax { DeclarationList.IsUsing: true } usingStatement)
                {
                    foreach (var declaration in usingStatement.DeclarationList.Declarations)
                    {
                        if (declaration.Name is IdentifierNameSyntax identifier && !hoistedNames.Contains(identifier.Value))
                        {
                            hoistedNames.Add(identifier.Value);
                        }
                    }
                }
            }

            if (hoistedNames.Count > 0)
            {
                _writer.Write("var ");
                _writer.Write(string.Join(", ", hoistedNames));
                _writer.WriteLine(";");
            }
        }

        _writer.Write("const ");
        _writer.Write(envName);
        _writer.WriteLine(" = { stack: [], error: void 0, hasError: false };");
        _writer.WriteLine("try {");
        _writer.Indent();
        for (var i = firstUsing; i < statements.Count; i++)
        {
            var statement = statements[i];
            if (statement is VariableStatementSyntax { DeclarationList.IsUsing: true } usingStatement)
            {
                EmitUsingDeclarations(usingStatement, envName, isTopLevel, usingScratch);
                continue;
            }

            WriteLeadingLineComments(statement);
            EmitStatement(statement);
            WriteTrailingLineComment(statement);
        }

        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.Write("catch (");
        _writer.Write(catchName);
        _writer.WriteLine(") {");
        _writer.Indent();
        _writer.Write(envName);
        _writer.Write(".error = ");
        _writer.Write(catchName);
        _writer.WriteLine(";");
        _writer.Write(envName);
        _writer.WriteLine(".hasError = true;");
        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.WriteLine("finally {");
        _writer.Indent();
        if (asyncFlag && resultName is not null)
        {
            _writer.Write("const ");
            _writer.Write(resultName);
            _writer.Write(" = ");
            WriteHelperReference(EmitHelperKind.DisposeResources);
            _writer.Write("(");
            _writer.Write(envName);
            _writer.WriteLine(");");
            _writer.Write("if (");
            _writer.Write(resultName);
            _writer.WriteLine(")");
            _writer.Indent();
            _writer.Write("await ");
            _writer.Write(resultName);
            _writer.WriteLine(";");
            _writer.Unindent();
        }
        else
        {
            WriteHelperReference(EmitHelperKind.DisposeResources);
            _writer.Write("(");
            _writer.Write(envName);
            _writer.WriteLine(");");
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }

    private void EmitUsingDeclarations(VariableStatementSyntax usingStatement, string envName, bool isTopLevel, bool usingScratch)
    {
        var asyncText = usingStatement.DeclarationList.IsAwaitUsing ? "true" : "false";
        foreach (var declaration in usingStatement.DeclarationList.Declarations)
        {
            if (declaration.Name is not IdentifierNameSyntax identifier)
            {
                continue;
            }

            if (!isTopLevel)
            {
                _writer.Write("const ");
            }

            _writer.Write(identifier.Value);
            _writer.Write(" = ");
            WriteHelperReference(EmitHelperKind.AddDisposableResource);
            _writer.Write("(");
            _writer.Write(envName);
            _writer.Write(", ");
            if (declaration.Initializer is not null) WriteExpression(declaration.Initializer);
            else _writer.Write("void 0");
            _writer.Write(", ");
            _writer.Write(asyncText);
            _writer.WriteLine(");");
        }
    }

    private void EmitForOfUsing(ForOfStatementSyntax forOfStatement)
    {
        var declarationList = forOfStatement.InitializerDeclaration!;
        var declaration = declarationList.Declarations.FirstOrDefault();
        var localName = declaration?.Name is IdentifierNameSyntax identifier ? identifier.Value : "_value";
        var tempName = AllocateNamedSuffix(localName);
        _writer.Write("for");
        if (forOfStatement.IsAwait) _writer.Write(" await");
        _writer.Write(" (const ");
        _writer.Write(tempName);
        _writer.Write(" of ");
        WriteExpression(forOfStatement.Expression);
        _writer.WriteLine(") {");
        _writer.Indent();

        var envName = AllocateNumericName("env");
        var catchName = AllocateNumericName("e");
        var asyncFlag = declarationList.IsAwaitUsing;
        var resultName = asyncFlag ? AllocateNumericName("result") : null;
        _writer.Write("const ");
        _writer.Write(envName);
        _writer.WriteLine(" = { stack: [], error: void 0, hasError: false };");
        _writer.WriteLine("try {");
        _writer.Indent();
        _writer.Write("const ");
        _writer.Write(localName);
        _writer.Write(" = ");
        WriteHelperReference(EmitHelperKind.AddDisposableResource);
        _writer.Write("(");
        _writer.Write(envName);
        _writer.Write(", ");
        _writer.Write(tempName);
        _writer.Write(", ");
        _writer.Write(asyncFlag ? "true" : "false");
        _writer.WriteLine(");");
        if (forOfStatement.Statement is BlockSyntax bodyBlock)
        {
            foreach (var statement in bodyBlock.Statements)
            {
                WriteLeadingLineComments(statement);
                EmitStatement(statement);
                WriteTrailingLineComment(statement);
            }
        }
        else
        {
            EmitStatement(forOfStatement.Statement);
        }

        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.Write("catch (");
        _writer.Write(catchName);
        _writer.WriteLine(") {");
        _writer.Indent();
        _writer.Write(envName);
        _writer.Write(".error = ");
        _writer.Write(catchName);
        _writer.WriteLine(";");
        _writer.Write(envName);
        _writer.WriteLine(".hasError = true;");
        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.WriteLine("finally {");
        _writer.Indent();
        if (asyncFlag && resultName is not null)
        {
            _writer.Write("const ");
            _writer.Write(resultName);
            _writer.Write(" = ");
            WriteHelperReference(EmitHelperKind.DisposeResources);
            _writer.Write("(");
            _writer.Write(envName);
            _writer.WriteLine(");");
            _writer.Write("if (");
            _writer.Write(resultName);
            _writer.WriteLine(")");
            _writer.Indent();
            _writer.Write("await ");
            _writer.Write(resultName);
            _writer.WriteLine(";");
            _writer.Unindent();
        }
        else
        {
            WriteHelperReference(EmitHelperKind.DisposeResources);
            _writer.Write("(");
            _writer.Write(envName);
            _writer.WriteLine(");");
        }

        _writer.Unindent();
        _writer.WriteLine("}");
        _writer.Unindent();
        _writer.WriteLine("}");
    }

    private string AllocateNumericName(string baseName)
    {
        var suffix = 1;
        while (true)
        {
            var candidate = baseName + "_" + suffix++.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (_reservedIdentifiers.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private string AllocateNamedSuffix(string baseName)
    {
        if (_reservedIdentifiers.Add(baseName))
        {
            return baseName;
        }

        return AllocateNumericName(baseName);
    }
}
