using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed class JavaScriptEmitter
{
    private readonly CodeWriter _writer = new();
    private SourceMapBuilder? _sourceMap;
    private SourceFileSyntax? _sourceFile;
    private int _sourceIndex;

    public string Emit(SourceFileSyntax sourceFile)
    {
        _writer.EnsureCapacity(Math.Max(1024, sourceFile.Source.Length));
        var emittedRuntimeStatement = false;
        foreach (var statement in sourceFile.Statements)
        {
            if (statement is InterfaceDeclarationSyntax or TypeAliasDeclarationSyntax)
            {
                continue;
            }

            if (statement is ImportDeclarationSyntax import && IsTypeOnlyImport(import))
            {
                continue;
            }

            if (statement is ExportDeclarationSyntax export && export.IsTypeOnly)
            {
                continue;
            }

            EmitStatement(statement);
            emittedRuntimeStatement = true;
        }

        if (!emittedRuntimeStatement && sourceFile.IsExternalModule)
        {
            _writer.WriteLine("export {};");
        }

        return _writer.ToString();
    }

    public JavaScriptEmitResult EmitWithSourceMap(
        SourceFileSyntax sourceFile,
        string generatedFileName,
        string sourceFileNameInMap,
        string? sourceContent = null,
        bool includeSourcesContent = false)
    {
        _sourceMap = new SourceMapBuilder();
        _sourceFile = sourceFile;
        _sourceIndex = _sourceMap.AddSource(sourceFileNameInMap, includeSourcesContent ? sourceContent : null);
        var javaScript = Emit(sourceFile);
        var sourceMap = _sourceMap.ToJson(generatedFileName, includeSourcesContent);
        var generatedBaseName = Path.GetFileName(generatedFileName);
        javaScript += $"//# sourceMappingURL={generatedBaseName}.map\n";
        return new JavaScriptEmitResult(javaScript, sourceMap, generatedBaseName + ".map");
    }

    public void EmitStatement(StatementSyntax statement)
    {
        Mark(statement);
        switch (statement)
        {
            case BlockSyntax block:
                EmitBlock(block);
                break;
            case VariableStatementSyntax variable:
                EmitVariableStatement(variable);
                break;
            case FunctionDeclarationSyntax function:
                EmitFunctionDeclaration(function);
                break;
            case ExpressionStatementSyntax expression:
                _writer.Write(string.Empty);
                WriteExpression(expression.Expression);
                _writer.WriteLine(";");
                break;
            case ReturnStatementSyntax returnStatement:
                _writer.Write("return");
                if (returnStatement.Expression is not null)
                {
                    _writer.Write(" ");
                    WriteExpression(returnStatement.Expression);
                }

                _writer.WriteLine(";");
                break;
            case IfStatementSyntax ifStatement:
                _writer.Write("if (");
                WriteExpression(ifStatement.Condition);
                _writer.Write(") ");
                EmitEmbeddedStatement(ifStatement.ThenStatement);
                if (ifStatement.ElseStatement is not null)
                {
                    _writer.Write(" else ");
                    EmitEmbeddedStatement(ifStatement.ElseStatement);
                }

                break;
            case WhileStatementSyntax whileStatement:
                _writer.Write("while (");
                WriteExpression(whileStatement.Condition);
                _writer.Write(") ");
                EmitEmbeddedStatement(whileStatement.Statement);
                break;
            case ForStatementSyntax forStatement:
                EmitForStatement(forStatement);
                break;
            case DoStatementSyntax doStatement:
                _writer.Write("do ");
                EmitEmbeddedStatement(doStatement.Statement);
                _writer.Write(" while (");
                WriteExpression(doStatement.Condition);
                _writer.WriteLine(");");
                break;
            case ThrowStatementSyntax throwStatement:
                _writer.Write("throw ");
                WriteExpression(throwStatement.Expression);
                _writer.WriteLine(";");
                break;
            case BreakStatementSyntax breakStatement:
                _writer.Write("break");
                if (breakStatement.Label is not null)
                {
                    _writer.Write(" ");
                    WriteIdentifier(breakStatement.Label);
                }

                _writer.WriteLine(";");
                break;
            case ContinueStatementSyntax continueStatement:
                _writer.Write("continue");
                if (continueStatement.Label is not null)
                {
                    _writer.Write(" ");
                    WriteIdentifier(continueStatement.Label);
                }

                _writer.WriteLine(";");
                break;
            case EmptyStatementSyntax:
                _writer.WriteLine(";");
                break;
            case ImportDeclarationSyntax import:
                EmitImportDeclaration(import);
                break;
            case ExportDeclarationSyntax export:
                EmitExportDeclaration(export);
                break;
            case InterfaceDeclarationSyntax or TypeAliasDeclarationSyntax:
                break;
            default:
                _writer.WriteLine(statement.Text);
                break;
        }
    }

    private void EmitVariableStatement(VariableStatementSyntax variable)
    {
        EmitExportPrefix(variable.Modifiers);
        _writer.Write(variable.DeclarationList.DeclarationKind.GetText());
        _writer.Write(" ");
        for (var i = 0; i < variable.DeclarationList.Declarations.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            var declaration = variable.DeclarationList.Declarations[i];
            WriteIdentifier(declaration.Name);
            if (declaration.Initializer is not null)
            {
                _writer.Write(" = ");
                WriteExpression(declaration.Initializer);
            }
        }

        _writer.WriteLine(";");
    }

    private void EmitFunctionDeclaration(FunctionDeclarationSyntax function)
    {
        EmitExportPrefix(function.Modifiers);
        if ((function.Modifiers & SyntaxModifiers.Async) != 0)
        {
            _writer.Write("async ");
        }

        _writer.Write("function");
        if (function.IsGenerator)
        {
            _writer.Write('*');
        }

        if (function.Name.Span.Length > 0)
        {
            _writer.Write(' ');
            WriteIdentifier(function.Name);
        }

        _writer.Write('(');
        for (var i = 0; i < function.Parameters.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            EmitParameter(function.Parameters[i]);
        }

        _writer.Write(')');
        if (function.Body is not null)
        {
            _writer.Write(' ');
            EmitBlock(function.Body);
        }
        else
        {
            _writer.WriteLine(";");
        }
    }

    private void EmitBlock(BlockSyntax block)
    {
        _writer.WriteLine("{");
        _writer.Indent();
        foreach (var statement in block.Statements)
        {
            EmitStatement(statement);
        }

        _writer.Unindent();
        _writer.WriteLine("}");
    }

    private void EmitEmbeddedStatement(StatementSyntax statement)
    {
        if (statement is BlockSyntax)
        {
            EmitStatement(statement);
        }
        else
        {
            _writer.WriteLine();
            _writer.Indent();
            EmitStatement(statement);
            _writer.Unindent();
        }
    }

    private void EmitForStatement(ForStatementSyntax statement)
    {
        _writer.Write("for (");
        if (statement.InitializerDeclaration is not null)
        {
            var list = statement.InitializerDeclaration;
            _writer.Write(list.DeclarationKind.GetText());
            _writer.Write(" ");
            EmitVariableDeclarationsInline(list.Declarations);
        }
        else if (statement.InitializerExpression is not null)
        {
            WriteExpression(statement.InitializerExpression);
        }

        _writer.Write("; ");
        if (statement.Condition is not null)
        {
            WriteExpression(statement.Condition);
        }

        _writer.Write("; ");
        if (statement.Incrementor is not null)
        {
            WriteExpression(statement.Incrementor);
        }

        _writer.Write(") ");
        EmitEmbeddedStatement(statement.Statement);
    }

    private void EmitVariableDeclarationsInline(IReadOnlyList<VariableDeclarationSyntax> declarations)
    {
        for (var i = 0; i < declarations.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            WriteIdentifier(declarations[i].Name);
            if (declarations[i].Initializer is not null)
            {
                _writer.Write(" = ");
                WriteExpression(declarations[i].Initializer!);
            }
        }
    }

    private void EmitParameter(ParameterSyntax parameter)
    {
        if (parameter.IsRest)
        {
            _writer.Write("...");
        }

        WriteIdentifier(parameter.Name);
        if (parameter.Initializer is not null)
        {
            _writer.Write(" = ");
            WriteExpression(parameter.Initializer);
        }
    }

    private void WriteExpression(ExpressionSyntax expression)
    {
        Mark(expression);
        switch (expression)
        {
            case IdentifierExpressionSyntax identifier:
                _writer.WriteUtf8(identifier.Source.Slice(identifier.Span));
                break;
            case LiteralExpressionSyntax literal:
                _writer.WriteUtf8(literal.Source.Slice(literal.Span));
                break;
            case ThisExpressionSyntax:
                _writer.Write("this");
                break;
            case SuperExpressionSyntax:
                _writer.Write("super");
                break;
            case ObjectLiteralExpressionSyntax objectLiteral:
                WriteObjectLiteral(objectLiteral);
                break;
            case ArrayLiteralExpressionSyntax arrayLiteral:
                _writer.Write('[');
                for (var i = 0; i < arrayLiteral.Elements.Count; i++)
                {
                    if (i > 0)
                    {
                        _writer.Write(", ");
                    }

                    WriteExpression(arrayLiteral.Elements[i]);
                }

                _writer.Write(']');
                break;
            case ParenthesizedExpressionSyntax parenthesized:
                _writer.Write('(');
                WriteExpression(parenthesized.Expression);
                _writer.Write(')');
                break;
            case PrefixUnaryExpressionSyntax prefix:
                _writer.Write(prefix.OperatorToken.GetText());
                if (prefix.OperatorToken is SyntaxKind.TypeOfKeyword or SyntaxKind.VoidKeyword or SyntaxKind.DeleteKeyword or SyntaxKind.AwaitKeyword)
                {
                    _writer.Write(' ');
                }

                WriteExpression(prefix.Operand);
                break;
            case PostfixUnaryExpressionSyntax postfix:
                WriteExpression(postfix.Operand);
                _writer.Write(postfix.OperatorToken.GetText());
                break;
            case BinaryExpressionSyntax binary:
                WriteExpression(binary.Left);
                _writer.Write(' ');
                _writer.Write(binary.OperatorToken.GetText());
                _writer.Write(' ');
                WriteExpression(binary.Right);
                break;
            case ConditionalExpressionSyntax conditional:
                WriteExpression(conditional.Condition);
                _writer.Write(" ? ");
                WriteExpression(conditional.WhenTrue);
                _writer.Write(" : ");
                WriteExpression(conditional.WhenFalse);
                break;
            case CallExpressionSyntax call:
                WriteExpression(call.Expression);
                _writer.Write('(');
                WriteExpressionList(call.Arguments);
                _writer.Write(')');
                break;
            case PropertyAccessExpressionSyntax access:
                WriteExpression(access.Expression);
                _writer.Write(access.IsOptional ? "?." : ".");
                WriteIdentifier(access.Name);
                break;
            case ElementAccessExpressionSyntax element:
                WriteExpression(element.Expression);
                _writer.Write(element.IsOptional ? "?.[" : "[");
                WriteExpression(element.ArgumentExpression);
                _writer.Write(']');
                break;
            case NewExpressionSyntax newExpression:
                _writer.Write("new ");
                WriteExpression(newExpression.Expression);
                _writer.Write('(');
                WriteExpressionList(newExpression.Arguments);
                _writer.Write(')');
                break;
            case AssignmentExpressionSyntax assignment:
                WriteExpression(assignment.Left);
                _writer.Write(' ');
                _writer.Write(assignment.OperatorToken.GetText());
                _writer.Write(' ');
                WriteExpression(assignment.Right);
                break;
            case ArrowFunctionSyntax arrow:
                if ((arrow.Modifiers & SyntaxModifiers.Async) != 0)
                {
                    _writer.Write("async ");
                }

                _writer.Write('(');
                for (var i = 0; i < arrow.Parameters.Count; i++)
                {
                    if (i > 0)
                    {
                        _writer.Write(", ");
                    }

                    EmitParameter(arrow.Parameters[i]);
                }

                _writer.Write(") => ");
                if (arrow.Body is BlockSyntax body)
                {
                    EmitBlock(body);
                }
                else
                {
                    WriteExpression((ExpressionSyntax)arrow.Body);
                }

                break;
            case AsExpressionSyntax assertion:
                WriteExpression(assertion.Expression);
                break;
            case NonNullExpressionSyntax nonNull:
                WriteExpression(nonNull.Expression);
                break;
            case FunctionExpressionSyntax functionExpression:
                EmitFunctionDeclaration(functionExpression.Declaration);
                break;
            default:
                _writer.Write(expression.Text);
                break;
        }
    }

    private void WriteObjectLiteral(ObjectLiteralExpressionSyntax literal)
    {
        if (literal.Properties.Count == 0)
        {
            _writer.Write("{}");
            return;
        }

        _writer.Write("{ ");
        for (var i = 0; i < literal.Properties.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            switch (literal.Properties[i])
            {
                case PropertyAssignmentSyntax property:
                    WriteIdentifier(property.Name);
                    _writer.Write(": ");
                    WriteExpression(property.Initializer);
                    break;
                case ShorthandPropertyAssignmentSyntax shorthand:
                    WriteIdentifier(shorthand.Name);
                    break;
            }
        }

        _writer.Write(" }");
    }

    private void WriteExpressionList(IReadOnlyList<ExpressionSyntax> expressions)
    {
        for (var i = 0; i < expressions.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            WriteExpression(expressions[i]);
        }
    }

    private void EmitExportPrefix(SyntaxModifiers modifiers)
    {
        if ((modifiers & SyntaxModifiers.Export) != 0)
        {
            _writer.Write("export ");
            if ((modifiers & SyntaxModifiers.Default) != 0)
            {
                _writer.Write("default ");
            }
        }
    }

    private static bool IsTypeOnlyImport(ImportDeclarationSyntax import) =>
        import.IsTypeOnly || import.DefaultImport is null && import.NamespaceImport is null && import.NamedImports.Count > 0 && import.NamedImports.All(static item => item.IsTypeOnly);

    private void EmitImportDeclaration(ImportDeclarationSyntax import)
    {
        _writer.Write("import ");
        var hasClause = false;
        if (import.DefaultImport is not null)
        {
            WriteIdentifier(import.DefaultImport);
            hasClause = true;
        }

        if (import.NamespaceImport is not null)
        {
            if (hasClause)
            {
                _writer.Write(", ");
            }

            _writer.Write("* as ");
            WriteIdentifier(import.NamespaceImport);
            hasClause = true;
        }

        var valueImports = import.NamedImports.Where(static item => !item.IsTypeOnly).ToArray();
        if (valueImports.Length > 0)
        {
            if (hasClause)
            {
                _writer.Write(", ");
            }

            _writer.Write("{ ");
            for (var i = 0; i < valueImports.Length; i++)
            {
                if (i > 0)
                {
                    _writer.Write(", ");
                }

                WriteIdentifier(valueImports[i].ImportedName);
                if (!valueImports[i].LocalName.Source.SpanEquals(valueImports[i].LocalName.Span, valueImports[i].ImportedName.Span))
                {
                    _writer.Write(" as ");
                    WriteIdentifier(valueImports[i].LocalName);
                }
            }

            _writer.Write(" }");
        }

        _writer.Write(" from ");
        _writer.Write(import.ModuleSpecifier);
        _writer.WriteLine(";");
    }

    private void EmitExportDeclaration(ExportDeclarationSyntax export)
    {
        if (export.IsTypeOnly)
        {
            return;
        }

        _writer.Write("export { ");
        for (var i = 0; i < export.NamedExports.Count; i++)
        {
            if (i > 0)
            {
                _writer.Write(", ");
            }

            WriteIdentifier(export.NamedExports[i].LocalName);
            if (!export.NamedExports[i].LocalName.Source.SpanEquals(export.NamedExports[i].ExportedName.Span, export.NamedExports[i].LocalName.Span))
            {
                _writer.Write(" as ");
                WriteIdentifier(export.NamedExports[i].ExportedName);
            }
        }

        _writer.Write(" }");
        if (export.ModuleSpecifier is not null)
        {
            _writer.Write(" from ");
            _writer.Write(export.ModuleSpecifier);
        }

        _writer.WriteLine(";");
    }

    private void WriteIdentifier(SyntaxNode identifier) => _writer.WriteUtf8(identifier.Source.Slice(identifier.Span));

    private void Mark(SyntaxNode node, string? name = null)
    {
        if (_sourceMap is null || _sourceFile is null)
        {
            return;
        }

        var position = _sourceFile.Source.GetLinePosition(node.Span.Start);
        _sourceMap.AddMapping(
            _writer.CurrentLine,
            _writer.NextWriteColumn,
            _sourceIndex,
            position.Line,
            position.Character,
            name);
    }
}

public sealed record JavaScriptEmitResult(string JavaScript, string SourceMap, string SourceMapFileName);
