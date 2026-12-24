using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private bool _needsAwaiterHelper;
    private int _asyncArgumentsIndex;
    private string? _asyncArgumentsCaptureName;
    private int _asyncAwaitDownlevelDepth;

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

    private bool ShouldDownlevelAsyncFunctions => _options.TargetVersion < 2017;

    private bool ShouldDownlevelAwaitExpression() =>
        _options.TargetVersion < 2017 &&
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

    private void EmitAwaiterHelperIfNeeded()
    {
        if (!_needsAwaiterHelper || _options.NoEmitHelpers || _usesExternalHelpers)
        {
            return;
        }

        _writer.WriteLine(AwaiterHelperText);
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

        WriteParameterListPreservingDecorators(function.Parameters);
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
}
