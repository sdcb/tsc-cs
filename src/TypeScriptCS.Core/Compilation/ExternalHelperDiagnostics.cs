using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Compilation;

public sealed partial class Compiler
{
    private const string ExternalHelpersModuleName = "tslib";

    private readonly record struct ExternalHelperRequest(
        string Name,
        TextSpan Span,
        bool RequiresCommonJsEmit);

    // Provenance: pinned typescript-go internal/checker/checker.go
    // checkExternalEmitHelpers/checkExportDeclaration/checkExportSpecifier and
    // internal/compiler/fileloader.go's synthetic "tslib" import for ImportHelpers.
    //
    // The bounded export-surface check mirrors the checker's export helper requests:
    // export * from "mod" -> __exportStar, export * as ns from "mod" -> __importStar,
    // and export { default ... } from "mod" -> __importDefault. The pinned checker only
    // requests these when the file is an effective external module emitted as CommonJS.
    private static void ReportExternalHelperDiagnostics(
        SourceModule module,
        CompilerProject project,
        ModuleLinkContext linkContext,
        ModuleResolver moduleResolver,
        Dictionary<string, SourceModule?>? helperModuleCache)
    {
        if (!project.Options.ImportHelpers ||
            module.IsDeclarationFile ||
            module.IsAmbientContext ||
            module.IsGeneratedLibrary ||
            !module.Syntax.IsExternalModule)
        {
            return;
        }

        List<ExternalHelperRequest>? requiredHelpers = null;
        foreach (var statement in module.Syntax.Statements)
        {
            CollectAsyncHelperRequests(statement, project.Options, ref requiredHelpers);
            if (statement is not ExportDeclarationSyntax { ModuleSpecifier: not null } export)
            {
                continue;
            }

            if (export.NamespaceExport is not null)
            {
                AddRequiredHelper(ref requiredHelpers, "__importStar", export.Span, requiresCommonJsEmit: true);
            }
            else if (export.NamedExports.Count == 0 && IsStarExportClause(export))
            {
                AddRequiredHelper(ref requiredHelpers, "__exportStar", export.Span, requiresCommonJsEmit: true);
            }
            else
            {
                foreach (var specifier in export.NamedExports)
                {
                    // The pinned checker tests the imported (property) name regardless of
                    // export type-only syntax, so `export { type default as X } from` also
                    // requests __importDefault.
                    if (IsDefaultModuleExportName(specifier.LocalName))
                    {
                        AddRequiredHelper(ref requiredHelpers, "__importDefault", specifier.Span, requiresCommonJsEmit: true);
                    }
                }
            }
        }

        if (requiredHelpers is null)
        {
            return;
        }

        if (!string.Equals(
                moduleResolver.GetJavaScriptEmitModuleKind(module.FilePath),
                "commonjs",
                StringComparison.OrdinalIgnoreCase))
        {
            requiredHelpers.RemoveAll(static request => request.RequiresCommonJsEmit);
            if (requiredHelpers.Count == 0)
            {
                return;
            }
        }

        var helpersModule = ResolveExternalHelpersModule(
            module,
            project,
            linkContext,
            moduleResolver,
            helperModuleCache);
        if (helpersModule?.Binder is null)
        {
            // Pinned checker: the first helper request in a file resolves "tslib"; when it
            // cannot be resolved, TS2354 is reported once at that request node and later
            // requests are skipped via the cached unknown module symbol.
            var first = requiredHelpers[0];
            module.Diagnostics.ReportError(
                module.Source,
                first.Span,
                2354,
                DiagnosticMessages.Format(2354, ExternalHelpersModuleName));
            return;
        }

        if (!helpersModule.Syntax.IsExternalModule)
        {
            // Pinned checker.resolveExternalModule reports TS2306 when "tslib" resolves to
            // a source file without an external-module symbol, then skips helper checks.
            var first = requiredHelpers[0];
            module.Diagnostics.ReportError(
                module.Source,
                first.Span,
                2306,
                DiagnosticMessages.Format(2306, helpersModule.FilePath.Replace('\\', '/')));
            return;
        }

        var helperContext = helpersModule.Binder.Context;
        HashSet<string>? reportedHelpers = null;
        foreach (var request in requiredHelpers)
        {
            reportedHelpers ??= new HashSet<string>(StringComparer.Ordinal);
            if (!reportedHelpers.Add(request.Name))
            {
                continue;
            }

            if (!HasExternalHelperExport(helperContext, helpersModule.Binder, request.Name))
            {
                module.Diagnostics.ReportError(
                    module.Source,
                    request.Span,
                    2343,
                    DiagnosticMessages.Format(2343, ExternalHelpersModuleName, request.Name));
            }
        }
    }

    private static void AddRequiredHelper(
        ref List<ExternalHelperRequest>? requiredHelpers,
        string helperName,
        TextSpan span,
        bool requiresCommonJsEmit)
    {
        (requiredHelpers ??= []).Add(new ExternalHelperRequest(helperName, span, requiresCommonJsEmit));
    }

