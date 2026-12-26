using System.Globalization;
using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

internal sealed partial class ModuleBinder
{
    // Provenance: pinned typescript-go 89d5d5b2849a0db0957065889ca58536fa6d2e4a
    // internal/binder/binder.go checkStrictModeEvalOrArguments,
    // getStrictModeEvalOrArgumentsMessage, isEvalOrArgumentsIdentifier,
    // checkStrictModeFunctionName, bindParameter,
    // bindVariableDeclarationOrBindingElement, checkStrictModeBinaryExpression,
    // checkStrictModeCatchClause, checkStrictModePostfixUnaryExpression,
    // checkStrictModePrefixUnaryExpression, and
    // isUseStrictPrologueDirective/FindUseStrictPrologue. The pinned TypeScript
    // submodule (5848bc5157b22ff7f4e3369f4645a514a433b15f) binder.ts supplies the
    // enclosing inStrictMode/updateStrictModeStatementList propagation model used
    // to scope these checks to strict source files, functions, and classes.
    private readonly record struct StrictModeBindingContext(bool Strict, bool Ambient, bool InClass);

    private enum StrictModeWorkKind : byte
    {
        Statement,
        Expression,
        Type,
        TypeElement,
        ClassElement,
        ObjectLiteralElement,
        Parameter,
        BindingElement,
        VariableDeclaration,
        VariableDeclarationList,
        TypeParameter,
    }

    private readonly struct StrictModeWorkItem(
        SyntaxNode node,
        StrictModeBindingContext context,
        StrictModeWorkKind kind)
    {
        public SyntaxNode Node { get; } = node;
        public StrictModeBindingContext Context { get; } = context;
        public StrictModeWorkKind Kind { get; } = kind;
    }

    internal void ValidateStrictModeBindingGrammar()
    {
        if (_module.IsJsonFile)
        {
            return;
        }

        var statements = _module.Syntax.Statements;
        var strict = _module.Syntax.IsExternalModule || HasUseStrictPrologue(statements);
        var initialContext = new StrictModeBindingContext(strict, _module.IsAmbientContext, InClass: false);
        var stack = new Stack<StrictModeWorkItem>();
        PushStatements(stack, statements, initialContext);
        while (stack.Count > 0)
        {
            var item = stack.Pop();
            switch (item.Kind)
            {
                case StrictModeWorkKind.Statement:
                    ProcessStrictModeStatement((StatementSyntax)item.Node, item.Context, stack);
                    break;
                case StrictModeWorkKind.Expression:
                    ProcessStrictModeExpression((ExpressionSyntax)item.Node, item.Context, stack);
                    break;
                case StrictModeWorkKind.Type:
                    ProcessStrictModeType((TypeSyntax)item.Node, item.Context, stack);
                    break;
                case StrictModeWorkKind.TypeElement:
                    ProcessStrictModeTypeElement((TypeElementSyntax)item.Node, item.Context, stack);
                    break;
                case StrictModeWorkKind.ClassElement:
                    ProcessStrictModeClassElement((ClassElementSyntax)item.Node, item.Context, stack);
                    break;
                case StrictModeWorkKind.ObjectLiteralElement:
                    ProcessStrictModeObjectLiteralElement((ObjectLiteralElementSyntax)item.Node, item.Context, stack);
                    break;
                case StrictModeWorkKind.Parameter:
                    ProcessStrictModeParameter((ParameterSyntax)item.Node, item.Context, stack);
                    break;
                case StrictModeWorkKind.BindingElement:
                    ProcessStrictModeBindingElement((BindingElementSyntax)item.Node, item.Context, stack);
                    break;
                case StrictModeWorkKind.VariableDeclaration:
                    ProcessStrictModeVariableDeclaration((VariableDeclarationSyntax)item.Node, item.Context, stack);
                    break;
                case StrictModeWorkKind.VariableDeclarationList:
                    ProcessStrictModeVariableDeclarationList((VariableDeclarationListSyntax)item.Node, item.Context, stack);
                    break;
                case StrictModeWorkKind.TypeParameter:
                    ProcessStrictModeTypeParameter((TypeParameterSyntax)item.Node, item.Context, stack);
                    break;
            }
        }
    }

    private static bool HasUseStrictPrologue(IReadOnlyList<StatementSyntax> statements)
    {
        for (var i = 0; i < statements.Count; i++)
        {
            if (statements[i] is not ExpressionStatementSyntax
                {
                    Expression: LiteralExpressionSyntax { Kind: SyntaxKind.StringLiteralExpression } literal,
                })
            {
                return false;
            }

            // Provenance: binder.go isUseStrictPrologueDirective. The directive
            // must be exactly "use strict" or 'use strict' in source text;
            // escapes and parenthesized expressions do not count.
            var text = literal.Source.Slice(literal.Span);
            if (text.SequenceEqual("\"use strict\""u8) || text.SequenceEqual("'use strict'"u8))
            {
                return true;
            }
        }

        return false;
    }

    private static StrictModeBindingContext ApplyDeclareModifier(
        StrictModeBindingContext context,
        SyntaxModifiers modifiers) =>
        (modifiers & SyntaxModifiers.Declare) != 0
            ? context with { Ambient = true }
            : context;

    private static StrictModeBindingContext CreateFunctionContext(
        SyntaxModifiers modifiers,
        BlockSyntax? body,
        StrictModeBindingContext context)
    {
        var ambient = context.Ambient || (modifiers & SyntaxModifiers.Declare) != 0;
        var strict = context.Strict || (body is not null && HasUseStrictPrologue(body.Statements));
        return new StrictModeBindingContext(strict, ambient, context.InClass);
    }

    private static bool ShouldVisitStrictModeTypes(StrictModeBindingContext context) =>
        context.Strict || !context.Ambient;

    private static void PushStatement(
        Stack<StrictModeWorkItem> stack,
        StatementSyntax statement,
        StrictModeBindingContext context) =>
        stack.Push(new StrictModeWorkItem(statement, context, StrictModeWorkKind.Statement));

    private static void PushStatements(
        Stack<StrictModeWorkItem> stack,
        IReadOnlyList<StatementSyntax> statements,
        StrictModeBindingContext context)
    {
        for (var i = statements.Count - 1; i >= 0; i--)
        {
            PushStatement(stack, statements[i], context);
        }
    }

    private static void PushExpression(
        Stack<StrictModeWorkItem> stack,
        ExpressionSyntax expression,
        StrictModeBindingContext context) =>
        stack.Push(new StrictModeWorkItem(expression, context, StrictModeWorkKind.Expression));

