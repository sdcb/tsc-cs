using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Syntax;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private int _legacyFunctionBodyDepth;

    private void PrepareLegacyTransforms(SourceFileSyntax sourceFile)
    {
        _legacyFunctionBodyDepth = 0;
        var scan = new LegacyTransformScan();
        scan.VisitStatements(sourceFile.Statements);

        if (ShouldDownlevelAsyncFunctions && scan.NeedsAwaiter)
        {
            _needsAwaiterHelper = true;
        }

        if (_isCommonJs && scan.NeedsDynamicImport)
        {
            RequestImportStarHelpers();
        }
    }

    private static bool IsAsyncModifier(SyntaxModifiers modifiers) =>
        (modifiers & SyntaxModifiers.Async) != 0;

    private bool ShouldDownlevelAsyncArrow(ArrowFunctionSyntax arrow) =>
        ShouldDownlevelAsyncFunctions && IsAsyncModifier(arrow.Modifiers);

    private bool ShouldDownlevelAsyncFunction(FunctionDeclarationSyntax function) =>
        ShouldDownlevelAsyncFunctions &&
        IsAsyncModifier(function.Modifiers) &&
        function.Body is not null &&
        !function.IsGenerator;

    private bool ShouldDownlevelAsyncMethod(MethodDeclarationSyntax method) =>
        ShouldDownlevelAsyncFunctions &&
        IsAsyncModifier(method.Modifiers) &&
        method.Body is not null &&
        !method.IsGenerator;

    private bool TryWriteDownleveledDynamicImport(CallExpressionSyntax call)
    {
        if (!_isCommonJs || !IsDynamicImportCall(call))
        {
            return false;
        }

        var argument = call.Arguments[0];
        if (argument is LiteralExpressionSyntax
            {
                Kind: SyntaxKind.StringLiteralExpression or SyntaxKind.NoSubstitutionTemplateLiteral,
            })
        {
            _writer.Write("Promise.resolve().then(() => ");
            WriteHelperReference(EmitHelperKind.ImportStar);
            _writer.Write("(require(");
            WriteDynamicImportArgument(argument, rewriteRelativeImportLiteral: true);
            _writer.Write(")))");
            return true;
        }

        _writer.Write("Promise.resolve(`${");
        WriteExpression(argument);
        _writer.Write("}`).then(s => ");
        WriteHelperReference(EmitHelperKind.ImportStar);
        _writer.Write("(require(s)))");
        return true;
    }

    private static bool IsDynamicImportCall(CallExpressionSyntax call) =>
        !call.IsOptional &&
        call.Arguments.Count > 0 &&
        call.Expression is IdentifierExpressionSyntax { Value: "import" };

    private void WriteDownleveledAsyncArrow(ArrowFunctionSyntax arrow)
    {
        WriteParameterListPreservingDecorators(arrow.Parameters, arrow);
        _writer.Write(' ');
        WriteArrowToken(arrow);
        _writer.Write(' ');

        if (_objectRestTransformActive && arrow.Body is ExpressionSyntax asyncArrowExpression)
        {
            PrepareObjectRestAssignmentsForArrow(arrow, asyncArrowExpression);
        }

        PushCjsShadowScope(arrow.Parameters);
        try
        {
            var argumentsCapture = ContainsDirectArguments(arrow.Body)
                ? AllocateAsyncArgumentsName()
                : null;
            var thisArg = argumentsCapture is null &&
                          _legacyFunctionBodyDepth > 0 &&
                          ContainsDirectThis(arrow.Body)
                ? "this"
                : "void 0";

            if (argumentsCapture is null)
            {
                if (arrow.Body is BlockSyntax block)
                {
                    WriteAsyncAwaiterBlockCall(thisArg, block, argumentsCapture, writeReturn: false);
                }
                else
                {
                    WriteAsyncAwaiterArrowExpression(thisArg, arrow, (ExpressionSyntax)arrow.Body, argumentsCapture);
                }

                return;
            }

            _writer.WriteLine("{");
            _writer.Indent();
            _writer.Write("var ");
            _writer.Write(argumentsCapture);
            _writer.WriteLine(" = arguments;");
            if (arrow.Body is BlockSyntax capturedBlock)
            {
                WriteAsyncAwaiterBlockCall("void 0", capturedBlock, argumentsCapture, writeReturn: true);
            }
            else
            {
                _writer.Write("return ");
                WriteAsyncAwaiterArrowExpression("void 0", arrow, (ExpressionSyntax)arrow.Body, argumentsCapture);
                _writer.WriteLine(";");
            }

            _writer.Unindent();
            _writer.Write('}');
        }
        finally
        {
            PopCjsShadowScope();
        }
    }

    private void WriteDownleveledAsyncFunctionExpression(FunctionDeclarationSyntax function)
    {
        _writer.Write("function");
        if (function.Name.Span.Length > 0)
        {
            _writer.Write(' ');
            WriteIdentifier(function.Name);
        }
        else
        {
            _writer.Write(' ');
        }

        WriteParameterListPreservingDecorators(function.Parameters, function);
        _writer.WriteLine(" {");
        _writer.Indent();
        PushCjsShadowScope(function.Parameters);
        _legacyFunctionBodyDepth++;
        try
        {
            var argumentsCapture = ContainsDirectArguments(function.Body!)
                ? AllocateAsyncArgumentsName()
                : null;
            if (argumentsCapture is not null)
            {
                _writer.Write("var ");
                _writer.Write(argumentsCapture);
                _writer.WriteLine(" = arguments;");
            }

            WriteAsyncAwaiterBlockCall("this", function.Body!, argumentsCapture, writeReturn: true);
        }
        finally
        {
            _legacyFunctionBodyDepth--;
            PopCjsShadowScope();
        }

        _writer.Unindent();
        _writer.Write('}');
    }

    private void WriteDownleveledMethodBody(IReadOnlyList<ParameterSyntax> parameters, BlockSyntax body)
    {
        WriteParameterListPreservingDecorators(parameters);
        _writer.WriteLine(" {");
        _writer.Indent();
        PushCjsShadowScope(parameters);
        try
        {
            var argumentsCapture = ContainsDirectArguments(body)
                ? AllocateAsyncArgumentsName()
                : null;
            if (argumentsCapture is not null)
            {
                _writer.Write("var ");
                _writer.Write(argumentsCapture);
                _writer.WriteLine(" = arguments;");
            }

            WriteAsyncAwaiterBlockCall("this", body, argumentsCapture, writeReturn: true);
        }
        finally
        {
            PopCjsShadowScope();
        }

        _writer.Unindent();
        WriteCloseBraceToken(body);
    }

    private void WriteAsyncAwaiterCall(string thisArg, BlockSyntax body, string? argumentsCapture)
    {
        WriteAsyncAwaiterBlockCall(thisArg, body, argumentsCapture, writeReturn: true);
    }

    private void WriteAsyncAwaiterBlockCall(
        string thisArg,
        BlockSyntax body,
        string? argumentsCapture,
        bool writeReturn)
    {
        if (writeReturn)
        {
            _writer.Write("return ");
        }

        WriteHelperReference(EmitHelperKind.Awaiter);
        _writer.Write("(");
        _writer.Write(thisArg);
        _writer.Write(", void 0, void 0, function* () ");
        var previousCapture = _asyncArgumentsCaptureName;
        _asyncArgumentsCaptureName = argumentsCapture;
        _asyncAwaitDownlevelDepth++;
        try
        {
            EmitFunctionBody(body, allowCompact: true);
        }
        finally
        {
            _asyncAwaitDownlevelDepth--;
            _asyncArgumentsCaptureName = previousCapture;
        }

        _writer.Write(')');
        if (writeReturn)
        {
            _writer.WriteLine(";");
        }
    }

    private void WriteAsyncAwaiterExpression(string thisArg, ExpressionSyntax body, string? argumentsCapture)
    {
        WriteHelperReference(EmitHelperKind.Awaiter);
        _writer.Write("(");
        _writer.Write(thisArg);
        _writer.Write(", void 0, void 0, function* () { return ");
        var previousCapture = _asyncArgumentsCaptureName;
        _asyncArgumentsCaptureName = argumentsCapture;
        _asyncAwaitDownlevelDepth++;
        try
        {
            WriteExpression(body);
        }
        finally
        {
            _asyncAwaitDownlevelDepth--;
            _asyncArgumentsCaptureName = previousCapture;
        }

        _writer.Write("; })");
    }

    private void WriteAsyncAwaiterArrowExpression(
        string thisArg,
        ArrowFunctionSyntax arrow,
        ExpressionSyntax body,
        string? argumentsCapture)
    {
        ObjectRestParameterPlan? objectRestPlan = null;
        var hasObjectRestPrologues = _objectRestTransformActive &&
            _objectRestParameterPlansByArrow.TryGetValue(arrow, out objectRestPlan) &&
            objectRestPlan.Actions.Count > 0;
        var objectRestHoistedTemps = _objectRestTransformActive &&
            _objectRestHoistedTempsByArrow.TryGetValue(arrow, out var hoisted) &&
            hoisted.Count > 0
                ? hoisted
                : null;
        var hasLegacy2020Temps = HasScopeLegacyTemps(arrow);
        if (!hasObjectRestPrologues && objectRestHoistedTemps is null && !hasLegacy2020Temps)
        {
            WriteAsyncAwaiterExpression(thisArg, body, argumentsCapture);
            return;
        }

        var bodyStartLine = body.Source.GetLinePosition(body.Span.Start).Line;
        var bodyEndOffset = body.Span.Length > 0 ? body.Span.End - 1 : body.Span.Start;
        var bodyEndLine = body.Source.GetLinePosition(Math.Max(0, bodyEndOffset)).Line;
        var arrowTokenPosition = FindArrowTokenPosition(arrow);
        var hasLeadingComments = arrowTokenPosition >= 0 &&
                                 FindCommentsBetween(arrow, arrowTokenPosition + 2, body.Span.Start).Count > 0;
        if (hasLegacy2020Temps &&
            !hasObjectRestPrologues &&
            objectRestHoistedTemps is null &&
            bodyStartLine == bodyEndLine &&
            !hasLeadingComments)
        {
            WriteHelperReference(EmitHelperKind.Awaiter);
            _writer.Write('(');
            _writer.Write(thisArg);
            _writer.Write(", void 0, void 0, function* () { ");
            var previousCaptureCompact = _asyncArgumentsCaptureName;
            _asyncArgumentsCaptureName = argumentsCapture;
            _asyncAwaitDownlevelDepth++;
            try
            {
                EmitScopeTempDeclarations(arrow, singleLine: true);
                EmitHoistedParameterPrologues(arrow, singleLine: true);
                _writer.Write("return ");
                WriteExpression(body);
                _writer.Write("; })");
            }
            finally
            {
                _asyncAwaitDownlevelDepth--;
                _asyncArgumentsCaptureName = previousCaptureCompact;
            }

            return;
        }

        WriteHelperReference(EmitHelperKind.Awaiter);
        _writer.Write('(');
        _writer.Write(thisArg);
        _writer.WriteLine(", void 0, void 0, function* () {");
        _writer.Indent();
        ObjectRestTempScope? arrowScope = null;
        if (_objectRestTransformActive)
        {
            _objectRestScopesByArrow.TryGetValue(arrow, out var mappedScope);
            arrowScope = PushObjectRestScope(mappedScope);
        }

        var previousCapture = _asyncArgumentsCaptureName;
        _asyncArgumentsCaptureName = argumentsCapture;
        _asyncAwaitDownlevelDepth++;
        try
        {
            EmitScopeTempDeclarations(arrow);
            if (objectRestHoistedTemps is not null)
            {
                EmitObjectRestHoistedTempDeclaration(objectRestHoistedTemps);
            }

            EmitHoistedParameterPrologues(arrow);
            if (hasObjectRestPrologues)
            {
                EmitObjectRestParameterPrologues(objectRestPlan);
            }

            _writer.Write("return ");
            WriteExpression(body);
            _writer.WriteLine(";");
        }
        finally
        {
            _asyncAwaitDownlevelDepth--;
            _asyncArgumentsCaptureName = previousCapture;
            PopObjectRestScope(arrowScope);
        }

        _writer.Unindent();
        _writer.Write("})");
    }

    private void WriteArrowToken(ArrowFunctionSyntax arrow)
    {
        var arrowPos = FindArrowTokenPosition(arrow);
        if (arrowPos >= 0)
        {
            MapSourcePosition(arrowPos);
            _writer.Write("=>");
            MapSourcePosition(arrowPos + 2);
        }
        else
        {
            _writer.Write("=>");
        }
    }

    private static int FindArrowTokenPosition(ArrowFunctionSyntax arrow)
    {
        var arrowStart = arrow.ReturnType is not null
            ? SourceMapRanges.GetEnd(arrow.ReturnType)
            : arrow.Parameters.Count > 0
                ? SourceMapRanges.GetEnd(arrow.Parameters[^1])
                : arrow.Span.Start;
        return SourceMapRanges.FindToken(
            arrow.Source,
            arrowStart,
            arrow.Body.Span.Start,
            "=>");
    }

    private static IReadOnlyList<string> FindCommentsBetween(SyntaxNode sourceNode, int start, int end)
    {
        var bytes = sourceNode.Source.Bytes;
        var position = Math.Clamp(start, 0, Math.Clamp(end, 0, bytes.Length));
        var limit = Math.Clamp(end, 0, bytes.Length);
        var comments = new List<string>();
        while (position < limit)
        {
            while (position < limit && bytes[position] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or (byte)'\v')
            {
                position++;
            }

            if (position + 1 >= limit || bytes[position] != (byte)'/')
            {
                break;
            }

            var commentStart = position;
            if (bytes[position + 1] == (byte)'/')
            {
                position += 2;
                while (position < limit && bytes[position] is not (byte)'\r' and not (byte)'\n')
                {
                    position++;
                }

                comments.Add(sourceNode.Source.ToString(commentStart, position - commentStart));
                continue;
            }

            if (bytes[position + 1] == (byte)'*')
            {
                position += 2;
                while (position + 1 < limit && !(bytes[position] == (byte)'*' && bytes[position + 1] == (byte)'/'))
                {
                    position++;
                }

                position = Math.Min(limit, position + 2);
                comments.Add(sourceNode.Source.ToString(commentStart, position - commentStart));
                continue;
            }

            break;
        }

        return comments;
    }

    private static bool IsObjectLiteralAfterAssertions(ExpressionSyntax expression) => expression switch
    {
        ParenthesizedExpressionSyntax parenthesized => IsObjectLiteralAfterAssertions(parenthesized.Expression),
        AsExpressionSyntax assertion => IsObjectLiteralAfterAssertions(assertion.Expression),
        TypeAssertionExpressionSyntax assertion => IsObjectLiteralAfterAssertions(assertion.Expression),
        NonNullExpressionSyntax nonNull => IsObjectLiteralAfterAssertions(nonNull.Expression),
        ObjectLiteralExpressionSyntax => true,
        _ => false,
    };

    private void WriteArrowExpressionBody(ExpressionSyntax expression)
    {
        if (expression is ParenthesizedExpressionSyntax
            {
                Expression: AsExpressionSyntax or TypeAssertionExpressionSyntax or NonNullExpressionSyntax,
            } parenthesized &&
            IsObjectLiteralAfterAssertions(parenthesized.Expression))
        {
            _writer.Write('(');
            WriteExpression(parenthesized.Expression);
            _writer.Write(')');
            return;
        }

        WriteExpression(expression, parenthesizePrivateUpdateResult: false);
    }

    private sealed class LegacyTransformScan
    {
        public bool NeedsAwaiter { get; private set; }

        public bool NeedsDynamicImport { get; private set; }

        public void VisitStatements(IReadOnlyList<StatementSyntax> statements)
        {
            foreach (var statement in statements)
            {
                VisitStatement(statement);
            }
        }

        private void VisitStatement(StatementSyntax statement)
        {
            switch (statement)
            {
                case BlockSyntax block:
                    VisitStatements(block.Statements);
                    break;
                case VariableStatementSyntax variable:
                    VisitDeclarationList(variable.DeclarationList);
                    break;
                case ExpressionStatementSyntax expression:
                    VisitExpression(expression.Expression);
                    break;
                case ReturnStatementSyntax { Expression: not null } returnStatement:
                    VisitExpression(returnStatement.Expression);
                    break;
                case IfStatementSyntax ifStatement:
                    VisitExpression(ifStatement.Condition);
                    VisitStatement(ifStatement.ThenStatement);
                    if (ifStatement.ElseStatement is not null)
                    {
                        VisitStatement(ifStatement.ElseStatement);
                    }

                    break;
                case WhileStatementSyntax whileStatement:
                    VisitExpression(whileStatement.Condition);
                    VisitStatement(whileStatement.Statement);
                    break;
                case DoStatementSyntax doStatement:
                    VisitStatement(doStatement.Statement);
                    VisitExpression(doStatement.Condition);
                    break;
                case ForStatementSyntax forStatement:
                    if (forStatement.InitializerDeclaration is not null)
                    {
                        VisitDeclarationList(forStatement.InitializerDeclaration);
                    }

                    if (forStatement.InitializerExpression is not null)
                    {
                        VisitExpression(forStatement.InitializerExpression);
                    }

                    if (forStatement.Condition is not null)
                    {
                        VisitExpression(forStatement.Condition);
                    }

                    if (forStatement.Incrementor is not null)
                    {
                        VisitExpression(forStatement.Incrementor);
                    }

                    VisitStatement(forStatement.Statement);
                    break;
                case ForInStatementSyntax forIn:
                    if (forIn.InitializerDeclaration is not null)
                    {
                        VisitDeclarationList(forIn.InitializerDeclaration);
                    }

                    if (forIn.InitializerExpression is not null)
                    {
                        VisitExpression(forIn.InitializerExpression);
                    }

                    VisitExpression(forIn.Expression);
                    VisitStatement(forIn.Statement);
                    break;
                case ForOfStatementSyntax forOf:
                    if (forOf.InitializerDeclaration is not null)
                    {
                        VisitDeclarationList(forOf.InitializerDeclaration);
                    }

                    if (forOf.InitializerExpression is not null)
                    {
                        VisitExpression(forOf.InitializerExpression);
                    }

                    VisitExpression(forOf.Expression);
                    VisitStatement(forOf.Statement);
                    break;
                case ThrowStatementSyntax throwStatement:
                    VisitExpression(throwStatement.Expression);
                    break;
                case LabeledStatementSyntax labeled:
                    VisitStatement(labeled.Statement);
                    break;
                case WithStatementSyntax withStatement:
                    VisitExpression(withStatement.Expression);
                    VisitStatement(withStatement.Statement);
                    break;
                case SwitchStatementSyntax switchStatement:
                    VisitExpression(switchStatement.Expression);
                    foreach (var clause in switchStatement.CaseBlock.Clauses)
                    {
                        if (clause is CaseClauseSyntax caseClause)
                        {
                            VisitExpression(caseClause.Expression);
                        }

                        VisitStatements(clause.Statements);
                    }

                    break;
                case TryStatementSyntax tryStatement:
                    VisitStatement(tryStatement.TryBlock);
                    if (tryStatement.CatchClause is not null)
                    {
                        VisitStatement(tryStatement.CatchClause.Block);
                    }

                    if (tryStatement.FinallyBlock is not null)
                    {
                        VisitStatement(tryStatement.FinallyBlock);
                    }

                    break;
                case FunctionDeclarationSyntax function:
                    VisitFunction(function);
                    break;
                case ClassDeclarationSyntax classDeclaration:
                    VisitClass(classDeclaration.HeritageClauses, classDeclaration.Members);
                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    foreach (var member in enumDeclaration.Members)
                    {
                        VisitName(member.Name);
                        if (member.Initializer is not null)
                        {
                            VisitExpression(member.Initializer);
                        }
                    }

                    break;
                case ModuleDeclarationSyntax { Body: ModuleBlockSyntax moduleBlock }:
                    VisitStatements(moduleBlock.Statements);
                    break;
                case ModuleDeclarationSyntax { Body: ModuleDeclarationSyntax nested }:
                    VisitStatement(nested);
                    break;
                case ExportAssignmentSyntax exportAssignment:
                    VisitExpression(exportAssignment.Expression);
                    break;
                case ExportDeclarationSyntax { ModuleSpecifier: not null } exportDeclaration:
                    VisitImportAttributes(exportDeclaration.ImportAttributes);
                    break;
                case ImportDeclarationSyntax importDeclaration:
                    VisitImportAttributes(importDeclaration.ImportAttributes);
                    break;
                case ImportEqualsDeclarationSyntax { ModuleReference: ExternalModuleReferenceSyntax externalModuleReference }:
                    VisitExpression(externalModuleReference.Expression);
                    break;
            }
        }

        private void VisitDeclarationList(VariableDeclarationListSyntax list)
        {
            foreach (var declaration in list.Declarations)
            {
                VisitName(declaration.Name);
                if (declaration.Initializer is not null)
                {
                    VisitExpression(declaration.Initializer);
                }
            }
        }

        private void VisitParameters(IReadOnlyList<ParameterSyntax> parameters)
        {
            foreach (var parameter in parameters)
            {
                VisitName(parameter.Name);
                if (parameter.Initializer is not null)
                {
                    VisitExpression(parameter.Initializer);
                }
            }
        }

        private void VisitFunction(FunctionDeclarationSyntax function)
        {
            if (IsAsyncModifier(function.Modifiers) && function.Body is not null && !function.IsGenerator)
            {
                NeedsAwaiter = true;
            }

            VisitParameters(function.Parameters);
            if (function.Body is not null)
            {
                VisitStatement(function.Body);
            }
        }

        private void VisitClass(
            IReadOnlyList<HeritageClauseSyntax> heritageClauses,
            IReadOnlyList<ClassElementSyntax> members)
        {
            foreach (var clause in heritageClauses)
            {
                foreach (var type in clause.Types)
                {
                    VisitExpression(type.Expression);
                }
            }

            foreach (var member in members)
            {
                switch (member)
                {
                    case PropertyDeclarationSyntax property:
                        VisitName(property.Name);
                        if (property.Initializer is not null)
                        {
                            VisitExpression(property.Initializer);
                        }

                        break;
                    case ConstructorDeclarationSyntax constructor:
                        VisitParameters(constructor.Parameters);
                        if (constructor.Body is not null)
                        {
                            VisitStatement(constructor.Body);
                        }

                        break;
                    case MethodDeclarationSyntax method:
                        VisitMethod(method);
                        break;
                    case GetAccessorDeclarationSyntax getter:
                        VisitName(getter.Name);
                        VisitParameters(getter.Parameters);
                        if (getter.Body is not null)
                        {
                            VisitStatement(getter.Body);
                        }

                        break;
                    case SetAccessorDeclarationSyntax setter:
                        VisitName(setter.Name);
                        VisitParameters(setter.Parameters);
                        if (setter.Body is not null)
                        {
                            VisitStatement(setter.Body);
                        }

                        break;
                    case ClassStaticBlockDeclarationSyntax staticBlock:
                        VisitStatement(staticBlock.Body);
                        break;
                }
            }
        }

        private void VisitMethod(MethodDeclarationSyntax method)
        {
            if (IsAsyncModifier(method.Modifiers) && method.Body is not null && !method.IsGenerator)
            {
                NeedsAwaiter = true;
            }

            VisitName(method.Name);
            VisitParameters(method.Parameters);
            if (method.Body is not null)
            {
                VisitStatement(method.Body);
            }
        }

        private void VisitName(NameSyntax name)
        {
            switch (name)
            {
                case ComputedPropertyNameSyntax computed:
                    VisitExpression(computed.Expression);
                    break;
                case ObjectBindingPatternSyntax objectPattern:
                    foreach (var element in objectPattern.Elements)
                    {
                        if (element.PropertyName is not null)
                        {
                            VisitName(element.PropertyName);
                        }

                        VisitName(element.Name);
                        if (element.Initializer is not null)
                        {
                            VisitExpression(element.Initializer);
                        }
                    }

                    break;
                case ArrayBindingPatternSyntax arrayPattern:
                    foreach (var element in arrayPattern.Elements)
                    {
                        if (element.PropertyName is not null)
                        {
                            VisitName(element.PropertyName);
                        }

                        VisitName(element.Name);
                        if (element.Initializer is not null)
                        {
                            VisitExpression(element.Initializer);
                        }
                    }

                    break;
            }
        }

        private void VisitImportAttributes(ImportAttributesSyntax? attributes)
        {
            if (attributes is null)
            {
                return;
            }

            foreach (var attribute in attributes.Attributes)
            {
                VisitExpression(attribute.Value);
            }
        }

        private void VisitExpression(ExpressionSyntax expression)
        {
            switch (expression)
            {
                case IdentifierExpressionSyntax or ThisExpressionSyntax or SuperExpressionSyntax or
                    LiteralExpressionSyntax or RegularExpressionLiteralSyntax or OmittedExpressionSyntax or JsxTextSyntax:
                    break;
                case PropertyAccessExpressionSyntax access:
                    VisitExpression(access.Expression);
                    break;
                case ElementAccessExpressionSyntax element:
                    VisitExpression(element.Expression);
                    VisitExpression(element.ArgumentExpression);
                    break;
                case CallExpressionSyntax call:
                    if (IsDynamicImportCall(call))
                    {
                        NeedsDynamicImport = true;
                    }

                    VisitExpression(call.Expression);
                    foreach (var argument in call.Arguments)
                    {
                        VisitExpression(argument);
                    }

                    break;
                case NewExpressionSyntax newExpression:
                    VisitExpression(newExpression.Expression);
                    foreach (var argument in newExpression.Arguments)
                    {
                        VisitExpression(argument);
                    }

                    break;
                case ArrayLiteralExpressionSyntax array:
                    foreach (var element in array.Elements)
                    {
                        VisitExpression(element);
                    }

                    break;
                case ObjectLiteralExpressionSyntax objectLiteral:
                    foreach (var property in objectLiteral.Properties)
                    {
                        switch (property)
                        {
                            case PropertyAssignmentSyntax assignment:
                                VisitName(assignment.Name);
                                VisitExpression(assignment.Initializer);
                                break;
                            case ShorthandPropertyAssignmentSyntax { Initializer: not null } shorthand:
                                VisitExpression(shorthand.Initializer);
                                break;
                            case SpreadAssignmentSyntax spread:
                                VisitExpression(spread.Expression);
                                break;
                            case MethodDeclarationSyntax method:
                                VisitMethod(method);
                                break;
                            case GetAccessorDeclarationSyntax getter:
                                VisitName(getter.Name);
                                VisitParameters(getter.Parameters);
                                if (getter.Body is not null)
                                {
                                    VisitStatement(getter.Body);
                                }

                                break;
                            case SetAccessorDeclarationSyntax setter:
                                VisitName(setter.Name);
                                VisitParameters(setter.Parameters);
                                if (setter.Body is not null)
                                {
                                    VisitStatement(setter.Body);
                                }

                                break;
                        }
                    }

                    break;
                case ParenthesizedExpressionSyntax parenthesized:
                    VisitExpression(parenthesized.Expression);
                    break;
                case PrefixUnaryExpressionSyntax prefix:
                    VisitExpression(prefix.Operand);
                    break;
                case PostfixUnaryExpressionSyntax postfix:
                    VisitExpression(postfix.Operand);
                    break;
                case BinaryExpressionSyntax binary:
                    VisitExpression(binary.Left);
                    VisitExpression(binary.Right);
                    break;
                case AssignmentExpressionSyntax assignment:
                    VisitExpression(assignment.Left);
                    VisitExpression(assignment.Right);
                    break;
                case ConditionalExpressionSyntax conditional:
                    VisitExpression(conditional.Condition);
                    VisitExpression(conditional.WhenTrue);
                    VisitExpression(conditional.WhenFalse);
                    break;
                case SpreadElementSyntax spread:
                    VisitExpression(spread.Expression);
                    break;
                case TemplateExpressionSyntax template:
                    foreach (var span in template.Spans)
                    {
                        VisitExpression(span.Expression);
                    }

                    break;
                case TaggedTemplateExpressionSyntax tagged:
                    VisitExpression(tagged.Tag);
                    VisitExpression(tagged.Template);
                    break;
                case ArrowFunctionSyntax arrow:
                    if (IsAsyncModifier(arrow.Modifiers))
                    {
                        NeedsAwaiter = true;
                    }

                    VisitParameters(arrow.Parameters);
                    if (arrow.Body is ExpressionSyntax arrowExpression)
                    {
                        VisitExpression(arrowExpression);
                    }
                    else if (arrow.Body is BlockSyntax arrowBlock)
                    {
                        VisitStatement(arrowBlock);
                    }

                    break;
                case FunctionExpressionSyntax function:
                    VisitFunction(function.Declaration);
                    break;
                case ClassExpressionSyntax classExpression:
                    VisitClass(classExpression.HeritageClauses, classExpression.Members);
                    break;
                case AsExpressionSyntax asExpression:
                    VisitExpression(asExpression.Expression);
                    break;
                case TypeAssertionExpressionSyntax assertion:
                    VisitExpression(assertion.Expression);
                    break;
                case NonNullExpressionSyntax nonNull:
                    VisitExpression(nonNull.Expression);
                    break;
                case InstantiationExpressionSyntax instantiation:
                    VisitExpression(instantiation.Expression);
                    break;
                case YieldExpressionSyntax { Expression: not null } yield:
                    VisitExpression(yield.Expression);
                    break;
                case JsxElementSyntax element:
                    VisitExpression(element.OpeningElement);
                    foreach (var child in element.Children)
                    {
                        VisitExpression(child);
                    }

                    VisitExpression(element.ClosingElement);
                    break;
                case JsxSelfClosingElementSyntax selfClosing:
                    VisitExpression(selfClosing.TagName);
                    VisitExpression(selfClosing.Attributes);
                    break;
                case JsxOpeningElementSyntax opening:
                    VisitExpression(opening.TagName);
                    VisitExpression(opening.Attributes);
                    break;
                case JsxClosingElementSyntax closing:
                    VisitExpression(closing.TagName);
                    break;
                case JsxAttributesSyntax attributes:
                    foreach (var property in attributes.Attributes)
                    {
                        switch (property)
                        {
                            case JsxAttributeSyntax { Initializer: not null } attribute:
                                VisitExpression(attribute.Initializer);
                                break;
                            case JsxSpreadAttributeSyntax spread:
                                VisitExpression(spread.Expression);
                                break;
                        }
                    }

                    break;
                case JsxFragmentSyntax fragment:
                    foreach (var child in fragment.Children)
                    {
                        VisitExpression(child);
                    }

                    break;
                case JsxExpressionSyntax { Expression: not null } jsxExpression:
                    VisitExpression(jsxExpression.Expression);
                    break;
            }
        }
    }
}
