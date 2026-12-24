using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Semantic;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Compilation;

public sealed partial class Compiler
{
    private const string ExternalHelpersModuleName = "tslib";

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

        List<(string Name, TextSpan Span)>? requiredHelpers = null;
        foreach (var statement in module.Syntax.Statements)
        {
            if (statement is not ExportDeclarationSyntax { ModuleSpecifier: not null } export)
            {
                continue;
            }

            if (export.NamespaceExport is not null)
            {
                AddRequiredHelper(ref requiredHelpers, "__importStar", export.Span);
            }
            else if (export.NamedExports.Count == 0 && IsStarExportClause(export))
            {
                AddRequiredHelper(ref requiredHelpers, "__exportStar", export.Span);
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
                        AddRequiredHelper(ref requiredHelpers, "__importDefault", specifier.Span);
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
            return;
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
        foreach (var (helperName, span) in requiredHelpers)
        {
            reportedHelpers ??= new HashSet<string>(StringComparer.Ordinal);
            if (!reportedHelpers.Add(helperName))
            {
                continue;
            }

            if (!HasExternalHelperExport(helperContext, helpersModule.Binder, helperName))
            {
                module.Diagnostics.ReportError(
                    module.Source,
                    span,
                    2343,
                    DiagnosticMessages.Format(2343, ExternalHelpersModuleName, helperName));
            }
        }
    }

    private static void AddRequiredHelper(
        ref List<(string Name, TextSpan Span)>? requiredHelpers,
        string helperName,
        TextSpan span)
    {
        (requiredHelpers ??= []).Add((helperName, span));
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