    private static void PushType(
        Stack<StrictModeWorkItem> stack,
        TypeSyntax type,
        StrictModeBindingContext context)
    {
        if (ShouldVisitStrictModeTypes(context))
        {
            stack.Push(new StrictModeWorkItem(type, context, StrictModeWorkKind.Type));
        }
    }

    private static void PushTypes(
        Stack<StrictModeWorkItem> stack,
        IReadOnlyList<TypeSyntax>? types,
        StrictModeBindingContext context)
    {
        if (types is null || !ShouldVisitStrictModeTypes(context))
        {
            return;
        }

        for (var i = types.Count - 1; i >= 0; i--)
        {
            PushType(stack, types[i], context);
        }
    }

    private static void PushTypeParameter(
        Stack<StrictModeWorkItem> stack,
        TypeParameterSyntax typeParameter,
        StrictModeBindingContext context) =>
        stack.Push(new StrictModeWorkItem(typeParameter, context, StrictModeWorkKind.TypeParameter));

    private static void PushTypeParameters(
        Stack<StrictModeWorkItem> stack,
        IReadOnlyList<TypeParameterSyntax>? typeParameters,
        StrictModeBindingContext context)
    {
        if (typeParameters is null || !ShouldVisitStrictModeTypes(context))
        {
            return;
        }

        for (var i = typeParameters.Count - 1; i >= 0; i--)
        {
            PushTypeParameter(stack, typeParameters[i], context);
        }
    }

    private static void PushParameter(
        Stack<StrictModeWorkItem> stack,
        ParameterSyntax parameter,
        StrictModeBindingContext context) =>
        stack.Push(new StrictModeWorkItem(parameter, context, StrictModeWorkKind.Parameter));

    private static void PushParameters(
        Stack<StrictModeWorkItem> stack,
        IReadOnlyList<ParameterSyntax> parameters,
        StrictModeBindingContext context)
    {
        for (var i = parameters.Count - 1; i >= 0; i--)
        {
            PushParameter(stack, parameters[i], context);
        }
    }

    private static void PushBindingElement(
        Stack<StrictModeWorkItem> stack,
        BindingElementSyntax element,
        StrictModeBindingContext context) =>
        stack.Push(new StrictModeWorkItem(element, context, StrictModeWorkKind.BindingElement));

    private static void PushVariableDeclaration(
        Stack<StrictModeWorkItem> stack,
        VariableDeclarationSyntax declaration,
        StrictModeBindingContext context) =>
        stack.Push(new StrictModeWorkItem(declaration, context, StrictModeWorkKind.VariableDeclaration));

    private static void PushDecorators(
        Stack<StrictModeWorkItem> stack,
        SyntaxNode node,
        StrictModeBindingContext context)
    {
        if (!node.HasDecorators)
        {
            return;
        }

        var decorators = node.Decorators;
        for (var i = decorators.Count - 1; i >= 0; i--)
        {
            PushExpression(stack, decorators[i].Expression, context);
        }
    }

    private static void PushFunctionSignature(
        Stack<StrictModeWorkItem> stack,
        IReadOnlyList<TypeParameterSyntax>? typeParameters,
        IReadOnlyList<ParameterSyntax> parameters,
        TypeSyntax? returnType,
        BlockSyntax? body,
        StrictModeBindingContext context)
    {
        if (body is not null)
        {
            PushStatements(stack, body.Statements, context);
        }

        if (returnType is not null)
        {
            PushType(stack, returnType, context);
        }

        PushParameters(stack, parameters, context);
        PushTypeParameters(stack, typeParameters, context);
    }

    private static void PushClassLike(
        Stack<StrictModeWorkItem> stack,
        IReadOnlyList<TypeParameterSyntax> typeParameters,
        IReadOnlyList<HeritageClauseSyntax> heritageClauses,
        IReadOnlyList<ClassElementSyntax> members,
        StrictModeBindingContext classContext)
    {
        for (var i = members.Count - 1; i >= 0; i--)
        {
            stack.Push(new StrictModeWorkItem(members[i], classContext, StrictModeWorkKind.ClassElement));
        }

        for (var i = heritageClauses.Count - 1; i >= 0; i--)
        {
            var types = heritageClauses[i].Types;
            for (var j = types.Count - 1; j >= 0; j--)
            {
                var type = types[j];
                PushTypes(stack, type.TypeArguments, classContext);
                PushExpression(stack, type.Expression, classContext);
            }
        }

        PushTypeParameters(stack, typeParameters, classContext);
    }

    private void PushBindingName(
        Stack<StrictModeWorkItem> stack,
        NameSyntax name,
        StrictModeBindingContext context)
    {
        switch (name)
        {
            case IdentifierNameSyntax identifier:
                CheckStrictModeReservedIdentifier(identifier, context);
                CheckStrictModeEvalOrArguments(identifier, context);
                return;
            case ObjectBindingPatternSyntax objectPattern:
                for (var i = objectPattern.Elements.Count - 1; i >= 0; i--)
                {
                    PushBindingElement(stack, objectPattern.Elements[i], context);
                }

                return;
            case ArrayBindingPatternSyntax arrayPattern:
                for (var i = arrayPattern.Elements.Count - 1; i >= 0; i--)
                {
                    PushBindingElement(stack, arrayPattern.Elements[i], context);
                }

                return;
        }
    }

    private void CheckStrictModeEvalOrArguments(IdentifierNameSyntax identifier, StrictModeBindingContext context) =>
        CheckStrictModeEvalOrArgumentsCore(identifier.Source, identifier.Span, context);

    private void CheckStrictModeReservedIdentifier(IdentifierNameSyntax identifier, StrictModeBindingContext context)
    {
        if (context.Ambient || !IsFutureReservedStrictIdentifier(identifier.Value))
        {
            return;
        }

        // Provenance: pinned typescript-go internal/binder/binder.go
        // checkContextualIdentifier / getStrictModeIdentifierMessage.
        var code = context.InClass
            ? 1213
            : _module.Syntax.IsExternalModule ? 1214 : 1212;
        Report(identifier.Span, code, DiagnosticMessages.Format(code, identifier.Value));
    }

    private static bool IsFutureReservedStrictIdentifier(string value) => value is
        "implements" or "interface" or "let" or "package" or "private" or
        "protected" or "public" or "static" or "yield";

    private void CheckStrictModeEvalOrArguments(IdentifierExpressionSyntax identifier, StrictModeBindingContext context) =>
        CheckStrictModeEvalOrArgumentsCore(identifier.Source, identifier.Span, context);

