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
                if (functionDeclaration.Body is { } functionBody)
                {
                    CollectStatementAsyncHelperRequests(functionBody, targetVersion, inAmbientContext, ref requiredHelpers);
                }

                break;
            case ClassDeclarationSyntax classDeclaration
                when !inAmbientContext && (classDeclaration.Modifiers & SyntaxModifiers.Declare) == 0:
                CollectClassMemberAsyncHelperRequests(
                    classDeclaration.Members,
                    targetVersion,
                    inAmbientContext: false,
                    ref requiredHelpers);
                break;
            case VariableStatementSyntax variableStatement:
                foreach (var declaration in variableStatement.DeclarationList.Declarations)
                {
                    if (declaration.Initializer is not null)
                    {
                        CollectImmediateAsyncFunctionRequests(
                            declaration.Initializer,
                            targetVersion,
                            inAmbientContext,
                            ref requiredHelpers);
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
            case ExportAssignmentSyntax exportAssignment:
                CollectImmediateAsyncFunctionRequests(
                    exportAssignment.Expression,
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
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

                break;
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
                case MethodDeclarationSyntax method:
                    AddAsyncFunctionHelperRequests(
                        method.Modifiers,
                        method.IsGenerator,
                        method.Name.Span,
                        targetVersion,
                        inAmbientContext,
                        ref requiredHelpers);
                    if (method.Body is { } methodBody)
                    {
                        CollectStatementAsyncHelperRequests(methodBody, targetVersion, inAmbientContext, ref requiredHelpers);
                    }

                    break;
                case PropertyDeclarationSyntax { Initializer: { } initializer }:
                    CollectImmediateAsyncFunctionRequests(initializer, targetVersion, inAmbientContext, ref requiredHelpers);
                    break;
                case ClassStaticBlockDeclarationSyntax staticBlock:
                    CollectStatementAsyncHelperRequests(staticBlock.Body, targetVersion, inAmbientContext, ref requiredHelpers);
                    break;
            }
        }
    }

    private static void CollectImmediateAsyncFunctionRequests(
        ExpressionSyntax expression,
        int targetVersion,
        bool inAmbientContext,
        ref List<ExternalHelperRequest>? requiredHelpers)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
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
                break;
            case FunctionExpressionSyntax functionExpression:
                var declaration = functionExpression.Declaration;
                AddAsyncFunctionHelperRequests(
                    declaration.Modifiers,
                    declaration.IsGenerator,
                    declaration.Name.Value.Length > 0
                        ? declaration.Name.Span
                        : GetFirstTokenSpan(functionExpression),
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
                break;
            case ClassExpressionSyntax classExpression:
                CollectClassMemberAsyncHelperRequests(
                    classExpression.Members,
                    targetVersion,
                    inAmbientContext,
                    ref requiredHelpers);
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