    // Provenance: pinned typescript-go internal/checker/checker.go checkSignatureDeclaration
    // requests ExternalEmitHelpersAwaiter for async functions below ES2017 and
    // ExternalEmitHelpersAsyncGeneratorIncludes for async generators below ES2018.
    private static void CollectAsyncHelperRequests(
        StatementSyntax statement,
        CompilerOptions options,
        ref List<ExternalHelperRequest>? requiredHelpers)
    {
        var targetVersion = options.TargetVersion;
        if (targetVersion < 2018)
        {
            CollectStatementAsyncHelperRequests(statement, targetVersion, inAmbientContext: false, ref requiredHelpers);
        }
    }

    private static void CollectStatementAsyncHelperRequests(
        StatementSyntax statement,
        int targetVersion,
        bool inAmbientContext,
        ref List<ExternalHelperRequest>? requiredHelpers)
    {
        switch (statement)
        {
            case BlockSyntax block:
                foreach (var nested in block.Statements)
                {
                    CollectStatementAsyncHelperRequests(nested, targetVersion, inAmbientContext, ref requiredHelpers);
                }

                break;
            case FunctionDeclarationSyntax functionDeclaration:
                AddAsyncFunctionHelperRequests(
                    functionDeclaration.Modifiers,
                    functionDeclaration.IsGenerator,
                    functionDeclaration.Name.Value.Length > 0
                        ? functionDeclaration.Name.Span
                        : GetFirstTokenSpan(functionDeclaration),
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
                CollectParameterAsyncHelperRequests(
                    functionDeclaration.Parameters,
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
                if (functionDeclaration.Body is { } functionBody)
                {
                    CollectStatementAsyncHelperRequests(functionBody, targetVersion, inAmbientContext, ref requiredHelpers);
                }

                break;
            case ClassDeclarationSyntax classDeclaration
                when !inAmbientContext && (classDeclaration.Modifiers & SyntaxModifiers.Declare) == 0:
                CollectClassHeritageAsyncHelperRequests(
                    classDeclaration.HeritageClauses,
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
                CollectClassMemberAsyncHelperRequests(
                    classDeclaration.Members,
                    targetVersion,
                    inAmbientContext: false,
                    ref requiredHelpers);
                break;
            case VariableStatementSyntax variableStatement:
                foreach (var declaration in variableStatement.DeclarationList.Declarations)
                {
                    CollectNameAsyncHelperRequests(
                        declaration.Name,
                        targetVersion,
                        inAmbientContext,
                        ref requiredHelpers);
                    if (declaration.Initializer is not null)
                    {
                        CollectImmediateAsyncFunctionRequests(
                            declaration.Initializer,
                            targetVersion,
                            inAmbientContext,
                            ref requiredHelpers,
                            GetIdentifierNameSpan(declaration.Name));
                    }
                }

                break;
            case ExpressionStatementSyntax expressionStatement:
                CollectImmediateAsyncFunctionRequests(
                    expressionStatement.Expression,
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
                break;
            case ReturnStatementSyntax { Expression: { } returnExpression }:
                CollectImmediateAsyncFunctionRequests(returnExpression, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case ThrowStatementSyntax throwStatement:
                CollectImmediateAsyncFunctionRequests(throwStatement.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case IfStatementSyntax ifStatement:
                CollectImmediateAsyncFunctionRequests(ifStatement.Condition, targetVersion, inAmbientContext, ref requiredHelpers);
                CollectStatementAsyncHelperRequests(ifStatement.ThenStatement, targetVersion, inAmbientContext, ref requiredHelpers);
                if (ifStatement.ElseStatement is not null)
                {
                    CollectStatementAsyncHelperRequests(ifStatement.ElseStatement, targetVersion, inAmbientContext, ref requiredHelpers);
                }

                break;
            case WhileStatementSyntax whileStatement:
                CollectImmediateAsyncFunctionRequests(whileStatement.Condition, targetVersion, inAmbientContext, ref requiredHelpers);
                CollectStatementAsyncHelperRequests(whileStatement.Statement, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case DoStatementSyntax doStatement:
                CollectStatementAsyncHelperRequests(doStatement.Statement, targetVersion, inAmbientContext, ref requiredHelpers);
                CollectImmediateAsyncFunctionRequests(doStatement.Condition, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case ForStatementSyntax forStatement:
                if (forStatement.InitializerDeclaration is not null)
                {
                    foreach (var declaration in forStatement.InitializerDeclaration.Declarations)
                    {
                        CollectNameAsyncHelperRequests(
                            declaration.Name,
                            targetVersion,
                            inAmbientContext,
                            ref requiredHelpers);
                        if (declaration.Initializer is not null)
                        {
                            CollectImmediateAsyncFunctionRequests(
                                declaration.Initializer,
                                targetVersion,
                                inAmbientContext,
                                ref requiredHelpers,
                                GetIdentifierNameSpan(declaration.Name));
                        }
                    }
                }

                if (forStatement.InitializerExpression is not null)
                {
                    CollectImmediateAsyncFunctionRequests(forStatement.InitializerExpression, targetVersion, inAmbientContext, ref requiredHelpers);
                }

                if (forStatement.Condition is not null)
                {
                    CollectImmediateAsyncFunctionRequests(forStatement.Condition, targetVersion, inAmbientContext, ref requiredHelpers);
                }

                if (forStatement.Incrementor is not null)
                {
                    CollectImmediateAsyncFunctionRequests(forStatement.Incrementor, targetVersion, inAmbientContext, ref requiredHelpers);
                }

                CollectStatementAsyncHelperRequests(forStatement.Statement, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case ForInStatementSyntax forInStatement:
                CollectLoopInitializerAsyncHelperRequests(
                    forInStatement.InitializerDeclaration,
                    forInStatement.InitializerExpression,
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
                CollectImmediateAsyncFunctionRequests(forInStatement.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                CollectStatementAsyncHelperRequests(forInStatement.Statement, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case ForOfStatementSyntax forOfStatement:
                CollectLoopInitializerAsyncHelperRequests(
                    forOfStatement.InitializerDeclaration,
                    forOfStatement.InitializerExpression,
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
                CollectImmediateAsyncFunctionRequests(forOfStatement.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                CollectStatementAsyncHelperRequests(forOfStatement.Statement, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case TryStatementSyntax tryStatement:
                CollectStatementAsyncHelperRequests(tryStatement.TryBlock, targetVersion, inAmbientContext, ref requiredHelpers);
                if (tryStatement.CatchClause is not null)
                {
                    if (tryStatement.CatchClause.VariableDeclaration is { } catchVariable)
                    {
                        CollectNameAsyncHelperRequests(
                            catchVariable.Name,
                            targetVersion,
                            inAmbientContext,
                            ref requiredHelpers);
                        if (catchVariable.Initializer is not null)
                        {
                            CollectImmediateAsyncFunctionRequests(
                                catchVariable.Initializer,
                                targetVersion,
                                inAmbientContext,
                                ref requiredHelpers,
                                GetIdentifierNameSpan(catchVariable.Name));
                        }
                    }

                    CollectStatementAsyncHelperRequests(tryStatement.CatchClause.Block, targetVersion, inAmbientContext, ref requiredHelpers);
                }

                if (tryStatement.FinallyBlock is not null)
                {
                    CollectStatementAsyncHelperRequests(tryStatement.FinallyBlock, targetVersion, inAmbientContext, ref requiredHelpers);
                }

                break;
            case SwitchStatementSyntax switchStatement:
                CollectImmediateAsyncFunctionRequests(switchStatement.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                foreach (var clause in switchStatement.Clauses)
                {
                    if (clause is CaseClauseSyntax caseClause)
                    {
                        CollectImmediateAsyncFunctionRequests(caseClause.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                    }

                    foreach (var child in clause.Statements)
                    {
                        CollectStatementAsyncHelperRequests(child, targetVersion, inAmbientContext, ref requiredHelpers);
                    }
                }

                break;
            case WithStatementSyntax withStatement:
                CollectImmediateAsyncFunctionRequests(withStatement.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                CollectStatementAsyncHelperRequests(withStatement.Statement, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case LabeledStatementSyntax labeledStatement:
                CollectStatementAsyncHelperRequests(labeledStatement.Statement, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case ExportAssignmentSyntax exportAssignment:
                CollectImmediateAsyncFunctionRequests(
                    exportAssignment.Expression,
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
                break;
            case EnumDeclarationSyntax enumDeclaration:
                foreach (var member in enumDeclaration.Members)
                {
                    CollectNameAsyncHelperRequests(
                        member.Name,
                        targetVersion,
                        inAmbientContext,
                        ref requiredHelpers);
                    if (member.Initializer is not null)
                    {
                        CollectImmediateAsyncFunctionRequests(
                            member.Initializer,
                            targetVersion,
                            inAmbientContext,
                            ref requiredHelpers);
                    }
                }

                break;
            case ModuleDeclarationSyntax moduleDeclaration
                when !inAmbientContext &&
                     (moduleDeclaration.Modifiers & SyntaxModifiers.Declare) == 0 &&
                     moduleDeclaration.Name is not LiteralExpressionSyntax:
                if (moduleDeclaration.ModuleBlock is { } moduleBlock)
                {
                    foreach (var nested in moduleBlock.Statements)
                    {
                        CollectStatementAsyncHelperRequests(nested, targetVersion, inAmbientContext, ref requiredHelpers);
                    }
                }
                else if (moduleDeclaration.Body is StatementSyntax nestedDeclaration)
                {
                    CollectStatementAsyncHelperRequests(nestedDeclaration, targetVersion, inAmbientContext, ref requiredHelpers);
                }

                break;
        }
    }

    private static void CollectLoopInitializerAsyncHelperRequests(
        VariableDeclarationListSyntax? initializerDeclaration,
        ExpressionSyntax? initializerExpression,
        int targetVersion,
        bool inAmbientContext,
        ref List<ExternalHelperRequest>? requiredHelpers)
    {
        if (initializerDeclaration is not null)
        {
            foreach (var declaration in initializerDeclaration.Declarations)
            {
                CollectNameAsyncHelperRequests(
                    declaration.Name,
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
                if (declaration.Initializer is not null)
                {
                    CollectImmediateAsyncFunctionRequests(
                        declaration.Initializer,
                        targetVersion,
                        inAmbientContext,
                        ref requiredHelpers,
                        GetIdentifierNameSpan(declaration.Name));
                }
            }
        }

        if (initializerExpression is not null)
        {
            CollectImmediateAsyncFunctionRequests(
                initializerExpression,
                targetVersion,
                inAmbientContext,
                ref requiredHelpers);
        }
    }

    private static void CollectClassHeritageAsyncHelperRequests(
        IReadOnlyList<HeritageClauseSyntax> heritageClauses,
        int targetVersion,
        bool inAmbientContext,
        ref List<ExternalHelperRequest>? requiredHelpers)
    {
        foreach (var clause in heritageClauses)
        {
            foreach (var heritageType in clause.Types)
            {
                CollectImmediateAsyncFunctionRequests(
                    heritageType.Expression,
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
            }
        }
    }

    private static void CollectClassMemberAsyncHelperRequests(
        IReadOnlyList<ClassElementSyntax> members,
        int targetVersion,
        bool inAmbientContext,
        ref List<ExternalHelperRequest>? requiredHelpers)
    {
        foreach (var member in members)
        {
            switch (member)
            {
                case ConstructorDeclarationSyntax constructor:
                    CollectParameterAsyncHelperRequests(
                        constructor.Parameters,
                        targetVersion,
                        inAmbientContext,
                        ref requiredHelpers);
                    if (constructor.Body is { } constructorBody)
                    {
                        CollectStatementAsyncHelperRequests(constructorBody, targetVersion, inAmbientContext, ref requiredHelpers);
                    }

                    break;
                case MethodDeclarationSyntax method:
                    CollectNameAsyncHelperRequests(
                        method.Name,
                        targetVersion,
                        inAmbientContext,
                        ref requiredHelpers);
                    AddAsyncFunctionHelperRequests(
                        method.Modifiers,
                        method.IsGenerator,
                        method.Name.Span,
                        targetVersion,
                        inAmbientContext,
                        ref requiredHelpers);
                    CollectParameterAsyncHelperRequests(
                        method.Parameters,
                        targetVersion,
                        inAmbientContext,
                        ref requiredHelpers);
                    if (method.Body is { } methodBody)
                    {
                        CollectStatementAsyncHelperRequests(methodBody, targetVersion, inAmbientContext, ref requiredHelpers);
                    }

                    break;
                case GetAccessorDeclarationSyntax getAccessor:
                    CollectNameAsyncHelperRequests(
                        getAccessor.Name,
                        targetVersion,
                        inAmbientContext,
                        ref requiredHelpers);
                    CollectParameterAsyncHelperRequests(
                        getAccessor.Parameters,
                        targetVersion,
                        inAmbientContext,
                        ref requiredHelpers);
                    if (getAccessor.Body is { } getAccessorBody)
                    {
                        CollectStatementAsyncHelperRequests(getAccessorBody, targetVersion, inAmbientContext, ref requiredHelpers);
                    }

                    break;
                case SetAccessorDeclarationSyntax setAccessor:
                    CollectNameAsyncHelperRequests(
                        setAccessor.Name,
                        targetVersion,
                        inAmbientContext,
                        ref requiredHelpers);
                    CollectParameterAsyncHelperRequests(
                        setAccessor.Parameters,
                        targetVersion,
                        inAmbientContext,
                        ref requiredHelpers);
                    if (setAccessor.Body is { } setAccessorBody)
                    {
                        CollectStatementAsyncHelperRequests(setAccessorBody, targetVersion, inAmbientContext, ref requiredHelpers);
                    }

                    break;
                case PropertyDeclarationSyntax propertyDeclaration:
                    CollectNameAsyncHelperRequests(
                        propertyDeclaration.Name,
                        targetVersion,
                        inAmbientContext,
                        ref requiredHelpers);
                    if (propertyDeclaration.Initializer is { } initializer)
                    {
                        CollectImmediateAsyncFunctionRequests(initializer, targetVersion, inAmbientContext, ref requiredHelpers);
                    }

                    break;
                case ClassStaticBlockDeclarationSyntax staticBlock:
                    CollectStatementAsyncHelperRequests(staticBlock.Body, targetVersion, inAmbientContext, ref requiredHelpers);
                    break;
            }
        }
    }

    private static void CollectParameterAsyncHelperRequests(
        IReadOnlyList<ParameterSyntax> parameters,
        int targetVersion,
        bool inAmbientContext,
        ref List<ExternalHelperRequest>? requiredHelpers)
    {
        foreach (var parameter in parameters)
        {
            CollectNameAsyncHelperRequests(
                parameter.Name,
                targetVersion,
                inAmbientContext,
                ref requiredHelpers);
            if (parameter.Initializer is { } initializer)
            {
                CollectImmediateAsyncFunctionRequests(
                    initializer,
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
            }
        }
    }

    private static void CollectNameAsyncHelperRequests(
        NameSyntax name,
        int targetVersion,
        bool inAmbientContext,
        ref List<ExternalHelperRequest>? requiredHelpers)
    {
        switch (name)
        {
            case ComputedPropertyNameSyntax computedName:
                CollectImmediateAsyncFunctionRequests(
                    computedName.Expression,
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
                break;
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    CollectBindingElementAsyncHelperRequests(
                        element,
                        targetVersion,
                        inAmbientContext,
                        ref requiredHelpers);
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    CollectBindingElementAsyncHelperRequests(
                        element,
                        targetVersion,
                        inAmbientContext,
                        ref requiredHelpers);
                }

                break;
        }
    }

    private static void CollectBindingElementAsyncHelperRequests(
        BindingElementSyntax element,
        int targetVersion,
        bool inAmbientContext,
        ref List<ExternalHelperRequest>? requiredHelpers)
    {
        if (element.PropertyName is not null)
        {
            CollectNameAsyncHelperRequests(
                element.PropertyName,
                targetVersion,
                inAmbientContext,
                ref requiredHelpers);
        }

        CollectNameAsyncHelperRequests(
            element.Name,
            targetVersion,
            inAmbientContext,
            ref requiredHelpers);
        if (element.Initializer is not null)
        {
            CollectImmediateAsyncFunctionRequests(
                element.Initializer,
                targetVersion,
                inAmbientContext,
                ref requiredHelpers,
                element.Name.Span);
        }
    }

    private static void CollectImmediateAsyncFunctionRequests(
        ExpressionSyntax expression,
        int targetVersion,
        bool inAmbientContext,
        ref List<ExternalHelperRequest>? requiredHelpers,
        TextSpan? assignedNameSpan = null)
    {
        var useAssignedName = assignedNameSpan.HasValue;
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            useAssignedName = false;
            expression = parenthesized.Expression;
        }

        switch (expression)
        {
            case ArrowFunctionSyntax arrow:
                AddAsyncFunctionHelperRequests(
                    arrow.Modifiers,
                    isGenerator: false,
                    GetFirstTokenSpan(arrow),
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
                CollectParameterAsyncHelperRequests(
                    arrow.Parameters,
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
                if (arrow.Body is BlockSyntax arrowBlock)
                {
                    CollectStatementAsyncHelperRequests(arrowBlock, targetVersion, inAmbientContext, ref requiredHelpers);
                }
                else
                {
                    CollectImmediateAsyncFunctionRequests((ExpressionSyntax)arrow.Body, targetVersion, inAmbientContext, ref requiredHelpers);
                }

                break;
            case FunctionExpressionSyntax functionExpression:
                var declaration = functionExpression.Declaration;
                AddAsyncFunctionHelperRequests(
                    declaration.Modifiers,
                    declaration.IsGenerator,
                    declaration.Name.Value.Length > 0
                        ? declaration.Name.Span
                        : useAssignedName
                            ? assignedNameSpan!.Value
                            : GetFirstTokenSpan(functionExpression),
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
                CollectParameterAsyncHelperRequests(
                    declaration.Parameters,
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
                if (declaration.Body is { } functionBody)
                {
                    CollectStatementAsyncHelperRequests(functionBody, targetVersion, inAmbientContext, ref requiredHelpers);
                }

                break;
            case ClassExpressionSyntax classExpression:
                CollectClassHeritageAsyncHelperRequests(
                    classExpression.HeritageClauses,
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
                CollectClassMemberAsyncHelperRequests(
                    classExpression.Members,
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
                break;
            case CallExpressionSyntax call:
                CollectImmediateAsyncFunctionRequests(call.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                foreach (var argument in call.Arguments)
                {
                    CollectImmediateAsyncFunctionRequests(argument, targetVersion, inAmbientContext, ref requiredHelpers);
                }

                break;
            case NewExpressionSyntax newExpression:
                CollectImmediateAsyncFunctionRequests(newExpression.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                foreach (var argument in newExpression.Arguments)
                {
                    CollectImmediateAsyncFunctionRequests(argument, targetVersion, inAmbientContext, ref requiredHelpers);
                }

                break;
            case ArrayLiteralExpressionSyntax arrayLiteral:
                foreach (var element in arrayLiteral.Elements)
                {
                    CollectImmediateAsyncFunctionRequests(element, targetVersion, inAmbientContext, ref requiredHelpers);
                }

                break;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax assignment:
                            CollectNameAsyncHelperRequests(
                                assignment.Name,
                                targetVersion,
                                inAmbientContext,
                                ref requiredHelpers);
                            CollectImmediateAsyncFunctionRequests(
                                assignment.Initializer,
                                targetVersion,
                                inAmbientContext,
                                ref requiredHelpers,
                                assignment.Name.Span);
                            break;
                        case ShorthandPropertyAssignmentSyntax { Initializer: { } initializer }:
                            CollectImmediateAsyncFunctionRequests(initializer, targetVersion, inAmbientContext, ref requiredHelpers);
                            break;
                        case SpreadAssignmentSyntax spread:
                            CollectImmediateAsyncFunctionRequests(spread.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                            break;
                        case MethodDeclarationSyntax method:
                            CollectNameAsyncHelperRequests(
                                method.Name,
                                targetVersion,
                                inAmbientContext,
                                ref requiredHelpers);
                            AddAsyncFunctionHelperRequests(
                                method.Modifiers,
                                method.IsGenerator,
                                method.Name.Span,
                                targetVersion,
                                inAmbientContext,
                                ref requiredHelpers);
                            CollectParameterAsyncHelperRequests(
                                method.Parameters,
                                targetVersion,
                                inAmbientContext,
                                ref requiredHelpers);
                            if (method.Body is { } methodBody)
                            {
                                CollectStatementAsyncHelperRequests(methodBody, targetVersion, inAmbientContext, ref requiredHelpers);
                            }

                            break;
                    }
                }

                break;
            case BinaryExpressionSyntax binary:
                CollectImmediateAsyncFunctionRequests(binary.Left, targetVersion, inAmbientContext, ref requiredHelpers);
                CollectImmediateAsyncFunctionRequests(
                    binary.Right,
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers,
                    GetAssignedNameSpan(binary.Left));
                break;
            case AssignmentExpressionSyntax assignment:
                CollectImmediateAsyncFunctionRequests(assignment.Left, targetVersion, inAmbientContext, ref requiredHelpers);
                CollectImmediateAsyncFunctionRequests(
                    assignment.Right,
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers,
                    GetAssignedNameSpan(assignment.Left));
                break;
            case ConditionalExpressionSyntax conditional:
                CollectImmediateAsyncFunctionRequests(conditional.Condition, targetVersion, inAmbientContext, ref requiredHelpers);
                CollectImmediateAsyncFunctionRequests(conditional.WhenTrue, targetVersion, inAmbientContext, ref requiredHelpers);
                CollectImmediateAsyncFunctionRequests(conditional.WhenFalse, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case PropertyAccessExpressionSyntax access:
                CollectImmediateAsyncFunctionRequests(access.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case ElementAccessExpressionSyntax elementAccess:
                CollectImmediateAsyncFunctionRequests(elementAccess.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                CollectImmediateAsyncFunctionRequests(elementAccess.ArgumentExpression, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case PrefixUnaryExpressionSyntax prefix:
                CollectImmediateAsyncFunctionRequests(prefix.Operand, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case PostfixUnaryExpressionSyntax postfix:
                CollectImmediateAsyncFunctionRequests(postfix.Operand, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case SpreadElementSyntax spreadElement:
                CollectImmediateAsyncFunctionRequests(spreadElement.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case AsExpressionSyntax asExpression:
                CollectImmediateAsyncFunctionRequests(asExpression.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case TypeAssertionExpressionSyntax typeAssertion:
                CollectImmediateAsyncFunctionRequests(typeAssertion.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case NonNullExpressionSyntax nonNull:
                CollectImmediateAsyncFunctionRequests(nonNull.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case InstantiationExpressionSyntax instantiation:
                CollectImmediateAsyncFunctionRequests(instantiation.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case YieldExpressionSyntax { Expression: { } yieldedExpression }:
                CollectImmediateAsyncFunctionRequests(yieldedExpression, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case ComputedPropertyNameSyntax computedName:
                CollectImmediateAsyncFunctionRequests(computedName.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case JsxExpressionSyntax { Expression: { } jsxExpression }:
                CollectImmediateAsyncFunctionRequests(jsxExpression, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case JsxOpeningElementSyntax jsxOpening:
                CollectImmediateAsyncFunctionRequests(jsxOpening.TagName, targetVersion, inAmbientContext, ref requiredHelpers);
                CollectImmediateAsyncFunctionRequests(jsxOpening.Attributes, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case JsxSelfClosingElementSyntax jsxSelfClosing:
                CollectImmediateAsyncFunctionRequests(jsxSelfClosing.TagName, targetVersion, inAmbientContext, ref requiredHelpers);
                CollectImmediateAsyncFunctionRequests(jsxSelfClosing.Attributes, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case JsxClosingElementSyntax jsxClosing:
                CollectImmediateAsyncFunctionRequests(jsxClosing.TagName, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case JsxAttributesSyntax jsxAttributes:
                foreach (var attribute in jsxAttributes.Properties)
                {
                    switch (attribute)
                    {
                        case JsxAttributeSyntax { Initializer: { } initializer }:
                            CollectImmediateAsyncFunctionRequests(initializer, targetVersion, inAmbientContext, ref requiredHelpers);
                            break;
                        case JsxSpreadAttributeSyntax spreadAttribute:
                            CollectImmediateAsyncFunctionRequests(spreadAttribute.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                            break;
                    }
                }

                break;
            case JsxElementSyntax jsxElement:
                CollectImmediateAsyncFunctionRequests(jsxElement.OpeningElement, targetVersion, inAmbientContext, ref requiredHelpers);
                foreach (var child in jsxElement.Children)
                {
                    CollectImmediateAsyncFunctionRequests(child, targetVersion, inAmbientContext, ref requiredHelpers);
                }

                CollectImmediateAsyncFunctionRequests(jsxElement.ClosingElement, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
            case JsxFragmentSyntax jsxFragment:
                foreach (var child in jsxFragment.Children)
                {
                    CollectImmediateAsyncFunctionRequests(child, targetVersion, inAmbientContext, ref requiredHelpers);
                }

                break;
            case TemplateExpressionSyntax template:
                foreach (var span in template.Spans)
                {
                    CollectImmediateAsyncFunctionRequests(span.Expression, targetVersion, inAmbientContext, ref requiredHelpers);
                }

                break;
            case TaggedTemplateExpressionSyntax tagged:
                CollectImmediateAsyncFunctionRequests(tagged.Tag, targetVersion, inAmbientContext, ref requiredHelpers);
                CollectImmediateAsyncFunctionRequests(tagged.Template, targetVersion, inAmbientContext, ref requiredHelpers);
                break;
        }
    }

    private static void AddAsyncFunctionHelperRequests(
        SyntaxModifiers modifiers,
        bool isGenerator,
        TextSpan span,
        int targetVersion,
        bool inAmbientContext,
        ref List<ExternalHelperRequest>? requiredHelpers)
    {
        if (inAmbientContext ||
            (modifiers & SyntaxModifiers.Declare) != 0 ||
            (modifiers & SyntaxModifiers.Async) == 0)
        {
            return;
        }

        if (isGenerator)
        {
            if (targetVersion < 2018)
            {
                AddRequiredHelper(ref requiredHelpers, "__await", span, requiresCommonJsEmit: false);
                AddRequiredHelper(ref requiredHelpers, "__asyncGenerator", span, requiresCommonJsEmit: false);
            }

            return;
        }

        if (targetVersion < 2017)
        {
            AddRequiredHelper(ref requiredHelpers, "__awaiter", span, requiresCommonJsEmit: false);
        }
    }

    private static TextSpan GetFirstTokenSpan(SyntaxNode node)
    {
        var scanner = new Scanner(node.Source, new DiagnosticBag(), node.Span.Start);
        scanner.NextToken();
        return scanner.Token.Span.Length > 0 ? scanner.Token.Span : node.Span;
    }

    private static TextSpan? GetIdentifierNameSpan(NameSyntax name) =>
        name is IdentifierNameSyntax ? name.Span : null;

    private static TextSpan? GetAssignedNameSpan(ExpressionSyntax left) => left switch
    {
        IdentifierExpressionSyntax identifier => identifier.Span,
        PropertyAccessExpressionSyntax propertyAccess => propertyAccess.Name.Span,
        ElementAccessExpressionSyntax elementAccess
            when UnwrapParenthesesExpression(elementAccess.ArgumentExpression) is LiteralExpressionSyntax literal &&
                 literal.Kind is SyntaxKind.StringLiteralExpression or
                     SyntaxKind.NoSubstitutionTemplateLiteral or
                     SyntaxKind.NumericLiteralExpression => literal.Span,
        _ => null,
    };

    private static ExpressionSyntax UnwrapParenthesesExpression(ExpressionSyntax expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }

        return expression;
    }

    private static SourceModule? ResolveExternalHelpersModule(
        SourceModule importingModule,
        CompilerProject project,
        ModuleLinkContext linkContext,
        ModuleResolver moduleResolver,
        Dictionary<string, SourceModule?>? helperModuleCache)
    {
        // Pinned checker.resolveExternalModule checks ambient modules before file resolution.
        if (linkContext.GetAmbientModule(ExternalHelpersModuleName) is { } ambient)
        {
            return ambient;
        }

        var resolved = moduleResolver.Resolve(importingModule.FilePath, ExternalHelpersModuleName);
        if (resolved is null)
        {
            return null;
        }

        if (linkContext.GetModule(resolved.FilePath) is { } target)
        {
            if (!target.Syntax.IsExternalModule &&
                linkContext.GetAmbientModule(ExternalHelpersModuleName) is { } resolvedAmbient)
            {
                return resolvedAmbient;
            }

            return target;
        }

        if (helperModuleCache is not null &&
            helperModuleCache.TryGetValue(resolved.FilePath, out var cached))
        {
            return cached;
        }

        // ModuleGraph follows syntax imports only. The pinned program adds a synthetic
        // `import "tslib"` for ImportHelpers, so load the resolved helper module and its
        // re-export graph on demand when it is not already part of the main graph.
        SourceModule? helperModule = null;
        if (!resolved.IsJsonFile)
        {
            var helperDirectory = Path.GetDirectoryName(resolved.FilePath) ?? project.Directory;
            var helperProject = new CompilerProject
            {
                ConfigPath = Path.Combine(helperDirectory, "tsconfig.json"),
                Directory = helperDirectory,
                Options = project.Options,
                SourceFiles = [resolved.FilePath],
            };
            var helperGraph = ModuleGraph.Build(helperProject, moduleResolver);
            helperGraph.Context.BindModules(libraries: null);
            helperModule = helperGraph.Context.GetAmbientModule(ExternalHelpersModuleName) ??
                           helperGraph.Context.GetModule(resolved.FilePath);
        }

        if (helperModuleCache is not null)
        {
            helperModuleCache[resolved.FilePath] = helperModule;
        }

        return helperModule;
    }

    private static bool HasExternalHelperExport(
        ModuleLinkContext linkContext,
        ModuleBinder helpersModule,
        string helperName)
    {
        var lookup = linkContext.LookupExport(helpersModule, helperName);
        if (lookup.Status != ExportLookupStatus.Found || lookup.Binding is not { } binding)
        {
            return false;
        }

        // Pinned checker uses getSymbol(getExportsOfModule(helpers), name, SymbolFlagsValue)
        // and resolveSymbol. Export type-only modifiers do not remove an alias target's value
        // meaning, so binding.IsTypeOnly is intentionally not consulted here.
        return HasValueMeaning(
            linkContext,
            binding,
            new HashSet<ImportedValueSymbol>(ReferenceEqualityComparer.Instance));
    }

    private static bool HasValueMeaning(
        ModuleLinkContext linkContext,
        ExportBinding binding,
        HashSet<ImportedValueSymbol> visitedAliases)
    {
        switch (binding.ValueSymbol)
        {
            case null:
                return false;
            case NamespaceValueSymbol:
                return true;
            case ImportedValueSymbol imported:
                if (imported.Target is null ||
                    imported.UseNodeCjsDefaultWrapper ||
                    imported.UseSyntheticDefault)
                {
                    // Unresolved/synthetic aliases are value-capable in the pinned checker;
                    // treating them as present avoids cascading helper diagnostics.
                    return true;
                }

                if (!visitedAliases.Add(imported))
                {
                    return true;
                }

                var targetLookup = linkContext.LookupExport(imported.Target, imported.ExportName);
                if (targetLookup.Status != ExportLookupStatus.Found ||
                    targetLookup.Binding is null)
                {
                    // checker.getSymbol treats unresolved alias targets as SymbolFlags.All.
                    return true;
                }

                return HasValueMeaning(linkContext, targetLookup.Binding, visitedAliases);
            default:
                var flags = SymbolFlagsAdapter.GetFlags(binding.ValueSymbol);
                if (flags.IsNone())
                {
                    // Synthetic values without declaration metadata (for example export=
                    // projections or default export expressions) retain value meaning.
                    return true;
                }

                return flags.IsValue();
        }
    }

    private static bool IsDefaultModuleExportName(NameSyntax name)
    {
        var value = name.Value;
        if (name is LiteralNameSyntax)
        {
            value = ModuleGraph.Unquote(value);
        }

        return string.Equals(value, "default", StringComparison.Ordinal);
    }

    private static bool IsStarExportClause(ExportDeclarationSyntax export)
    {
        // ExportDeclarationSyntax does not retain a flag distinguishing `export * from`
        // from an empty named clause `export {} from`; both have zero NamedExports.
        // Re-scan the leading tokens (`export`, optional `type`, then `*` or `{`).
        var scanner = new Scanner(export.Source, new DiagnosticBag(), export.Span.Start);
        scanner.NextToken();
        scanner.NextToken();
        if (scanner.Token.Kind == SyntaxKind.TypeKeyword)
        {
            scanner.NextToken();
        }

        return scanner.Token.Kind == SyntaxKind.AsteriskToken;
    }
}