    private void CheckStrictModeEvalOrArgumentsCore(
        SourceText source,
        TextSpan span,
        StrictModeBindingContext context)
    {
        if (!context.Strict || !IsEvalOrArgumentsIdentifier(source, span, out var identifierText))
        {
            return;
        }

        // Provenance: binder.go getStrictModeEvalOrArgumentsMessage. A containing
        // class wins over module strictness, then external modules use TS1215,
        // and all other strict contexts use TS1100.
        var code = context.InClass ? 1210 : _module.Syntax.IsExternalModule ? 1215 : 1100;
        Report(span, code, DiagnosticMessages.Format(code, identifierText));
    }

    private static bool IsEvalOrArgumentsIdentifier(SourceText source, TextSpan span, out string identifierText)
    {
        var bytes = source.Slice(span);
        if (bytes.IsEmpty)
        {
            identifierText = string.Empty;
            return false;
        }

        if (bytes.IndexOf((byte)'\\') < 0)
        {
            if (bytes.SequenceEqual("eval"u8))
            {
                identifierText = "eval";
                return true;
            }

            if (bytes.SequenceEqual("arguments"u8))
            {
                identifierText = "arguments";
                return true;
            }

            identifierText = string.Empty;
            return false;
        }

        // Provenance: binder.go isEvalOrArgumentsIdentifier compares Identifier.Text(),
        // which is the decoded identifier text, so unicode escapes participate.
        var decoded = DecodeIdentifierText(source.ToString(span));
        if (decoded is "eval" or "arguments")
        {
            identifierText = decoded;
            return true;
        }

        identifierText = string.Empty;
        return false;
    }

    private static string DecodeIdentifierText(string raw)
    {
        var firstEscape = raw.IndexOf('\\');
        if (firstEscape < 0)
        {
            return raw;
        }

        var builder = new StringBuilder(raw.Length);
        var position = 0;
        while (position < raw.Length)
        {
            var escape = raw.IndexOf('\\', position);
            if (escape < 0)
            {
                builder.Append(raw, position, raw.Length - position);
                break;
            }

            builder.Append(raw, position, escape - position);
            if (escape + 1 >= raw.Length || raw[escape + 1] != 'u')
            {
                return raw;
            }

            var cursor = escape + 2;
            int codePoint;
            if (cursor < raw.Length && raw[cursor] == '{')
            {
                var close = raw.IndexOf('}', cursor + 1);
                if (close < 0 ||
                    !int.TryParse(
                        raw.AsSpan(cursor + 1, close - cursor - 1),
                        NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture,
                        out codePoint) ||
                    codePoint < 0 ||
                    codePoint > 0x10FFFF)
                {
                    return raw;
                }

                position = close + 1;
            }
            else
            {
                if (cursor + 4 > raw.Length ||
                    !int.TryParse(
                        raw.AsSpan(cursor, 4),
                        NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture,
                        out codePoint) ||
                    codePoint < 0)
                {
                    return raw;
                }

                position = cursor + 4;
            }

            if (codePoint is >= 0xD800 and <= 0xDFFF)
            {
                builder.Append((char)codePoint);
            }
            else
            {
                builder.Append(char.ConvertFromUtf32(codePoint));
            }
        }

        return builder.ToString();
    }

    private void ProcessStrictModeStatement(
        StatementSyntax statement,
        StrictModeBindingContext context,
        Stack<StrictModeWorkItem> stack)
    {
        switch (statement)
        {
            case BlockSyntax block:
                PushStatements(stack, block.Statements, context);
                return;
            case VariableStatementSyntax variableStatement:
                PushDecorators(stack, variableStatement, context);
                stack.Push(new StrictModeWorkItem(
                    variableStatement.DeclarationList,
                    ApplyDeclareModifier(context, variableStatement.Modifiers),
                    StrictModeWorkKind.VariableDeclarationList));
                return;
            case FunctionDeclarationSyntax functionDeclaration:
                PushDecorators(stack, functionDeclaration, context);
                ProcessStrictModeFunctionDeclaration(functionDeclaration, context, stack);
                return;
            case ExpressionStatementSyntax expressionStatement:
                PushDecorators(stack, expressionStatement, context);
                PushExpression(stack, expressionStatement.Expression, context);
                return;
            case ReturnStatementSyntax returnStatement:
                if (returnStatement.Expression is { } returnExpression)
                {
                    PushExpression(stack, returnExpression, context);
                }

                return;
            case IfStatementSyntax ifStatement:
                if (ifStatement.ElseStatement is { } elseStatement)
                {
                    PushStatement(stack, elseStatement, context);
                }

                PushStatement(stack, ifStatement.ThenStatement, context);
                PushExpression(stack, ifStatement.Condition, context);
                return;
            case WhileStatementSyntax whileStatement:
                PushStatement(stack, whileStatement.Statement, context);
                PushExpression(stack, whileStatement.Condition, context);
                return;
            case ForStatementSyntax forStatement:
                PushStatement(stack, forStatement.Statement, context);
                if (forStatement.Incrementor is { } forIncrementor)
                {
                    PushExpression(stack, forIncrementor, context);
                }

                if (forStatement.Condition is { } forCondition)
                {
                    PushExpression(stack, forCondition, context);
                }

                if (forStatement.InitializerExpression is { } forInitializer)
                {
                    PushExpression(stack, forInitializer, context);
                }

                if (forStatement.InitializerDeclaration is { } forDeclaration)
                {
                    stack.Push(new StrictModeWorkItem(
                        forDeclaration,
                        context,
                        StrictModeWorkKind.VariableDeclarationList));
                }

                return;
            case ForInStatementSyntax forInStatement:
                PushStatement(stack, forInStatement.Statement, context);
                PushExpression(stack, forInStatement.Expression, context);
                if (forInStatement.InitializerExpression is { } forInInitializer)
                {
                    PushExpression(stack, forInInitializer, context);
                }

                if (forInStatement.InitializerDeclaration is { } forInDeclaration)
                {
                    stack.Push(new StrictModeWorkItem(
                        forInDeclaration,
                        context,
                        StrictModeWorkKind.VariableDeclarationList));
                }

                return;
            case ForOfStatementSyntax forOfStatement:
                PushStatement(stack, forOfStatement.Statement, context);
                PushExpression(stack, forOfStatement.Expression, context);
                if (forOfStatement.InitializerExpression is { } forOfInitializer)
                {
                    PushExpression(stack, forOfInitializer, context);
                }

                if (forOfStatement.InitializerDeclaration is { } forOfDeclaration)
                {
                    stack.Push(new StrictModeWorkItem(
                        forOfDeclaration,
                        context,
                        StrictModeWorkKind.VariableDeclarationList));
                }

                return;
            case DoStatementSyntax doStatement:
                PushExpression(stack, doStatement.Condition, context);
                PushStatement(stack, doStatement.Statement, context);
                return;
            case ThrowStatementSyntax throwStatement:
                PushExpression(stack, throwStatement.Expression, context);
                return;
            case LabeledStatementSyntax labeledStatement:
                PushStatement(stack, labeledStatement.Statement, context);
                return;
            case WithStatementSyntax withStatement:
                // Provenance: pinned typescript-go internal/binder/binder.go
                // checkStrictModeWithStatement reports TS1101 at the `with` keyword.
                Report(
                    new TextSpan(withStatement.Span.Start, "with".Length),
                    1101,
                    DiagnosticMessages.Format(1101));
                PushStatement(stack, withStatement.Statement, context);
                PushExpression(stack, withStatement.Expression, context);
                return;
            case SwitchStatementSyntax switchStatement:
                PushExpression(stack, switchStatement.Expression, context);
                var clauses = switchStatement.CaseBlock.Clauses;
                for (var i = clauses.Count - 1; i >= 0; i--)
                {
                    var clause = clauses[i];
                    var clauseStatements = clause.Statements;
                    for (var j = clauseStatements.Count - 1; j >= 0; j--)
                    {
                        PushStatement(stack, clauseStatements[j], context);
                    }

                    if (clause is CaseClauseSyntax caseClause)
                    {
                        PushExpression(stack, caseClause.Expression, context);
                    }
                }

                return;
            case TryStatementSyntax tryStatement:
                if (tryStatement.FinallyBlock is { } finallyBlock)
                {
                    PushStatement(stack, finallyBlock, context);
                }

                if (tryStatement.CatchClause is { } catchClause)
                {
                    PushStatement(stack, catchClause.Block, context);
                    if (catchClause.VariableDeclaration is { } catchVariable)
                    {
                        PushVariableDeclaration(stack, catchVariable, context);
                    }
                }

                PushStatement(stack, tryStatement.TryBlock, context);
                return;
            case InterfaceDeclarationSyntax interfaceDeclaration:
                PushDecorators(stack, interfaceDeclaration, context);
                ProcessStrictModeInterfaceDeclaration(interfaceDeclaration, context, stack);
                return;
            case TypeAliasDeclarationSyntax typeAliasDeclaration:
                PushDecorators(stack, typeAliasDeclaration, context);
                ProcessStrictModeTypeAliasDeclaration(typeAliasDeclaration, context, stack);
                return;
            case ClassDeclarationSyntax classDeclaration:
                var classContext = new StrictModeBindingContext(
                    Strict: true,
                    Ambient: context.Ambient || (classDeclaration.Modifiers & SyntaxModifiers.Declare) != 0,
                    InClass: true);
                if (classDeclaration.Name is { } className)
                {
                    CheckStrictModeReservedIdentifier(className, classContext);
                }

                PushDecorators(stack, classDeclaration, classContext);
                PushClassLike(
                    stack,
                    classDeclaration.TypeParameters,
                    classDeclaration.HeritageClauses,
                    classDeclaration.Members,
                    classContext);
                return;
            case EnumDeclarationSyntax enumDeclaration:
                PushDecorators(stack, enumDeclaration, context);
                var enumContext = ApplyDeclareModifier(context, enumDeclaration.Modifiers);
                for (var i = enumDeclaration.Members.Count - 1; i >= 0; i--)
                {
                    if (enumDeclaration.Members[i].Initializer is { } initializer)
                    {
                        PushExpression(stack, initializer, enumContext);
                    }
                }

                return;
            case ModuleDeclarationSyntax moduleDeclaration:
                PushDecorators(stack, moduleDeclaration, context);
                ProcessStrictModeModuleDeclaration(moduleDeclaration, context, stack);
                return;
            case ExportAssignmentSyntax exportAssignment:
                PushDecorators(stack, exportAssignment, context);
                PushExpression(stack, exportAssignment.Expression, context);
                return;
            case ImportDeclarationSyntax importDeclaration:
                PushDecorators(stack, importDeclaration, context);
                return;
            case ExportDeclarationSyntax exportDeclaration:
                PushDecorators(stack, exportDeclaration, context);
                return;
            case ImportEqualsDeclarationSyntax importEqualsDeclaration:
                PushDecorators(stack, importEqualsDeclaration, context);
                return;
            case NamespaceExportDeclarationSyntax namespaceExportDeclaration:
                PushDecorators(stack, namespaceExportDeclaration, context);
                return;
            case MissingDeclarationSyntax missingDeclaration:
                PushDecorators(stack, missingDeclaration, context);
                return;
            case BreakStatementSyntax:
            case ContinueStatementSyntax:
            case DebuggerStatementSyntax:
            case EmptyStatementSyntax:
                return;
        }
    }

    private static void ProcessStrictModeInterfaceDeclaration(
        InterfaceDeclarationSyntax declaration,
        StrictModeBindingContext context,
        Stack<StrictModeWorkItem> stack)
    {
        var interfaceContext = ApplyDeclareModifier(context, declaration.Modifiers);
        if (interfaceContext.Ambient && !interfaceContext.Strict)
        {
            // Ambient non-strict declaration files contain no checking expressions or
            // parameters that can fire; skipping interface bodies keeps library binding
            // overhead small while preserving strict/class/declare overrides.
            return;
        }

        for (var i = declaration.Members.Count - 1; i >= 0; i--)
        {
            stack.Push(new StrictModeWorkItem(
                declaration.Members[i],
                interfaceContext,
                StrictModeWorkKind.TypeElement));
        }

        if (ShouldVisitStrictModeTypes(interfaceContext))
        {
            for (var i = declaration.Extends.Count - 1; i >= 0; i--)
            {
                PushType(stack, declaration.Extends[i], interfaceContext);
            }

            PushTypeParameters(stack, declaration.TypeParameters, interfaceContext);
        }
    }

    private static void ProcessStrictModeTypeAliasDeclaration(
        TypeAliasDeclarationSyntax declaration,
        StrictModeBindingContext context,
        Stack<StrictModeWorkItem> stack)
    {
        var aliasContext = ApplyDeclareModifier(context, declaration.Modifiers);
        if (!ShouldVisitStrictModeTypes(aliasContext))
        {
            return;
        }

        PushType(stack, declaration.Type, aliasContext);
        PushTypeParameters(stack, declaration.TypeParameters, aliasContext);
    }

    private void ProcessStrictModeModuleDeclaration(
        ModuleDeclarationSyntax declaration,
        StrictModeBindingContext context,
        Stack<StrictModeWorkItem> stack)
    {
        var moduleContext = ApplyDeclareModifier(context, declaration.Modifiers);
        switch (declaration.Body)
        {
            case ModuleBlockSyntax block:
                if (HasUseStrictPrologue(block.Statements))
                {
                    moduleContext = moduleContext with { Strict = true };
                }

                PushStatements(stack, block.Statements, moduleContext);
                return;
            case ModuleDeclarationSyntax nested:
                PushStatement(stack, nested, moduleContext);
                return;
        }
    }

    private void ProcessStrictModeFunctionDeclaration(
        FunctionDeclarationSyntax declaration,
        StrictModeBindingContext context,
        Stack<StrictModeWorkItem> stack)
    {
        var functionContext = CreateFunctionContext(declaration.Modifiers, declaration.Body, context);
        if (!functionContext.Ambient)
        {
            CheckStrictModeReservedIdentifier(declaration.Name, functionContext);
            CheckStrictModeEvalOrArguments(declaration.Name, functionContext);
        }

        PushFunctionSignature(
            stack,
            declaration.TypeParameters,
            declaration.Parameters,
            declaration.ReturnType,
            declaration.Body,
            functionContext);
    }

    private void ProcessStrictModeParameter(
        ParameterSyntax parameter,
        StrictModeBindingContext context,
        Stack<StrictModeWorkItem> stack)
    {
        var parameterContext = ApplyDeclareModifier(context, parameter.Modifiers);
        PushDecorators(stack, parameter, parameterContext);
        if (parameter.Initializer is { } initializer)
        {
            PushExpression(stack, initializer, parameterContext);
        }

        if (parameter.Type is { } type)
        {
            PushType(stack, type, parameterContext);
        }

        if (parameter.Name is IdentifierNameSyntax identifier)
        {
            if (!parameterContext.Ambient)
            {
                CheckStrictModeReservedIdentifier(identifier, parameterContext);
                CheckStrictModeEvalOrArguments(identifier, parameterContext);
            }
        }
        else
        {
            // Binding elements are checked even inside ambient declarations by the
            // pinned binder (bindVariableDeclarationOrBindingElement has no ambient guard).
            PushBindingName(stack, parameter.Name, parameterContext);
        }
    }

    private static void ProcessStrictModeVariableDeclarationList(
        VariableDeclarationListSyntax list,
        StrictModeBindingContext context,
        Stack<StrictModeWorkItem> stack)
    {
        var declarations = list.Declarations;
        for (var i = declarations.Count - 1; i >= 0; i--)
        {
            PushVariableDeclaration(stack, declarations[i], context);
        }
    }

    private void ProcessStrictModeVariableDeclaration(
        VariableDeclarationSyntax declaration,
        StrictModeBindingContext context,
        Stack<StrictModeWorkItem> stack)
    {
        if (declaration.Initializer is { } initializer)
        {
            PushExpression(stack, initializer, context);
        }

        if (declaration.Type is { } type)
        {
            PushType(stack, type, context);
        }

        PushBindingName(stack, declaration.Name, context);
    }

    private void ProcessStrictModeBindingElement(
        BindingElementSyntax element,
        StrictModeBindingContext context,
        Stack<StrictModeWorkItem> stack)
    {
        if (element.Initializer is { } initializer)
        {
            PushExpression(stack, initializer, context);
        }

        PushBindingName(stack, element.Name, context);
        if (element.PropertyName is ComputedPropertyNameSyntax computedPropertyName)
        {
            PushExpression(stack, computedPropertyName.Expression, context);
        }
    }

    private static void ProcessStrictModeTypeParameter(
        TypeParameterSyntax typeParameter,
        StrictModeBindingContext context,
        Stack<StrictModeWorkItem> stack)
    {
        if (typeParameter.Default is { } defaultType)
        {
            PushType(stack, defaultType, context);
        }

        if (typeParameter.Constraint is { } constraint)
        {
            PushType(stack, constraint, context);
        }
    }

    private void ProcessStrictModeTypeElement(
        TypeElementSyntax element,
        StrictModeBindingContext context,
        Stack<StrictModeWorkItem> stack)
    {
        switch (element)
        {
            case PropertySignatureSyntax property:
                var propertyContext = ApplyDeclareModifier(context, property.Modifiers);
                PushDecorators(stack, property, propertyContext);
                if (property.Type is { } propertyType)
                {
                    PushType(stack, propertyType, propertyContext);
                }

                if (property.Name is ComputedPropertyNameSyntax computedPropertyName)
                {
                    PushExpression(stack, computedPropertyName.Expression, propertyContext);
                }

                return;
            case MethodSignatureSyntax method:
                var methodContext = ApplyDeclareModifier(context, method.Modifiers);
                PushDecorators(stack, method, methodContext);
                PushFunctionSignature(
                    stack,
                    method.TypeParameters,
                    method.Parameters,
                    method.ReturnType,
                    body: null,
                    methodContext);
                if (method.Name is ComputedPropertyNameSyntax computedMethodName)
                {
                    PushExpression(stack, computedMethodName.Expression, methodContext);
                }

                return;
            case CallSignatureSyntax call:
                var callContext = ApplyDeclareModifier(context, call.Modifiers);
                PushDecorators(stack, call, callContext);
                PushFunctionSignature(
                    stack,
                    call.TypeParameters,
                    call.Parameters,
                    call.ReturnType,
                    body: null,
                    callContext);
                return;
            case ConstructSignatureSyntax construct:
                var constructContext = ApplyDeclareModifier(context, construct.Modifiers);
                PushDecorators(stack, construct, constructContext);
                PushFunctionSignature(
                    stack,
                    construct.TypeParameters,
                    construct.Parameters,
                    construct.ReturnType,
                    body: null,
                    constructContext);
                return;
            case IndexSignatureSyntax index:
                var indexContext = ApplyDeclareModifier(context, index.Modifiers);
                PushDecorators(stack, index, indexContext);
                if (!indexContext.Ambient)
                {
                    CheckStrictModeEvalOrArguments(index.ParameterName, indexContext);
                }

                if (ShouldVisitStrictModeTypes(indexContext))
                {
                    PushType(stack, index.ValueType, indexContext);
                    PushType(stack, index.KeyType, indexContext);
                }

                return;
        }
    }

    private void ProcessStrictModeClassElement(
        ClassElementSyntax element,
        StrictModeBindingContext classContext,
        Stack<StrictModeWorkItem> stack)
    {
        switch (element)
        {
            case SemicolonClassElementSyntax:
                return;
            case ClassStaticBlockDeclarationSyntax staticBlock:
                PushDecorators(stack, staticBlock, classContext);
                PushStatements(stack, staticBlock.Body.Statements, classContext);
                return;
            case ConstructorDeclarationSyntax constructor:
                var constructorContext = CreateFunctionContext(constructor.Modifiers, constructor.Body, classContext);
                PushDecorators(stack, constructor, constructorContext);
                PushFunctionSignature(
                    stack,
                    constructor.TypeParameters,
                    constructor.Parameters,
                    constructor.ReturnType,
                    constructor.Body,
                    constructorContext);
                return;
            case PropertyDeclarationSyntax property:
                var propertyContext = ApplyDeclareModifier(classContext, property.Modifiers);
                PushDecorators(stack, property, propertyContext);
                if (property.Initializer is { } propertyInitializer)
                {
                    PushExpression(stack, propertyInitializer, propertyContext);
                }

                if (property.Type is { } propertyType)
                {
                    PushType(stack, propertyType, propertyContext);
                }

                if (property.Name is ComputedPropertyNameSyntax computedPropertyName)
                {
                    PushExpression(stack, computedPropertyName.Expression, propertyContext);
                }

                return;
            case MethodDeclarationSyntax method:
                var methodContext = CreateFunctionContext(method.Modifiers, method.Body, classContext);
                PushDecorators(stack, method, methodContext);
                PushFunctionSignature(
                    stack,
                    method.TypeParameters,
                    method.Parameters,
                    method.ReturnType,
                    method.Body,
                    methodContext);
                if (method.Name is ComputedPropertyNameSyntax computedMethodName)
                {
                    PushExpression(stack, computedMethodName.Expression, methodContext);
                }

                return;
            case GetAccessorDeclarationSyntax getter:
                var getterContext = CreateFunctionContext(getter.Modifiers, getter.Body, classContext);
                PushDecorators(stack, getter, getterContext);
                PushFunctionSignature(
                    stack,
                    typeParameters: null,
                    getter.Parameters,
                    getter.ReturnType,
                    getter.Body,
                    getterContext);
                if (getter.Name is ComputedPropertyNameSyntax computedGetterName)
                {
                    PushExpression(stack, computedGetterName.Expression, getterContext);
                }

                return;
            case SetAccessorDeclarationSyntax setter:
                var setterContext = CreateFunctionContext(setter.Modifiers, setter.Body, classContext);
                PushDecorators(stack, setter, setterContext);
                PushFunctionSignature(
                    stack,
                    typeParameters: null,
                    setter.Parameters,
                    setter.ReturnType,
                    setter.Body,
                    setterContext);
                if (setter.Name is ComputedPropertyNameSyntax computedSetterName)
                {
                    PushExpression(stack, computedSetterName.Expression, setterContext);
                }

                return;
            case ClassIndexSignatureSyntax indexSignature:
                var indexContext = ApplyDeclareModifier(classContext, indexSignature.Modifiers);
                PushDecorators(stack, indexSignature, indexContext);
                if (!indexContext.Ambient)
                {
                    CheckStrictModeEvalOrArguments(indexSignature.ParameterName, indexContext);
                }

                if (ShouldVisitStrictModeTypes(indexContext))
                {
                    PushType(stack, indexSignature.ValueType, indexContext);
                    PushType(stack, indexSignature.KeyType, indexContext);
                }

                return;
        }
    }

    private static void ProcessStrictModeType(
        TypeSyntax type,
        StrictModeBindingContext context,
        Stack<StrictModeWorkItem> stack)
    {
        if (!ShouldVisitStrictModeTypes(context))
        {
            return;
        }

        switch (type)
        {
            case KeywordTypeSyntax:
            case ThisTypeSyntax:
                return;
            case TypeReferenceSyntax typeReference:
                PushTypes(stack, typeReference.TypeArguments, context);
                return;
            case ArrayTypeSyntax arrayType:
                PushType(stack, arrayType.ElementType, context);
                return;
            case TupleTypeSyntax tupleType:
                PushTypes(stack, tupleType.Elements, context);
                return;
            case UnionTypeSyntax unionType:
                PushTypes(stack, unionType.Types, context);
                return;
            case IntersectionTypeSyntax intersectionType:
                PushTypes(stack, intersectionType.Types, context);
                return;
            case ParenthesizedTypeSyntax parenthesizedType:
                PushType(stack, parenthesizedType.Type, context);
                return;
            case LiteralTypeSyntax literalType:
                PushExpression(stack, literalType.Literal, context);
                return;
            case ObjectTypeSyntax objectType:
                for (var i = objectType.Members.Count - 1; i >= 0; i--)
                {
                    stack.Push(new StrictModeWorkItem(
                        objectType.Members[i],
                        context,
                        StrictModeWorkKind.TypeElement));
                }

                return;
            case FunctionTypeSyntax functionType:
                PushFunctionSignature(
                    stack,
                    functionType.TypeParameters,
                    functionType.Parameters,
                    functionType.ReturnType,
                    body: null,
                    context);
                return;
            case TypeQuerySyntax typeQuery:
                PushTypes(stack, typeQuery.TypeArguments, context);
                return;
            case TypeOperatorSyntax typeOperator:
                PushType(stack, typeOperator.Type, context);
                return;
            case KeyOfTypeSyntax keyOfType:
                PushType(stack, keyOfType.Type, context);
                return;
            case IndexedAccessTypeSyntax indexedAccessType:
                PushType(stack, indexedAccessType.IndexType, context);
                PushType(stack, indexedAccessType.ObjectType, context);
                return;
            case ConditionalTypeSyntax conditionalType:
                PushType(stack, conditionalType.FalseType, context);
                PushType(stack, conditionalType.TrueType, context);
                PushType(stack, conditionalType.ExtendsType, context);
                PushType(stack, conditionalType.CheckType, context);
                return;
            case InferTypeSyntax inferType:
                if (inferType.Constraint is { } inferConstraint)
                {
                    PushType(stack, inferConstraint, context);
                }

                return;
            case MappedTypeSyntax mappedType:
                if (mappedType.Type is { } mappedValueType)
                {
                    PushType(stack, mappedValueType, context);
                }

                if (mappedType.NameType is { } mappedNameType)
                {
                    PushType(stack, mappedNameType, context);
                }

                PushType(stack, mappedType.Constraint, context);
                return;
            case TypePredicateSyntax typePredicate:
                if (typePredicate.Type is { } predicateType)
                {
                    PushType(stack, predicateType, context);
                }

                return;
            case RestTypeSyntax restType:
                PushType(stack, restType.Type, context);
                return;
            case OptionalTypeSyntax optionalType:
                PushType(stack, optionalType.Type, context);
                return;
            case NamedTupleMemberSyntax namedTupleMember:
                PushType(stack, namedTupleMember.Type, context);
                return;
            case ImportTypeSyntax importType:
                PushTypes(stack, importType.TypeArguments, context);
                if (importType.Attributes is { } importAttributes)
                {
                    PushType(stack, importAttributes, context);
                }

                PushType(stack, importType.Argument, context);
                return;
            case TemplateLiteralTypeSyntax templateLiteralType:
                var spans = templateLiteralType.Spans;
                for (var i = spans.Count - 1; i >= 0; i--)
                {
                    PushType(stack, spans[i].Type, context);
                }

                return;
        }
    }

    private void ProcessStrictModeExpression(
        ExpressionSyntax expression,
        StrictModeBindingContext context,
        Stack<StrictModeWorkItem> stack)
    {
        switch (expression)
        {
            case IdentifierExpressionSyntax:
            case LiteralExpressionSyntax:
            case ThisExpressionSyntax:
            case SuperExpressionSyntax:
            case MetaPropertySyntax:
            case RegularExpressionLiteralSyntax:
            case OmittedExpressionSyntax:
            case JsxTextSyntax:
            case JsxOpeningFragmentSyntax:
            case JsxClosingFragmentSyntax:
            case IdentifierNameSyntax:
            case LiteralNameSyntax:
            case JsxNamespacedNameSyntax:
                return;
            case ComputedPropertyNameSyntax computedName:
                PushExpression(stack, computedName.Expression, context);
                return;
            case QualifiedNameSyntax qualifiedName:
                PushExpression(stack, qualifiedName.Left, context);
                return;
            case ObjectBindingPatternSyntax objectPattern:
                for (var i = objectPattern.Elements.Count - 1; i >= 0; i--)
                {
                    PushBindingElement(stack, objectPattern.Elements[i], context);
                }

                return;
            case ArrayBindingPatternSyntax arrayPattern:
                for (var i = arrayPattern.Elements.Count - 1; i >= 0; i--)
                {
                    PushBindingElement(stack, arrayPattern.Elements[i], context);
                }

                return;
            case ObjectLiteralExpressionSyntax objectLiteral:
                for (var i = objectLiteral.Properties.Count - 1; i >= 0; i--)
                {
                    stack.Push(new StrictModeWorkItem(
                        objectLiteral.Properties[i],
                        context,
                        StrictModeWorkKind.ObjectLiteralElement));
                }

                return;
            case ArrayLiteralExpressionSyntax arrayLiteral:
                for (var i = arrayLiteral.Elements.Count - 1; i >= 0; i--)
                {
                    PushExpression(stack, arrayLiteral.Elements[i], context);
                }

                return;
            case ParenthesizedExpressionSyntax parenthesized:
                PushExpression(stack, parenthesized.Expression, context);
                return;
            case PrefixUnaryExpressionSyntax prefixUnary:
                if (prefixUnary.OperatorToken is SyntaxKind.PlusPlusToken or SyntaxKind.MinusMinusToken &&
                    prefixUnary.Operand is IdentifierExpressionSyntax prefixIdentifier &&
                    context.Strict)
                {
                    CheckStrictModeEvalOrArguments(prefixIdentifier, context);
                }

                PushExpression(stack, prefixUnary.Operand, context);
                return;
            case PostfixUnaryExpressionSyntax postfixUnary:
                if (postfixUnary.Operand is IdentifierExpressionSyntax postfixIdentifier && context.Strict)
                {
                    CheckStrictModeEvalOrArguments(postfixIdentifier, context);
                }

                PushExpression(stack, postfixUnary.Operand, context);
                return;
            case BinaryExpressionSyntax binary:
                PushExpression(stack, binary.Right, context);
                PushExpression(stack, binary.Left, context);
                return;
            case AssignmentExpressionSyntax assignment:
                if (assignment.Left is IdentifierExpressionSyntax assignmentIdentifier && context.Strict)
                {
                    CheckStrictModeEvalOrArguments(assignmentIdentifier, context);
                }

                PushExpression(stack, assignment.Right, context);
                PushExpression(stack, assignment.Left, context);
                return;
            case ConditionalExpressionSyntax conditional:
                PushExpression(stack, conditional.WhenFalse, context);
                PushExpression(stack, conditional.WhenTrue, context);
                PushExpression(stack, conditional.Condition, context);
                return;
            case CallExpressionSyntax call:
                for (var i = call.Arguments.Count - 1; i >= 0; i--)
                {
                    PushExpression(stack, call.Arguments[i], context);
                }

                PushTypes(stack, call.TypeArguments, context);
                PushExpression(stack, call.Expression, context);
                return;
            case PropertyAccessExpressionSyntax propertyAccess:
                PushExpression(stack, propertyAccess.Expression, context);
                return;
            case ElementAccessExpressionSyntax elementAccess:
                PushExpression(stack, elementAccess.ArgumentExpression, context);
                PushExpression(stack, elementAccess.Expression, context);
                return;
            case NewExpressionSyntax newExpression:
                for (var i = newExpression.Arguments.Count - 1; i >= 0; i--)
                {
                    PushExpression(stack, newExpression.Arguments[i], context);
                }

                PushTypes(stack, newExpression.TypeArguments, context);
                PushExpression(stack, newExpression.Expression, context);
                return;
            case TemplateExpressionSyntax template:
                var templateSpans = template.Spans;
                for (var i = templateSpans.Count - 1; i >= 0; i--)
                {
                    PushExpression(stack, templateSpans[i].Expression, context);
                }

                return;
            case TaggedTemplateExpressionSyntax taggedTemplate:
                PushExpression(stack, taggedTemplate.Template, context);
                PushTypes(stack, taggedTemplate.TypeArguments, context);
                PushExpression(stack, taggedTemplate.Tag, context);
                return;
            case ArrowFunctionSyntax arrow:
                PushDecorators(stack, arrow, context);
                ProcessStrictModeArrowFunction(arrow, context, stack);
                return;
            case AsExpressionSyntax asExpression:
                PushType(stack, asExpression.Type, context);
                PushExpression(stack, asExpression.Expression, context);
                return;
            case TypeAssertionExpressionSyntax typeAssertion:
                PushExpression(stack, typeAssertion.Expression, context);
                PushType(stack, typeAssertion.Type, context);
                return;
            case NonNullExpressionSyntax nonNull:
                PushExpression(stack, nonNull.Expression, context);
                return;
            case InstantiationExpressionSyntax instantiation:
                PushTypes(stack, instantiation.TypeArguments, context);
                PushExpression(stack, instantiation.Expression, context);
                return;
            case YieldExpressionSyntax yieldExpression:
                if (yieldExpression.Expression is { } yieldedExpression)
                {
                    PushExpression(stack, yieldedExpression, context);
                }

                return;
            case FunctionExpressionSyntax functionExpression:
                PushDecorators(stack, functionExpression, context);
                ProcessStrictModeFunctionDeclaration(functionExpression.Declaration, context, stack);
                return;
            case ClassExpressionSyntax classExpression:
                var classContext = new StrictModeBindingContext(
                    Strict: true,
                    Ambient: context.Ambient || (classExpression.Modifiers & SyntaxModifiers.Declare) != 0,
                    InClass: true);
                PushDecorators(stack, classExpression, classContext);
                PushClassLike(
                    stack,
                    classExpression.TypeParameters,
                    classExpression.HeritageClauses,
                    classExpression.Members,
                    classContext);
                return;
            case SpreadElementSyntax spreadElement:
                PushExpression(stack, spreadElement.Expression, context);
                return;
            case JsxElementSyntax jsxElement:
                PushExpression(stack, jsxElement.ClosingElement, context);
                for (var i = jsxElement.Children.Count - 1; i >= 0; i--)
                {
                    PushExpression(stack, jsxElement.Children[i], context);
                }

                PushExpression(stack, jsxElement.OpeningElement, context);
                return;
            case JsxSelfClosingElementSyntax jsxSelfClosing:
                PushExpression(stack, jsxSelfClosing.Attributes, context);
                PushTypes(stack, jsxSelfClosing.TypeArguments, context);
                PushExpression(stack, jsxSelfClosing.TagName, context);
                return;
            case JsxOpeningElementSyntax jsxOpening:
                PushExpression(stack, jsxOpening.Attributes, context);
                PushTypes(stack, jsxOpening.TypeArguments, context);
                PushExpression(stack, jsxOpening.TagName, context);
                return;
            case JsxClosingElementSyntax jsxClosing:
                PushExpression(stack, jsxClosing.TagName, context);
                return;
            case JsxFragmentSyntax jsxFragment:
                for (var i = jsxFragment.Children.Count - 1; i >= 0; i--)
                {
                    PushExpression(stack, jsxFragment.Children[i], context);
                }

                return;
            case JsxExpressionSyntax jsxExpression:
                if (jsxExpression.Expression is { } jsxInnerExpression)
                {
                    PushExpression(stack, jsxInnerExpression, context);
                }

                return;
            case JsxAttributesSyntax jsxAttributes:
                for (var i = jsxAttributes.Properties.Count - 1; i >= 0; i--)
                {
                    stack.Push(new StrictModeWorkItem(
                        jsxAttributes.Properties[i],
                        context,
                        StrictModeWorkKind.ObjectLiteralElement));
                }

                return;
        }
    }

    private static void ProcessStrictModeArrowFunction(
        ArrowFunctionSyntax arrow,
        StrictModeBindingContext context,
        Stack<StrictModeWorkItem> stack)
    {
        var bodyBlock = arrow.Body as BlockSyntax;
        var arrowContext = CreateFunctionContext(arrow.Modifiers, bodyBlock, context);
        if (bodyBlock is not null)
        {
            PushStatements(stack, bodyBlock.Statements, arrowContext);
        }
        else if (arrow.Body is ExpressionSyntax expressionBody)
        {
            PushExpression(stack, expressionBody, arrowContext);
        }
        else if (arrow.Body is StatementSyntax statementBody)
        {
            PushStatement(stack, statementBody, arrowContext);
        }

        if (arrow.ReturnType is { } returnType)
        {
            PushType(stack, returnType, arrowContext);
        }

        PushParameters(stack, arrow.Parameters, arrowContext);
        PushTypeParameters(stack, arrow.TypeParameters, arrowContext);
    }

    private static void ProcessStrictModeObjectLiteralElement(
        ObjectLiteralElementSyntax element,
        StrictModeBindingContext context,
        Stack<StrictModeWorkItem> stack)
    {
        switch (element)
        {
            case PropertyAssignmentSyntax property:
                PushDecorators(stack, property, context);
                PushExpression(stack, property.Initializer, context);
                if (property.Name is ComputedPropertyNameSyntax computedPropertyName)
                {
                    PushExpression(stack, computedPropertyName.Expression, context);
                }

                return;
            case ShorthandPropertyAssignmentSyntax shorthand:
                PushDecorators(stack, shorthand, context);
                if (shorthand.Initializer is { } shorthandInitializer)
                {
                    PushExpression(stack, shorthandInitializer, context);
                }

                return;
            case SpreadAssignmentSyntax spreadAssignment:
                PushDecorators(stack, spreadAssignment, context);
                PushExpression(stack, spreadAssignment.Expression, context);
                return;
            case MethodDeclarationSyntax method:
                var methodContext = CreateFunctionContext(method.Modifiers, method.Body, context);
                PushDecorators(stack, method, methodContext);
                PushFunctionSignature(
                    stack,
                    method.TypeParameters,
                    method.Parameters,
                    method.ReturnType,
                    method.Body,
                    methodContext);
                if (method.Name is ComputedPropertyNameSyntax computedMethodName)
                {
                    PushExpression(stack, computedMethodName.Expression, methodContext);
                }

                return;
            case GetAccessorDeclarationSyntax getter:
                var getterContext = CreateFunctionContext(getter.Modifiers, getter.Body, context);
                PushDecorators(stack, getter, getterContext);
                PushFunctionSignature(
                    stack,
                    typeParameters: null,
                    getter.Parameters,
                    getter.ReturnType,
                    getter.Body,
                    getterContext);
                if (getter.Name is ComputedPropertyNameSyntax computedGetterName)
                {
                    PushExpression(stack, computedGetterName.Expression, getterContext);
                }

                return;
            case SetAccessorDeclarationSyntax setter:
                var setterContext = CreateFunctionContext(setter.Modifiers, setter.Body, context);
                PushDecorators(stack, setter, setterContext);
                PushFunctionSignature(
                    stack,
                    typeParameters: null,
                    setter.Parameters,
                    setter.ReturnType,
                    setter.Body,
                    setterContext);
                if (setter.Name is ComputedPropertyNameSyntax computedSetterName)
                {
                    PushExpression(stack, computedSetterName.Expression, setterContext);
                }

                return;
            case JsxAttributeSyntax attribute:
                PushDecorators(stack, attribute, context);
                if (attribute.Initializer is { } attributeInitializer)
                {
                    PushExpression(stack, attributeInitializer, context);
                }

                if (attribute.Name is ComputedPropertyNameSyntax computedAttributeName)
                {
                    PushExpression(stack, computedAttributeName.Expression, context);
                }

                return;
            case JsxSpreadAttributeSyntax jsxSpreadAttribute:
                PushDecorators(stack, jsxSpreadAttribute, context);
                PushExpression(stack, jsxSpreadAttribute.Expression, context);
                return;
        }
    }
}

