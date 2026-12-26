using TypeScriptCS.Syntax;
using TypeScriptCS.StringUtil;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Emit.SourceMap;
using TypeScriptCS.Semantic;
using System.Text;

namespace TypeScriptCS.Emit;

public sealed partial class JavaScriptEmitter
{
    private sealed record CjsExportName(string Text, bool IsStringLiteral);

    private sealed record CjsImportValue(string LocalName, NameSyntax ImportedName, string Replacement, bool IsDefaultReference);

    private sealed record CjsAttachedExport(string ExportName, bool ExportNameIsStringLiteral, string? SimpleExpression, string? GetterExpression);

    private sealed class CjsImportInfo
    {
        public required ImportDeclarationSyntax Import { get; init; }

        public bool IsSideEffect { get; init; }

        public string? ModuleTempName { get; set; }

        public EmitHelperKind? HelperKind { get; set; }

        public string? NamespaceLocal { get; set; }

        public bool NamespaceIsDirectConst { get; set; }

        public string? DefaultLocal { get; set; }

        public List<CjsImportValue> NamedValues { get; } = [];

        public Dictionary<string, List<CjsExportName>> ExportAliasesByBinding { get; } = new(StringComparer.Ordinal);
    }

    private sealed class CjsReexportInfo
    {
        public required ExportDeclarationSyntax Declaration { get; init; }

        public string? ModuleTempName { get; set; }

        public List<ExportSpecifierSyntax> ValueSpecifiers { get; } = [];
    }

    private sealed class CjsModulePlan
    {
        public bool IsActive { get; init; }

        public bool HasExportEquals { get; set; }

        public ExpressionSyntax? ExportEqualsExpression { get; set; }

        public ExportAssignmentSyntax? ExportEqualsAssignment { get; set; }

        public List<CjsExportName> ExportedNames { get; } = [];

        public HashSet<string> ExportedNameSet { get; } = new(StringComparer.Ordinal);

        public List<(CjsExportName ExportName, string LocalName)> ExportedFunctions { get; } = [];

        public Dictionary<ImportDeclarationSyntax, CjsImportInfo> Imports { get; } = [];

        public Dictionary<SyntaxNode, List<CjsAttachedExport>> AttachedExports { get; } = [];

        public Dictionary<string, string> IdentifierReplacements { get; } = new(StringComparer.Ordinal);

        public Dictionary<VariableStatementSyntax, HashSet<string>> DirectExportedVariables { get; } = [];

        public Dictionary<ClassDeclarationSyntax, string> GeneratedClassNames { get; } = [];

        public HashSet<ClassDeclarationSyntax> EmittedLegacyClassExports { get; } = [];

        public Dictionary<FunctionDeclarationSyntax, string> GeneratedFunctionNames { get; } = [];

        public Dictionary<StatementSyntax, CjsReexportInfo> Reexports { get; } = [];

        public HashSet<StatementSyntax> SkipStatements { get; } = [];

        public Dictionary<ImportEqualsDeclarationSyntax, bool> ExportImportEquals { get; } = [];
    }

    private sealed class CjsBindingRecord
    {
        public required string LocalName { get; init; }

        public required SyntaxKind Kind { get; init; }

        public VariableDeclarationSyntax? VariableDeclaration { get; init; }

        public ClassDeclarationSyntax? ClassDeclaration { get; init; }

        public FunctionDeclarationSyntax? FunctionDeclaration { get; init; }
    }

    private CjsModulePlan? _cjsPlan;
    private readonly IReadOnlySet<ExportSpecifierSyntax>? _runtimeExportSpecifiers;
    private readonly bool _semanticElisionSuppressed;
    private bool _emittedEsmModuleIndicator;
    private HashSet<string>? _valueImportUsageNames;
    private Stack<HashSet<string>>? _cjsShadowScopes;
    private Dictionary<string, CjsBindingRecord>? _cjsBindings;

    /// <summary>
    /// Compilation passes the module binder's resolved runtime-export specifiers through the
    /// semantic model. Direct emitter callers leave this null and keep syntactic elision.
    /// </summary>
    public JavaScriptEmitter(JavaScriptEmitOptions options, SemanticModel semantics)
        : this(options)
    {
        ArgumentNullException.ThrowIfNull(semantics);
        _runtimeExportSpecifiers = semantics.RuntimeExportSpecifiers;
        _semanticTypes = semantics.Types;
        // Provenance: pinned typescript-go's checker leaves the runtime export set null under
        // verbatimModuleSyntax (and when a source is unlinked, parse-only, or JavaScript).
        // Compilation mirrors verbatimModuleSyntax (via isolatedModules) into
        // PreserveConstEnums, so pairing the two identifies the syntactic-clause mode even when
        // a syntax error downgraded the module to a parse-only semantic model. In that mode the
        // emitter keeps syntactically non-type-only clauses, retaining an all-type named clause
        // as an empty `{}` import/export so the module side effect stays observable.
        _semanticElisionSuppressed = semantics.RuntimeExportSpecifiers is null && options.PreserveConstEnums;
    }

    private void PrepareCommonJsModule(SourceFileSyntax sourceFile)
    {
        _cjsPlan = null;
        if (!_isCommonJs || !sourceFile.IsExternalModule)
        {
            return;
        }

        var plan = new CjsModulePlan { IsActive = true };
        _cjsPlan = plan;
        var cjsBindings = _cjsBindings ??= new Dictionary<string, CjsBindingRecord>(StringComparer.Ordinal);
        cjsBindings.Clear();
        var importBindingToInfo = new Dictionary<string, (ImportDeclarationSyntax Import, string BindingKey)>(StringComparer.Ordinal);

        foreach (var statement in sourceFile.Statements)
        {
            switch (statement)
            {
                case FunctionDeclarationSyntax function when function.Name.Span.Length > 0:
                    cjsBindings[function.Name.Value] = new CjsBindingRecord
                    {
                        LocalName = function.Name.Value,
                        Kind = SyntaxKind.FunctionDeclaration,
                        FunctionDeclaration = function,
                    };
                    break;
                case ClassDeclarationSyntax classDeclaration when classDeclaration.Name is not null:
                    cjsBindings[classDeclaration.Name.Value] = new CjsBindingRecord
                    {
                        LocalName = classDeclaration.Name.Value,
                        Kind = SyntaxKind.ClassDeclaration,
                        ClassDeclaration = classDeclaration,
                    };
                    break;
                case VariableStatementSyntax variable:
                    foreach (var declaration in variable.DeclarationList.Declarations)
                    {
                        if (declaration.Name is IdentifierNameSyntax identifier)
                        {
                            cjsBindings[identifier.Value] = new CjsBindingRecord
                            {
                                LocalName = identifier.Value,
                                Kind = SyntaxKind.VariableDeclaration,
                                VariableDeclaration = declaration,
                            };
                        }
                    }

                    break;
            }
        }

        var usedImportNames = GetValueIdentifierNamesOutsideImports(sourceFile);
        if (_options.ExperimentalDecorators && _options.EmitDecoratorMetadata)
        {
            AddDecoratorMetadataImportReferences(sourceFile, usedImportNames);
        }
        var allowUnusedImportElision = !_jsxAutomaticMode && !HasConfiguredJsxValueReferences();
        PrepareCommonJsExternalHelpersModuleName(sourceFile, usedImportNames, allowUnusedImportElision);
        foreach (var statement in sourceFile.Statements)
        {
            if (statement is not ImportDeclarationSyntax import || IsTypeOnlyImport(import))
            {
                continue;
            }

            var syntacticNamedValues = import.NamedImports.Where(static specifier => !specifier.IsTypeOnly).ToArray();
            var hasDefault = import.DefaultImport is not null;
            var hasNamespace = import.NamespaceImport is not null;
            if (!hasDefault && !hasNamespace && syntacticNamedValues.Length == 0)
            {
                plan.Imports[import] = new CjsImportInfo { Import = import, IsSideEffect = true };
                continue;
            }

            var keepDefault = hasDefault &&
                (!allowUnusedImportElision || usedImportNames.Contains(import.DefaultImport!.Value));
            var keepNamespace = hasNamespace &&
                (!allowUnusedImportElision || usedImportNames.Contains(import.NamespaceImport!.Value));
            var namedValues = allowUnusedImportElision
                ? syntacticNamedValues.Where(specifier => usedImportNames.Contains(specifier.LocalName.Value)).ToArray()
                : syntacticNamedValues;
            if (!keepDefault && !keepNamespace && namedValues.Length == 0)
            {
                continue;
            }

            var info = new CjsImportInfo { Import = import };
            var defaultReferenceCount = namedValues.Count(static specifier => IsDefaultModuleExportName(specifier.ImportedName));
            var needsStar = keepNamespace || (keepDefault && namedValues.Length > 0) ||
                (defaultReferenceCount > 0 && defaultReferenceCount != namedValues.Length);
            var needsDefault = !needsStar && (keepDefault || defaultReferenceCount > 0);
            if (needsStar)
            {
                RequestImportStarHelpers();
                info.HelperKind = EmitHelperKind.ImportStar;
            }
            else if (needsDefault)
            {
                RequestHelper(EmitHelperKind.ImportDefault);
                info.HelperKind = EmitHelperKind.ImportDefault;
            }

            if (keepNamespace && !keepDefault && namedValues.Length == 0)
            {
                info.NamespaceLocal = import.NamespaceImport!.Value;
                info.NamespaceIsDirectConst = true;
                importBindingToInfo[import.NamespaceImport.Value] = (import, "<namespace>");
            }
            else
            {
                info.ModuleTempName = AllocateModuleTempName(import.ModuleSpecifier);
                if (keepNamespace)
                {
                    info.NamespaceLocal = import.NamespaceImport!.Value;
                    importBindingToInfo[import.NamespaceImport.Value] = (import, "<namespace>");
                }
            }

            var tempName = info.ModuleTempName ?? info.NamespaceLocal!;
            if (keepDefault)
            {
                info.DefaultLocal = import.DefaultImport!.Value;
                plan.IdentifierReplacements[import.DefaultImport.Value] = tempName + ".default";
                importBindingToInfo[import.DefaultImport.Value] = (import, "<default>");
            }

            foreach (var specifier in namedValues)
            {
                var importedText = GetModuleExportNameText(specifier.ImportedName);
                var isDefault = IsDefaultModuleExportName(specifier.ImportedName);
                var replacement = isDefault
                    ? tempName + ".default"
                    : CreateModulePropertyAccess(tempName, importedText, specifier.ImportedName);
                var localName = specifier.LocalName.Value;
                info.NamedValues.Add(new CjsImportValue(localName, specifier.ImportedName, replacement, isDefault));
                plan.IdentifierReplacements[localName] = replacement;
                importBindingToInfo[localName] = (import, localName);
            }

            plan.Imports[import] = info;
        }

        foreach (var statement in sourceFile.Statements)
        {
            switch (statement)
            {
                case ImportEqualsDeclarationSyntax importEquals:
                    var exported = (importEquals.Modifiers & SyntaxModifiers.Export) != 0;
                    if (importEquals.ModuleReference is ExternalModuleReferenceSyntax)
                    {
                        plan.ExportImportEquals[importEquals] = exported;
                        if (importEquals.IsTypeOnly && !exported)
                        {
                            plan.SkipStatements.Add(importEquals);
                        }
                        else if (exported)
                        {
                            AddExportedName(plan, new CjsExportName(importEquals.Name.Value, false));
                            plan.IdentifierReplacements[importEquals.Name.Value] = "exports." + importEquals.Name.Value;
                        }
                    }
                    else if (!exported &&
                             (importEquals.IsTypeOnly || !usedImportNames.Contains(importEquals.Name.Value)))
                    {
                        // `import Alias = Namespace.Export` only creates a runtime binding when the
                        // alias is referenced in a value position (or explicitly exported).
                        plan.SkipStatements.Add(importEquals);
                    }

                    break;
                case ExportDeclarationSyntax exportDeclaration:
                    if (exportDeclaration.IsTypeOnly)
                    {
                        plan.SkipStatements.Add(exportDeclaration);
                        break;
                    }

                    if (exportDeclaration.ModuleSpecifier is not null)
                    {
                        PrepareReexport(exportDeclaration, plan);
                        break;
                    }

                    plan.SkipStatements.Add(exportDeclaration);
                    foreach (var specifier in exportDeclaration.NamedExports)
                    {
                        if (!ShouldEmitExportSpecifier(exportDeclaration, specifier)) continue;
                        var localName = specifier.LocalName.Value;
                        var exportName = ToExportName(specifier.ExportedName);
                        if (importBindingToInfo.TryGetValue(localName, out var importBinding))
                        {
                            AddExportedName(plan, exportName);
                            var importInfo = plan.Imports[importBinding.Import];
                            if (!importInfo.ExportAliasesByBinding.TryGetValue(importBinding.BindingKey, out var aliases))
                            {
                                aliases = [];
                                importInfo.ExportAliasesByBinding[importBinding.BindingKey] = aliases;
                            }

                            aliases.Add(exportName);
                            continue;
                        }

                        if (cjsBindings.TryGetValue(localName, out var binding))
                        {
                            if (binding.FunctionDeclaration is not null)
                            {
                                AddExportedFunction(plan, exportName, binding.FunctionDeclaration.Name.Value);
                                continue;
                            }

                            AddExportedName(plan, exportName);
                            var simpleExpression = plan.IdentifierReplacements.TryGetValue(localName, out var replacement)
                                ? replacement
                                : localName;
                            if (binding.ClassDeclaration is not null)
                            {
                                AttachExport(plan, binding.ClassDeclaration, new CjsAttachedExport(exportName.Text, exportName.IsStringLiteral, simpleExpression, null));
                            }
                            else if (binding.VariableDeclaration is not null)
                            {
                                var variableStatement = variableStatementByDeclaration(binding.VariableDeclaration);
                                if (variableStatement is not null)
                                {
                                    AttachExport(plan, variableStatement, new CjsAttachedExport(exportName.Text, exportName.IsStringLiteral, simpleExpression, null));
                                }
                            }

                            continue;
                        }

                        AddExportedName(plan, exportName);
                    }

                    break;
                case ExportAssignmentSyntax assignment:
                    if (assignment.IsExportEquals)
                    {
                        plan.HasExportEquals = true;
                        plan.ExportEqualsExpression = assignment.Expression;
                        plan.ExportEqualsAssignment = assignment;
                        plan.SkipStatements.Add(assignment);
                    }

                    break;
                case VariableStatementSyntax variable when (variable.Modifiers & SyntaxModifiers.Export) != 0 &&
                                                               (variable.Modifiers & SyntaxModifiers.Declare) == 0:
                    if (!plan.DirectExportedVariables.TryGetValue(variable, out var directNames))
                    {
                        directNames = new HashSet<string>(StringComparer.Ordinal);
                        plan.DirectExportedVariables[variable] = directNames;
                    }

                    foreach (var declaration in variable.DeclarationList.Declarations)
                    {
                        if (declaration.Name is IdentifierNameSyntax identifier)
                        {
                            directNames.Add(identifier.Value);
                            AddExportedName(plan, new CjsExportName(identifier.Value, false));
                            plan.IdentifierReplacements[identifier.Value] = "exports." + identifier.Value;
                        }
                        else if (declaration.Name is ObjectBindingPatternSyntax or ArrayBindingPatternSyntax &&
                                 NameContainsObjectRest(declaration.Name))
                        {
                            var bindingNames = TryGetObjectRestExportedVariablePlan(declaration, out var flattened)
                                ? EnumerateObjectRestExportedPlanNames(flattened)
                                : EnumerateBindingNames(declaration.Name);
                            foreach (var bindingName in bindingNames)
                            {
                                directNames.Add(bindingName);
                                AddExportedName(plan, new CjsExportName(bindingName, false));
                                plan.IdentifierReplacements[bindingName] = "exports." + bindingName;
                            }
                        }
                    }

                    break;
                case ClassDeclarationSyntax classDeclaration when (classDeclaration.Modifiers & SyntaxModifiers.Export) != 0 &&
                                                                  (classDeclaration.Modifiers & SyntaxModifiers.Declare) == 0:
                {
                    var isDefault = (classDeclaration.Modifiers & SyntaxModifiers.Default) != 0;
                    var localName = classDeclaration.Name?.Value ?? AllocateDefaultName();
                    plan.GeneratedClassNames[classDeclaration] = localName;
                    if (isDefault)
                    {
                        AttachExport(plan, classDeclaration, new CjsAttachedExport("default", false, localName, null));
                    }
                    else
                    {
                        AddExportedName(plan, new CjsExportName(localName, false));
                        AttachExport(plan, classDeclaration, new CjsAttachedExport(localName, false, localName, null));
                    }

                    break;
                }
                case FunctionDeclarationSyntax function when (function.Modifiers & SyntaxModifiers.Export) != 0 &&
                                                               (function.Modifiers & SyntaxModifiers.Declare) == 0:
                {
                    var isDefault = (function.Modifiers & SyntaxModifiers.Default) != 0;
                    var localName = function.Name.Span.Length > 0 ? function.Name.Value : AllocateDefaultName();
                    plan.GeneratedFunctionNames[function] = localName;
                    AddExportedFunction(plan, new CjsExportName(isDefault ? "default" : localName, false), localName);
                    break;
                }
                case EnumDeclarationSyntax enumDeclaration when (enumDeclaration.Modifiers & SyntaxModifiers.Export) != 0 &&
                                                                 (enumDeclaration.Modifiers & SyntaxModifiers.Declare) == 0:
                    AddExportedName(plan, new CjsExportName(enumDeclaration.Name.Value, false));
                    AttachExport(plan, enumDeclaration, new CjsAttachedExport(enumDeclaration.Name.Value, false, enumDeclaration.Name.Value, null));
                    break;
                case ModuleDeclarationSyntax { Name: IdentifierNameSyntax namespaceName, Body: ModuleBlockSyntax } namespaceDeclaration
                    when (namespaceDeclaration.Modifiers & SyntaxModifiers.Export) != 0 &&
                         (namespaceDeclaration.Modifiers & SyntaxModifiers.Declare) == 0:
                    AddExportedName(plan, new CjsExportName(namespaceName.Value, false));
                    break;
            }
        }

        VariableStatementSyntax? variableStatementByDeclaration(VariableDeclarationSyntax declaration)
        {
            foreach (var statement in sourceFile.Statements)
            {
                if (statement is VariableStatementSyntax variable && variable.DeclarationList.Declarations.Contains(declaration))
                {
                    return variable;
                }
            }

            return null;
        }
    }

    private void PrepareReexport(ExportDeclarationSyntax exportDeclaration, CjsModulePlan plan)
    {
        var info = new CjsReexportInfo { Declaration = exportDeclaration };
        if (exportDeclaration.NamespaceExport is not null)
        {
            RequestImportStarHelpers();
            AddExportedName(plan, ToExportName(exportDeclaration.NamespaceExport));
        }
        else if (exportDeclaration.NamedExports.Count == 0)
        {
            RequestHelper(EmitHelperKind.CreateBinding);
            RequestHelper(EmitHelperKind.ExportStar);
        }
        else
        {
            var valueSpecifiers = exportDeclaration.NamedExports
                .Where(specifier => ShouldEmitExportSpecifier(exportDeclaration, specifier))
                .ToArray();
            if (valueSpecifiers.Length == 0)
            {
                plan.SkipStatements.Add(exportDeclaration);
                return;
            }

            info.ValueSpecifiers.AddRange(valueSpecifiers);
            info.ModuleTempName = AllocateModuleTempName(exportDeclaration.ModuleSpecifier!);
            foreach (var specifier in valueSpecifiers)
            {
                AddExportedName(plan, ToExportName(specifier.ExportedName));
                if (IsDefaultModuleExportName(specifier.LocalName))
                {
                    RequestHelper(EmitHelperKind.ImportDefault);
                }
            }
        }

        plan.Reexports[exportDeclaration] = info;
    }

    private void RequestImportStarHelpers()
    {
        RequestHelper(EmitHelperKind.CreateBinding);
        RequestHelper(EmitHelperKind.SetModuleDefault);
        RequestHelper(EmitHelperKind.ImportStar);
    }

    private void AddExportedName(CjsModulePlan plan, CjsExportName name)
    {
        if (plan.ExportedNameSet.Add(name.Text))
        {
            plan.ExportedNames.Add(name);
        }
    }

    private static void AddExportedFunction(CjsModulePlan plan, CjsExportName exportName, string localName)
    {
        if (plan.ExportedFunctions.Any(item => item.ExportName.Text == exportName.Text))
        {
            return;
        }

        plan.ExportedFunctions.Add((exportName, localName));
    }

    private static void AttachExport(CjsModulePlan plan, SyntaxNode statement, CjsAttachedExport export)
    {
        if (!plan.AttachedExports.TryGetValue(statement, out var exports))
        {
            exports = [];
            plan.AttachedExports[statement] = exports;
        }

        exports.Add(export);
    }

    private static CjsExportName ToExportName(NameSyntax name) => name is LiteralNameSyntax
        ? new CjsExportName(UnquoteString(name.Value), true)
        : new CjsExportName(name.Value, false);

    private static bool IsDefaultModuleExportName(NameSyntax name) => GetModuleExportNameText(name) == "default";

    private bool ShouldEmitExportSpecifier(
        ExportDeclarationSyntax exportDeclaration,
        ExportSpecifierSyntax specifier) =>
        !exportDeclaration.IsTypeOnly &&
        !specifier.IsTypeOnly &&
        (_runtimeExportSpecifiers?.Contains(specifier) ?? true);

    private static bool IsStarExportClause(ExportDeclarationSyntax exportDeclaration, int searchEnd)
    {
        var source = exportDeclaration.Source;
        var bytes = source.Bytes;
        var start = Math.Clamp(exportDeclaration.Span.Start, 0, bytes.Length);
        if (start + 6 <= bytes.Length && SourceMapRanges.Matches(source, start, bytes.Length, "export"))
        {
            start += 6;
        }

        var position = SourceMapRanges.SkipTrivia(source, start, searchEnd);
        return position >= 0 && position < Math.Min(searchEnd, bytes.Length) && bytes[position] == (byte)'*';
    }

    private static void AddQualifiedImportEqualsValueDependencies(
        SourceFileSyntax sourceFile,
        HashSet<string> usedNames)
    {
        var aliases = sourceFile.Statements
            .OfType<ImportEqualsDeclarationSyntax>()
            .Where(static alias =>
                !alias.IsTypeOnly &&
                alias.ModuleReference is not ExternalModuleReferenceSyntax)
            .ToArray();
        if (aliases.Length == 0)
        {
            return;
        }

        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var alias in aliases)
            {
                var isExported = (alias.Modifiers & SyntaxModifiers.Export) != 0;
                if (!isExported && !usedNames.Contains(alias.Name.Value))
                {
                    continue;
                }

                var root = GetEntityNameRoot(alias.ModuleReference);
                if (root is not null && usedNames.Add(root))
                {
                    changed = true;
                }
            }
        }
    }

    private static string? GetEntityNameRoot(SyntaxNode reference) => reference switch
    {
        IdentifierNameSyntax identifier => identifier.Value,
        QualifiedNameSyntax qualified => GetEntityNameRoot(qualified.Left),
        _ => null,
    };

    private static string GetModuleExportNameText(NameSyntax name) => name is LiteralNameSyntax
        ? UnquoteString(name.Value)
        : name.Value;

    private static string UnquoteString(string value) => value.Length >= 2 && (value[0] == '\'' || value[0] == '"') ? value[1..^1] : value;

    private string NormalizeModuleSpecifier(string specifier)
    {
        var decoded = JsStringLiteralDecoder.DecodeQuoted(Encoding.UTF8.GetBytes(specifier));
        var value = RewriteModuleSpecifierValue(decoded.IsValid ? decoded.Value : UnquoteString(specifier));
        return QuoteJavaScriptStringStatic(value);
    }

    private void WriteEsmModuleSpecifier(string specifier) =>
        _writer.Write(RewriteModuleSpecifierLiteral(specifier));

    private void WriteMappedEsmModuleSpecifier(int position, string specifier)
    {
        if (_sourceMap is null || position < 0)
        {
            WriteEsmModuleSpecifier(specifier);
            return;
        }

        // Provenance: pinned typescript-go maps the module specifier literal's opening quote
        // and the position after its closing quote, matching DeclarationEmitter's mapped ESM form.
        MapSourcePosition(position);
        WriteEsmModuleSpecifier(specifier);
        MapSourcePosition(position + SourceMapRanges.GetUtf8ByteLength(specifier));
    }

    private void WriteDynamicImportArgument(ExpressionSyntax argument, bool rewriteRelativeImportLiteral)
    {
        if (rewriteRelativeImportLiteral &&
            _options.RewriteRelativeImportExtensions &&
            argument is LiteralExpressionSyntax { Kind: SyntaxKind.StringLiteralExpression } literal)
        {
            TryWritePureAnnotationBefore(argument);
            EnterNode(argument);
            _writer.Write(RewriteModuleSpecifierLiteral(literal.Text));
            ExitNode(argument);
            return;
        }

        WriteExpression(argument);
    }

    private string RewriteModuleSpecifierLiteral(string specifier)
    {
        if (!_options.RewriteRelativeImportExtensions)
        {
            return specifier;
        }

        var decoded = JsStringLiteralDecoder.DecodeQuoted(Encoding.UTF8.GetBytes(specifier));
        var value = decoded.IsValid ? decoded.Value : UnquoteString(specifier);
        var rewritten = RewriteModuleSpecifierValue(value);
        if (rewritten == value)
        {
            return specifier;
        }

        var quote = specifier.Length > 0 && specifier[0] is '\'' or '"' ? specifier[0] : '"';
        return JsxEmitHelpers.QuoteStringLiteral(rewritten, quote);
    }

    private string RewriteModuleSpecifierValue(string specifier)
    {
        if (!_options.RewriteRelativeImportExtensions || !ShouldRewriteRelativeImportSpecifier(specifier))
        {
            return specifier;
        }

        if (specifier.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase))
        {
            var extension = string.Equals(_options.Jsx, "preserve", StringComparison.OrdinalIgnoreCase)
                ? ".jsx"
                : ".js";
            return specifier[..^4] + extension;
        }

        if (specifier.EndsWith(".mts", StringComparison.OrdinalIgnoreCase))
        {
            return specifier[..^4] + ".mjs";
        }

        if (specifier.EndsWith(".cts", StringComparison.OrdinalIgnoreCase))
        {
            return specifier[..^4] + ".cjs";
        }

        return specifier.EndsWith(".ts", StringComparison.OrdinalIgnoreCase)
            ? specifier[..^3] + ".js"
            : specifier;
    }

    private static bool ShouldRewriteRelativeImportSpecifier(string specifier)
    {
        if (specifier is not ("." or "..") &&
            !specifier.StartsWith("./", StringComparison.Ordinal) &&
            !specifier.StartsWith("../", StringComparison.Ordinal) &&
            !specifier.StartsWith(".\\", StringComparison.Ordinal) &&
            !specifier.StartsWith("..\\", StringComparison.Ordinal))
        {
            return false;
        }

        if (specifier.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
            specifier.EndsWith(".d.mts", StringComparison.OrdinalIgnoreCase) ||
            specifier.EndsWith(".d.cts", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return specifier.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
            specifier.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase) ||
            specifier.EndsWith(".mts", StringComparison.OrdinalIgnoreCase) ||
            specifier.EndsWith(".cts", StringComparison.OrdinalIgnoreCase);
    }

    private static string CreateModulePropertyAccess(string target, string propertyName, NameSyntax originalName)
    {
        if (originalName is IdentifierNameSyntax && IsValidIdentifierText(propertyName))
        {
            return target + "." + propertyName;
        }

        return target + "[" + QuoteJavaScriptStringStatic(propertyName) + "]";
    }

    private static bool IsValidIdentifierText(string text)
    {
        if (text.Length == 0 || (!char.IsLetter(text[0]) && text[0] is not ('_' or '$')))
        {
            return false;
        }

        foreach (var character in text)
        {
            if (!char.IsLetterOrDigit(character) && character is not ('_' or '$'))
            {
                return false;
            }
        }

        return true;
    }

    private static string QuoteJavaScriptStringStatic(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var character in value)
        {
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (character < 0x20)
                    {
                        builder.Append("\\u").Append(((int)character).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    private string AllocateModuleTempName(string moduleSpecifier)
    {
        var raw = UnquoteString(moduleSpecifier);
        var lastSlash = raw.LastIndexOfAny(['/', '\\']);
        var baseName = lastSlash >= 0 ? raw[(lastSlash + 1)..] : raw;
        var sanitized = SanitizeIdentifier(baseName);
        var suffix = 1;
        while (true)
        {
            var candidate = sanitized + "_" + suffix++.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (_reservedIdentifiers.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private string AllocateDefaultName()
    {
        var suffix = 1;
        while (true)
        {
            var candidate = "default_" + suffix++.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (_reservedIdentifiers.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private void EmitCommonJsPrologue()
    {
        if (_cjsPlan is null || !_cjsPlan.IsActive)
        {
            return;
        }

        var plan = _cjsPlan;
        if (!plan.HasExportEquals)
        {
            _writer.WriteLine("Object.defineProperty(exports, \"__esModule\", { value: true });");
        }

        if (plan.ExportedNames.Count > 0)
        {
            const int chunkSize = 50;
            for (var start = 0; start < plan.ExportedNames.Count; start += chunkSize)
            {
                var end = Math.Min(start + chunkSize, plan.ExportedNames.Count);
                var right = "void 0";
                for (var i = start; i < end; i++)
                {
                    right = GetExportAccess(plan.ExportedNames[i]) + " = " + right;
                }

                _writer.WriteLine(right + ";");
            }
        }

        foreach (var (exportName, localName) in plan.ExportedFunctions)
        {
            _writer.Write(GetExportAccess(exportName));
            _writer.Write(" = ");
            _writer.Write(localName);
            _writer.WriteLine(";");
        }
    }

    private static string GetExportAccess(CjsExportName name) => name.IsStringLiteral
        ? "exports[" + QuoteJavaScriptStringStatic(name.Text) + "]"
        : "exports." + name.Text;

    private void EmitCommonJsTopLevelStatement(StatementSyntax statement)
    {
        var plan = _cjsPlan!;
        if (plan.SkipStatements.Contains(statement))
        {
            return;
        }

        switch (statement)
        {
            case ImportDeclarationSyntax import:
                if (plan.Imports.TryGetValue(import, out var importInfo))
                {
                    EmitCommonJsImport(importInfo);
                }

                break;
            case ImportEqualsDeclarationSyntax importEquals:
                EmitCommonJsImportEquals(importEquals, plan);
                break;
            case ExportDeclarationSyntax exportDeclaration:
                EmitCommonJsReexport(exportDeclaration, plan);
                break;
            case ExportAssignmentSyntax assignment:
                if (!assignment.IsExportEquals && !IsTypeOnlyDefaultExport(assignment, _sourceFile))
                {
                    _writer.Write("exports.default = ");
                    WriteExpression(assignment.Expression);
                    _writer.WriteLine(";");
                }

                break;
            case VariableStatementSyntax variable when plan.DirectExportedVariables.ContainsKey(variable):
                EmitCommonJsExportedVariableStatement(variable, plan);
                RecordTopLevelRuntimeDeclaration(variable);
                break;
            case FunctionDeclarationSyntax function when plan.GeneratedFunctionNames.TryGetValue(function, out var functionName):
                EmitFunctionDeclaration(function, suppressExport: true, nameOverride: functionName);
                EmitAttachedExports(plan, function);
                RecordTopLevelRuntimeDeclaration(function);
                break;
            case ClassDeclarationSyntax classDeclaration when plan.GeneratedClassNames.TryGetValue(classDeclaration, out var className):
                WriteClassDeclaration(classDeclaration, suppressExport: true, nameOverride: className);
                if ((classDeclaration.Modifiers & SyntaxModifiers.Default) != 0)
                {
                    EmitDeferredClassPostStatements();
                    EmitAttachedExports(plan, classDeclaration);
                }
                else
                {
                    EmitAttachedExports(plan, classDeclaration);
                    EmitDeferredClassPostStatements();
                }

                RecordTopLevelRuntimeDeclaration(classDeclaration);
                break;
            case EnumDeclarationSyntax enumDeclaration when (enumDeclaration.Modifiers & SyntaxModifiers.Export) != 0:
                var integratesEnumExport = TryGetDirectCommonJsEnumExport(plan, enumDeclaration, out var commonJsExportName);
                var suppressEnumVariable = _emittedNamespaceDeclarations.Contains(enumDeclaration.Name.Value);
                WriteEnumDeclaration(
                    enumDeclaration,
                    suppressExport: true,
                    commonJsExportName: integratesEnumExport ? commonJsExportName : null,
                    suppressVariable: suppressEnumVariable);
                if (!integratesEnumExport)
                {
                    EmitAttachedExports(plan, enumDeclaration);
                }

                if ((enumDeclaration.Modifiers & SyntaxModifiers.Declare) == 0 &&
                    ((enumDeclaration.Modifiers & SyntaxModifiers.Const) == 0 || _options.PreserveConstEnums))
                {
                    _emittedNamespaceDeclarations.Add(enumDeclaration.Name.Value);
                }

                break;
            default:
                EmitStatement(statement);
                EmitAttachedExports(plan, statement);
                EmitDeferredClassPostStatements();
                break;
        }
    }

    private void EmitCommonJsImport(CjsImportInfo info)
    {
        var specifier = NormalizeModuleSpecifier(info.Import.ModuleSpecifier);
        if (info.IsSideEffect)
        {
            _writer.Write("require(");
            _writer.Write(specifier);
            _writer.WriteLine(");");
            return;
        }

        var requireCall = "require(" + specifier + ")";
        var initializer = info.HelperKind is { } helperKind
            ? GetHelperReference(helperKind) + "(" + requireCall + ")"
            : requireCall;
        _writer.Write("const ");
        if (info.NamespaceIsDirectConst)
        {
            _writer.Write(info.NamespaceLocal!);
            _writer.Write(" = ");
            _writer.Write(initializer);
        }
        else
        {
            _writer.Write(info.ModuleTempName!);
            _writer.Write(" = ");
            _writer.Write(initializer);
            if (info.NamespaceLocal is not null)
            {
                _writer.Write(", ");
                _writer.Write(info.NamespaceLocal);
                _writer.Write(" = ");
                _writer.Write(info.ModuleTempName!);
            }
        }

        _writer.WriteLine(";");

        if (info.DefaultLocal is not null)
        {
            EmitImportExportAliases(info, "<default>", info.ModuleTempName! + ".default", getter: false);
        }

        if (info.NamespaceLocal is not null)
        {
            EmitImportExportAliases(info, "<namespace>", info.NamespaceLocal, getter: false);
        }

        foreach (var namedValue in info.NamedValues)
        {
            EmitImportExportAliases(info, namedValue.LocalName, namedValue.Replacement, getter: true);
        }
    }

    private void EmitImportExportAliases(CjsImportInfo info, string bindingKey, string valueExpression, bool getter)
    {
        if (!info.ExportAliasesByBinding.TryGetValue(bindingKey, out var aliases))
        {
            return;
        }

        foreach (var alias in aliases)
        {
            if (getter)
            {
                EmitExportGetter(alias, valueExpression);
            }
            else
            {
                _writer.Write(GetExportAccess(alias));
                _writer.Write(" = ");
                _writer.Write(valueExpression);
                _writer.WriteLine(";");
            }
        }
    }

    private void EmitCommonJsImportEquals(ImportEqualsDeclarationSyntax importEquals, CjsModulePlan plan)
    {
        if (importEquals.IsTypeOnly)
        {
            return;
        }

        if (importEquals.ModuleReference is ExternalModuleReferenceSyntax external)
        {
            var exported = plan.ExportImportEquals.TryGetValue(importEquals, out var isExported) && isExported;
            if (exported)
            {
                _writer.Write("exports.");
                WriteIdentifier(importEquals.Name);
                _writer.Write(" = require(");
            }
            else
            {
                _writer.Write("const ");
                WriteIdentifier(importEquals.Name);
                _writer.Write(" = require(");
            }

            if (external.Expression is LiteralExpressionSyntax literal)
            {
                _writer.Write(NormalizeModuleSpecifier(literal.Text));
            }
            else
            {
                _writer.WriteUtf8(external.Expression.Source.Slice(external.Expression.Span));
            }

            _writer.WriteLine(");");
            EmitAttachedExports(plan, importEquals);
            return;
        }

        _writer.Write("var ");
        WriteIdentifier(importEquals.Name);
        _writer.Write(" = ");
        WriteCjsModuleReference(importEquals.ModuleReference);
        _writer.WriteLine(";");
    }

    private void WriteCjsModuleReference(SyntaxNode reference)
    {
        switch (reference)
        {
            case IdentifierNameSyntax identifier:
                if (_cjsPlan?.IsActive == true &&
                    !IsCjsShadowed(identifier.Value) &&
                    _cjsPlan.IdentifierReplacements.TryGetValue(identifier.Value, out var replacement))
                {
                    _writer.Write(replacement);
                }
                else
                {
                    WriteIdentifier(identifier);
                }

                break;
            case QualifiedNameSyntax qualified:
                WriteCjsModuleReference(qualified.Left);
                _writer.Write('.');
                WriteIdentifier(qualified.Right);
                break;
            default:
                _writer.WriteUtf8(reference.Source.Slice(reference.Span));
                break;
        }
    }

    private void EmitCommonJsReexport(ExportDeclarationSyntax exportDeclaration, CjsModulePlan plan)
    {
        if (!plan.Reexports.TryGetValue(exportDeclaration, out var info))
        {
            return;
        }

        var specifier = NormalizeModuleSpecifier(exportDeclaration.ModuleSpecifier!);
        if (exportDeclaration.NamespaceExport is not null)
        {
            _writer.Write(GetExportAccess(ToExportName(exportDeclaration.NamespaceExport)));
            _writer.Write(" = ");
            WriteHelperReference(EmitHelperKind.ImportStar);
            _writer.Write("(require(");
            _writer.Write(specifier);
            _writer.WriteLine("));");
            return;
        }

        if (exportDeclaration.NamedExports.Count == 0)
        {
            WriteHelperReference(EmitHelperKind.ExportStar);
            _writer.Write("(require(");
            _writer.Write(specifier);
            _writer.WriteLine("), exports);");
            return;
        }

        _writer.Write("var ");
        _writer.Write(info.ModuleTempName!);
        _writer.Write(" = require(");
        _writer.Write(specifier);
        _writer.WriteLine(");");
        foreach (var exportSpecifier in info.ValueSpecifiers)
        {
            var importedName = GetModuleExportNameText(exportSpecifier.LocalName);
            var value = IsDefaultModuleExportName(exportSpecifier.LocalName)
                ? GetHelperReference(EmitHelperKind.ImportDefault) + "(" + info.ModuleTempName! + ").default"
                : CreateModulePropertyAccess(info.ModuleTempName!, importedName, exportSpecifier.LocalName);
            EmitExportGetter(ToExportName(exportSpecifier.ExportedName), value);
        }
    }

    private void EmitExportGetter(CjsExportName exportName, string valueExpression)
    {
        _writer.Write("Object.defineProperty(exports, ");
        _writer.Write(QuoteJavaScriptStringStatic(exportName.Text));
        _writer.Write(", { enumerable: true, get: function () { return ");
        _writer.Write(valueExpression);
        _writer.WriteLine("; } });");
    }

    private void EmitCommonJsExportedVariableStatement(VariableStatementSyntax variable, CjsModulePlan plan)
    {
        if (variable.DeclarationList.Declarations.Any(declaration =>
                ContainsObjectRestExportedVariablePlan(declaration)) &&
            variable.DeclarationList.Declarations.All(declaration =>
                ContainsObjectRestExportedVariablePlan(declaration) ||
                (declaration.Name is IdentifierNameSyntax &&
                 declaration.Initializer is not null &&
                 declaration.Initializer is not (ArrowFunctionSyntax or FunctionExpressionSyntax or ClassExpressionSyntax))))
        {
            EmitCommonJsExportedObjectRestStatement(variable.DeclarationList.Declarations);
            EmitAttachedExports(plan, variable);
            return;
        }

        foreach (var declaration in variable.DeclarationList.Declarations)
        {
            if (declaration.Name is not IdentifierNameSyntax identifier)
            {
                if (TryGetObjectRestExportedVariablePlan(declaration, out var flattened))
                {
                    EmitCommonJsExportedObjectRestDeclaration(flattened);
                }

                continue;
            }

            var name = identifier.Value;
            var isPreservedExpression = declaration.Initializer is ArrowFunctionSyntax or FunctionExpressionSyntax or ClassExpressionSyntax;
            if (isPreservedExpression)
            {
                _writer.Write(variable.DeclarationList.DeclarationKind.GetText());
                _writer.Write(' ');
                _writer.Write(name);
                _writer.Write(" = ");
                WriteExpression(declaration.Initializer!);
                _writer.WriteLine(";");
                _writer.Write("exports.");
                _writer.Write(name);
                _writer.Write(" = ");
                _writer.Write(name);
                _writer.WriteLine(";");
            }
            else if (declaration.Initializer is not null)
            {
                _writer.Write("exports.");
                _writer.Write(name);
                _writer.Write(" = ");
                EmitCjsExportedInitializerComments(declaration);
                WriteExpression(declaration.Initializer);
                _writer.WriteLine(";");
            }
        }

        EmitAttachedExports(plan, variable);
    }

    private void EmitCjsExportedInitializerComments(VariableDeclarationSyntax declaration)
    {
        var initializer = declaration.Initializer;
        if (initializer is null)
        {
            return;
        }

        var source = declaration.Source;
        var bytes = source.Bytes;
        var start = Math.Clamp(declaration.Name.Span.End, 0, bytes.Length);
        var end = Math.Clamp(initializer.Span.Start, start, bytes.Length);
        if (end <= start)
        {
            return;
        }

        var comments = ScanCommentsInRange(source, start, end);
        var equals = end - 1;
        while (equals >= start)
        {
            if (bytes[equals] == (byte)'=' && !IsInsideComment(comments, equals))
            {
                var previous = equals > start ? bytes[equals - 1] : (byte)0;
                var next = equals + 1 < end ? bytes[equals + 1] : (byte)0;
                if (previous is not (byte)'=' and not (byte)'!' and not (byte)'<' and not (byte)'>' &&
                    next is not (byte)'=' and not (byte)'>')
                {
                    break;
                }
            }

            equals--;
        }

        if (equals < start)
        {
            return;
        }

        var leadingCommentStart = -1;
        foreach (var comment in comments)
        {
            if (comment.Start <= equals || _emittedLeadingComments.Contains(comment.Start))
            {
                continue;
            }

            if (HasLineBreakBetween(source, equals + 1, comment.Start))
            {
                if (leadingCommentStart < 0)
                {
                    leadingCommentStart = comment.Start;
                }
            }
            else if (leadingCommentStart < 0)
            {
                // The CommonJS transform replaces the variable declaration with an export
                // assignment, so a comment on the `=` line is not retained by the oracle.
                _emittedLeadingComments.Add(comment.Start);
            }
        }

        if (leadingCommentStart < 0)
        {
            return;
        }

        _writer.WriteLine();
        EmitCommentsInRange(source, leadingCommentStart, end);
    }

    private void EmitAttachedExports(CjsModulePlan plan, SyntaxNode statement)
    {
        if (statement is ClassDeclarationSyntax legacyClass &&
            plan.EmittedLegacyClassExports.Contains(legacyClass))
        {
            return;
        }

        if (!plan.AttachedExports.TryGetValue(statement, out var exports))
        {
            return;
        }

        foreach (var export in exports)
        {
            var exportName = new CjsExportName(export.ExportName, export.ExportNameIsStringLiteral);
            if (export.GetterExpression is not null)
            {
                EmitExportGetter(exportName, export.GetterExpression);
            }
            else if (export.SimpleExpression is not null)
            {
                _writer.Write(GetExportAccess(exportName));
                _writer.Write(" = ");
                _writer.Write(export.SimpleExpression);
                _writer.WriteLine(";");
            }
        }
    }

    private CjsAttachedExport? GetDirectCjsClassExport(
        ClassDeclarationSyntax declaration,
        string localName)
    {
        if (_cjsPlan?.IsActive != true ||
            !_cjsPlan.AttachedExports.TryGetValue(declaration, out var exports) ||
            exports.Count != 1)
        {
            return null;
        }

        var export = exports[0];
        return export.GetterExpression is null &&
               string.Equals(export.SimpleExpression, localName, StringComparison.Ordinal)
            ? export
            : null;
    }

    private static string GetCjsExportAccess(CjsAttachedExport export) =>
        GetExportAccess(new CjsExportName(export.ExportName, export.ExportNameIsStringLiteral));

    private static bool TryGetDirectCommonJsEnumExport(
        CjsModulePlan plan,
        EnumDeclarationSyntax declaration,
        out string exportName)
    {
        exportName = string.Empty;
        if (!plan.AttachedExports.TryGetValue(declaration, out var exports) || exports.Count != 1)
        {
            return false;
        }

        var export = exports[0];
        if (export.ExportNameIsStringLiteral ||
            export.GetterExpression is not null ||
            export.SimpleExpression != declaration.Name.Value ||
            export.ExportName != declaration.Name.Value)
        {
            return false;
        }

        exportName = export.ExportName;
        return true;
    }

    private void EmitDeferredClassPostStatements()
    {
        if (_deferredClassPostStatements is not { } pending)
        {
            return;
        }

        _deferredClassPostStatements = null;
        EmitPostClassStatements(pending.Members, pending.Plan, pending.Name);
    }

    private void PushCjsShadowScope(IReadOnlyList<ParameterSyntax> parameters)
    {
        if (_cjsPlan?.IsActive != true)
        {
            return;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            foreach (var name in EnumerateBindingNames(parameter.Name))
            {
                names.Add(name);
            }
        }

        (_cjsShadowScopes ??= new Stack<HashSet<string>>()).Push(names);
    }

    private void PushCjsShadowScope(IEnumerable<string> names)
    {
        if (_cjsPlan?.IsActive != true)
        {
            return;
        }

        (_cjsShadowScopes ??= new Stack<HashSet<string>>()).Push(new HashSet<string>(names, StringComparer.Ordinal));
    }

    private void PopCjsShadowScope()
    {
        if (_cjsShadowScopes is { Count: > 0 } scopes)
        {
            scopes.Pop();
        }
    }

    private bool IsCjsShadowed(string name)
    {
        if (_cjsShadowScopes is not { } scopes)
        {
            return false;
        }

        foreach (var scope in scopes)
        {
            if (scope.Contains(name))
            {
                return true;
            }
        }

        return false;
    }

    private bool TryWriteCjsMappedIdentifier(string name)
    {
        if (_cjsPlan?.IsActive == true && !IsCjsShadowed(name) && _cjsPlan.IdentifierReplacements.TryGetValue(name, out var replacement))
        {
            _writer.Write(replacement);
            return true;
        }

        return false;
    }

    private bool TryWriteCjsCallCallee(ExpressionSyntax expression)
    {
        if (_cjsPlan?.IsActive == true &&
            expression is IdentifierExpressionSyntax identifier &&
            !IsCjsShadowed(identifier.Value) &&
            _cjsPlan.IdentifierReplacements.TryGetValue(identifier.Value, out var replacement) &&
            replacement.Contains('.'))
        {
            _writer.Write("(0, ");
            _writer.Write(replacement);
            _writer.Write(')');
            return true;
        }

        return false;
    }

    private static HashSet<string> GetAllIdentifierNamesOutsideImports(SourceFileSyntax sourceFile)
    {
        var importSpans = sourceFile.Statements
            .OfType<ImportDeclarationSyntax>()
            .Select(static import => import.Span)
            .ToArray();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var scanner = new Scanner(sourceFile.Source, new DiagnosticBag());
        var bytes = sourceFile.Source.Bytes;
        scanner.NextToken();
        while (scanner.Token.Kind != SyntaxKind.EndOfFileToken)
        {
            var token = scanner.Token;
            if (token.Span.Length > 0 &&
                bytes[token.Span.Start] is (byte)'_' or (byte)'$' or >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z')
            {
                var isPartOfImport = false;
                foreach (var span in importSpans)
                {
                    if (token.Start >= span.Start && token.End <= span.End)
                    {
                        isPartOfImport = true;
                        break;
                    }
                }

                if (!isPartOfImport)
                {
                    names.Add(sourceFile.Source.ToString(token.Span));
                }
            }

            scanner.NextToken();
        }

        return names;
    }

    private HashSet<string> GetValueIdentifierNamesOutsideImports(SourceFileSyntax sourceFile)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var statement in sourceFile.Statements)
        {
            if (statement is ExportDeclarationSyntax { ModuleSpecifier: null } exportDeclaration)
            {
                foreach (var specifier in exportDeclaration.NamedExports)
                {
                    if (ShouldEmitExportSpecifier(exportDeclaration, specifier))
                    {
                        names.Add(specifier.LocalName.Value);
                    }
                }

                continue;
            }

            CollectValueStatement(statement, names);
        }

        AddQualifiedImportEqualsValueDependencies(sourceFile, names);
        if (_jsxTransformEnabled && !_jsxAutomaticMode)
        {
            if (_jsxUsesCreateElement || _jsxUsesJsx || _jsxUsesJsxs || _jsxUsesJsxDev)
            {
                AddEntityRootName(_jsxFactoryEntity, names);
            }

            if (_jsxUsesFragment)
            {
                AddEntityRootName(_jsxFragmentFactoryEntity, names);
            }
        }

        return names;
    }

    private HashSet<string> GetValueImportUsageNames()
    {
        _valueImportUsageNames ??= _sourceFile is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : GetValueIdentifierNamesOutsideImports(_sourceFile);
        return _valueImportUsageNames;
    }

    private static void AddEntityRootName(string entity, HashSet<string> names)
    {
        var span = entity.AsSpan().TrimStart();
        var length = 0;
        while (length < span.Length &&
               (char.IsLetterOrDigit(span[length]) || span[length] is '_' or '$'))
        {
            length++;
        }

        if (length > 0 && (char.IsLetter(span[0]) || span[0] is '_' or '$'))
        {
            names.Add(span[..length].ToString());
        }
    }

    private static bool IsTypeOnlyDefaultExport(ExportAssignmentSyntax assignment, SourceFileSyntax? sourceFile)
    {
        if (assignment.IsExportEquals ||
            sourceFile is null ||
            assignment.Expression is not IdentifierExpressionSyntax identifier)
        {
            return false;
        }

        var hasType = false;
        var hasValue = false;
        foreach (var statement in sourceFile.Statements)
        {
            switch (statement)
            {
                case TypeAliasDeclarationSyntax alias when alias.Name.Value == identifier.Value:
                case InterfaceDeclarationSyntax @interface when @interface.Name.Value == identifier.Value:
                    hasType = true;
                    break;
                case ClassDeclarationSyntax @class when @class.Name?.Value == identifier.Value:
                case EnumDeclarationSyntax @enum when @enum.Name.Value == identifier.Value:
                    hasType = true;
                    hasValue = true;
                    break;
                case FunctionDeclarationSyntax function when function.Name.Value == identifier.Value:
                    hasValue = true;
                    break;
                case VariableStatementSyntax variable when variable.DeclarationList.Declarations.Any(
                    declaration => declaration.Name is IdentifierNameSyntax name && name.Value == identifier.Value):
                case ModuleDeclarationSyntax module when module.Name is IdentifierNameSyntax name &&
                                                           name.Value == identifier.Value &&
                                                           module.Keyword != SyntaxKind.GlobalKeyword:
                    hasValue = true;
                    break;
            }
        }

        return hasType && !hasValue;
    }

    private static void AddDecoratorMetadataImportReferences(SourceFileSyntax sourceFile, HashSet<string> names)
    {
        foreach (var statement in sourceFile.Statements)
        {
            CollectDecoratorMetadataFromStatement(statement, names);
        }
    }

    private static void CollectDecoratorMetadataFromStatement(StatementSyntax statement, HashSet<string> names)
    {
        switch (statement)
        {
            case ClassDeclarationSyntax declaration:
                CollectDecoratorMetadataFromClass(declaration, names);
                break;
            case ModuleDeclarationSyntax { ModuleBlock: { } block }:
                foreach (var child in block.Statements)
                {
                    CollectDecoratorMetadataFromStatement(child, names);
                }

                break;
        }
    }

    private static void CollectDecoratorMetadataFromClass(ClassDeclarationSyntax declaration, HashSet<string> names)
    {
        if (declaration.HasDecorators)
        {
            foreach (var constructor in declaration.Members.OfType<ConstructorDeclarationSyntax>())
            {
                foreach (var parameter in constructor.Parameters)
                {
                    CollectDecoratorMetadataTypeReference(parameter.Type, names);
                }
            }
        }

        foreach (var member in declaration.Members)
        {
            var emitsMetadata = member.HasDecorators ||
                member switch
                {
                    MethodDeclarationSyntax method => method.Parameters.Any(static parameter => parameter.HasDecorators),
                    _ => false,
                };
            if (!emitsMetadata)
            {
                continue;
            }

            switch (member)
            {
                case MethodDeclarationSyntax method:
                    foreach (var parameter in method.Parameters)
                    {
                        CollectDecoratorMetadataTypeReference(parameter.Type, names);
                    }

                    CollectDecoratorMetadataTypeReference(method.ReturnType, names);
                    break;
                case GetAccessorDeclarationSyntax getter:
                    CollectDecoratorMetadataTypeReference(getter.ReturnType, names);
                    break;
                case SetAccessorDeclarationSyntax setter:
                    CollectDecoratorMetadataTypeReference(
                        setter.Parameters.Count > 0 ? setter.Parameters[0].Type : null,
                        names);
                    break;
                case PropertyDeclarationSyntax property:
                    CollectDecoratorMetadataTypeReference(property.Type, names);
                    break;
            }
        }
    }

    private static void CollectDecoratorMetadataTypeReference(TypeSyntax? type, HashSet<string> names)
    {
        switch (type)
        {
            case TypeReferenceSyntax reference:
                var name = reference.TypeName;
                while (name is QualifiedNameSyntax qualified)
                {
                    name = qualified.Left;
                }

                if (name is IdentifierNameSyntax identifier)
                {
                    names.Add(identifier.Value);
                }

                break;
            case ParenthesizedTypeSyntax parenthesized:
                CollectDecoratorMetadataTypeReference(parenthesized.Type, names);
                break;
            case UnionTypeSyntax union:
                var nonNullish = union.Types
                    .Where(static member => member is not KeywordTypeSyntax { Keyword: SyntaxKind.NullKeyword or SyntaxKind.UndefinedKeyword })
                    .ToArray();
                if (nonNullish.Length == 1)
                {
                    CollectDecoratorMetadataTypeReference(nonNullish[0], names);
                }

                break;
        }
    }

    private static bool IsUnusedImport(ImportDeclarationSyntax import, HashSet<string> usedNames)
    {
        if (import.DefaultImport is null && import.NamespaceImport is null && import.NamedImports.Count == 0)
        {
            return false;
        }

        if (import.DefaultImport is not null && usedNames.Contains(import.DefaultImport.Value)) return false;
        if (import.NamespaceImport is not null && usedNames.Contains(import.NamespaceImport.Value)) return false;
        foreach (var specifier in import.NamedImports)
        {
            if (!specifier.IsTypeOnly && usedNames.Contains(specifier.LocalName.Value))
            {
                return false;
            }
        }

        return true;
    }

    private bool HasConfiguredJsxValueReferences()
    {
        static bool IsCustom(string? value, string fallback) =>
            !string.IsNullOrWhiteSpace(value) && !string.Equals(value, fallback, StringComparison.Ordinal);

        return IsCustom(_options.ReactNamespace, "React") ||
               IsCustom(_options.JsxFactory, "React.createElement") ||
               IsCustom(_options.JsxFragmentFactory, "React.Fragment") ||
               IsCustom(_options.JsxImportSource, "react");
    }

    private static void CollectValueStatement(StatementSyntax statement, HashSet<string> names)
    {
        if ((GetStatementModifiers(statement) & SyntaxModifiers.Declare) != 0)
        {
            return;
        }

        switch (statement)
        {
            case BlockSyntax block:
                foreach (var child in block.Statements) CollectValueStatement(child, names);
                break;
            case VariableStatementSyntax variable:
                foreach (var declaration in variable.DeclarationList.Declarations)
                {
                    CollectValueName(declaration.Name, names);
                    CollectValueExpression(declaration.Initializer, names);
                }

                break;
            case ExpressionStatementSyntax expression:
                CollectValueExpression(expression.Expression, names);
                break;
            case ReturnStatementSyntax returnStatement:
                CollectValueExpression(returnStatement.Expression, names);
                break;
            case IfStatementSyntax ifStatement:
                CollectValueExpression(ifStatement.Condition, names);
                CollectValueStatement(ifStatement.ThenStatement, names);
                if (ifStatement.ElseStatement is not null) CollectValueStatement(ifStatement.ElseStatement, names);
                break;
            case WhileStatementSyntax whileStatement:
                CollectValueExpression(whileStatement.Condition, names);
                CollectValueStatement(whileStatement.Statement, names);
                break;
            case DoStatementSyntax doStatement:
                CollectValueStatement(doStatement.Statement, names);
                CollectValueExpression(doStatement.Condition, names);
                break;
            case ForStatementSyntax forStatement:
                if (forStatement.InitializerDeclaration is not null)
                {
                    foreach (var declaration in forStatement.InitializerDeclaration.Declarations)
                    {
                        CollectValueName(declaration.Name, names);
                        CollectValueExpression(declaration.Initializer, names);
                    }
                }

                CollectValueExpression(forStatement.InitializerExpression, names);
                CollectValueExpression(forStatement.Condition, names);
                CollectValueExpression(forStatement.Incrementor, names);
                CollectValueStatement(forStatement.Statement, names);
                break;
            case ForInStatementSyntax forIn:
                if (forIn.InitializerDeclaration is not null)
                {
                    foreach (var declaration in forIn.InitializerDeclaration.Declarations)
                    {
                        CollectValueName(declaration.Name, names);
                        CollectValueExpression(declaration.Initializer, names);
                    }
                }

                CollectValueExpression(forIn.InitializerExpression, names);
                CollectValueExpression(forIn.Expression, names);
                CollectValueStatement(forIn.Statement, names);
                break;
            case ForOfStatementSyntax forOf:
                if (forOf.InitializerDeclaration is not null)
                {
                    foreach (var declaration in forOf.InitializerDeclaration.Declarations)
                    {
                        CollectValueName(declaration.Name, names);
                        CollectValueExpression(declaration.Initializer, names);
                    }
                }

                CollectValueExpression(forOf.InitializerExpression, names);
                CollectValueExpression(forOf.Expression, names);
                CollectValueStatement(forOf.Statement, names);
                break;
            case ThrowStatementSyntax throwStatement:
                CollectValueExpression(throwStatement.Expression, names);
                break;
            case LabeledStatementSyntax labeled:
                CollectValueStatement(labeled.Statement, names);
                break;
            case WithStatementSyntax withStatement:
                CollectValueExpression(withStatement.Expression, names);
                CollectValueStatement(withStatement.Statement, names);
                break;
            case SwitchStatementSyntax switchStatement:
                CollectValueExpression(switchStatement.Expression, names);
                foreach (var clause in switchStatement.CaseBlock.Clauses)
                {
                    if (clause is CaseClauseSyntax caseClause) CollectValueExpression(caseClause.Expression, names);
                    foreach (var child in clause.Statements) CollectValueStatement(child, names);
                }

                break;
            case TryStatementSyntax tryStatement:
                CollectValueStatement(tryStatement.TryBlock, names);
                if (tryStatement.CatchClause is not null) CollectValueStatement(tryStatement.CatchClause.Block, names);
                if (tryStatement.FinallyBlock is not null) CollectValueStatement(tryStatement.FinallyBlock, names);
                break;
            case FunctionDeclarationSyntax function:
                CollectValueParameters(function.Parameters, names);
                if (function.Body is not null)
                {
                    CollectValueScopedBlock(function.Body, function.Parameters, names);
                }

                break;
            case ClassDeclarationSyntax classDeclaration:
                foreach (var decorator in classDeclaration.Decorators)
                {
                    CollectValueExpression(decorator.Expression, names);
                }

                CollectValueClass(classDeclaration.HeritageClauses, classDeclaration.Members, names);
                break;
            case InterfaceDeclarationSyntax interfaceDeclaration:
                CollectComputedNamesFromTypeMembers(interfaceDeclaration.Members, names);
                break;
            case TypeAliasDeclarationSyntax typeAlias:
                CollectComputedNamesFromType(typeAlias.Type, names);
                break;
            case EnumDeclarationSyntax enumDeclaration:
                foreach (var member in enumDeclaration.Members) CollectValueExpression(member.Initializer, names);
                break;
            case ModuleDeclarationSyntax module when module.Keyword != SyntaxKind.GlobalKeyword && module.ModuleBlock is not null:
                foreach (var child in module.ModuleBlock.Statements) CollectValueStatement(child, names);
                break;
            case ExportAssignmentSyntax exportAssignment:
                CollectValueExpression(exportAssignment.Expression, names);
                break;
            case ExportDeclarationSyntax { ModuleSpecifier: null } exportDeclaration:
                foreach (var specifier in exportDeclaration.NamedExports)
                {
                    if (!specifier.IsTypeOnly && !exportDeclaration.IsTypeOnly) names.Add(specifier.LocalName.Value);
                }

                break;
        }
    }

    private static SyntaxModifiers GetStatementModifiers(StatementSyntax statement) => statement switch
    {
        VariableStatementSyntax variable => variable.Modifiers,
        FunctionDeclarationSyntax function => function.Modifiers,
        ClassDeclarationSyntax @class => @class.Modifiers,
        EnumDeclarationSyntax @enum => @enum.Modifiers,
        ModuleDeclarationSyntax module => module.Modifiers,
        ImportDeclarationSyntax import => import.IsTypeOnly ? SyntaxModifiers.Declare : SyntaxModifiers.None,
        ExportDeclarationSyntax export => export.IsTypeOnly ? SyntaxModifiers.Declare : SyntaxModifiers.None,
        _ => SyntaxModifiers.None,
    };

    private static void CollectValueClass(
        IReadOnlyList<HeritageClauseSyntax> heritage,
        IReadOnlyList<ClassElementSyntax> members,
        HashSet<string> names)
    {
        foreach (var clause in heritage.Where(static clause => clause.Token == SyntaxKind.ExtendsKeyword))
        {
            foreach (var type in clause.Types) CollectValueExpression(type.Expression, names);
        }

        foreach (var member in members)
        {
            if (member.HasDecorators)
            {
                foreach (var decorator in member.Decorators) CollectValueExpression(decorator.Expression, names);
            }

            switch (member)
            {
                case PropertyDeclarationSyntax property:
                    CollectValueName(property.Name, names);
                    CollectValueExpression(property.Initializer, names);
                    break;
                case ConstructorDeclarationSyntax constructor:
                    CollectValueParameters(constructor.Parameters, names);
                    if (constructor.Body is not null)
                    {
                        CollectValueScopedBlock(constructor.Body, constructor.Parameters, names);
                    }

                    break;
                case MethodDeclarationSyntax method:
                    CollectValueName(method.Name, names);
                    CollectValueParameters(method.Parameters, names);
                    if (method.Body is not null)
                    {
                        CollectValueScopedBlock(method.Body, method.Parameters, names);
                    }

                    break;
                case GetAccessorDeclarationSyntax getter:
                    CollectValueName(getter.Name, names);
                    CollectValueParameters(getter.Parameters, names);
                    if (getter.Body is not null)
                    {
                        CollectValueScopedBlock(getter.Body, getter.Parameters, names);
                    }

                    break;
                case SetAccessorDeclarationSyntax setter:
                    CollectValueName(setter.Name, names);
                    CollectValueParameters(setter.Parameters, names);
                    if (setter.Body is not null)
                    {
                        CollectValueScopedBlock(setter.Body, setter.Parameters, names);
                    }

                    break;
                case ClassStaticBlockDeclarationSyntax staticBlock:
                    CollectValueStatement(staticBlock.Body, names);
                    break;
            }
        }
    }

    private static void CollectValueParameters(IReadOnlyList<ParameterSyntax> parameters, HashSet<string> names)
    {
        foreach (var parameter in parameters)
        {
            CollectValueName(parameter.Name, names);
            CollectValueExpression(parameter.Initializer, names);
            if (parameter.HasDecorators)
            {
                foreach (var decorator in parameter.Decorators) CollectValueExpression(decorator.Expression, names);
            }
        }
    }

    private static void CollectValueScopedBlock(
        BlockSyntax block,
        IReadOnlyList<ParameterSyntax>? parameters,
        HashSet<string> names)
    {
        var localNames = new HashSet<string>(StringComparer.Ordinal);
        CollectValueStatement(block, localNames);
        RemoveParameterNames(parameters, localNames);
        RemoveBlockDeclaredNames(block.Statements, localNames);
        names.UnionWith(localNames);
    }

    private static void CollectValueScopedExpression(
        ExpressionSyntax expression,
        IReadOnlyList<ParameterSyntax> parameters,
        HashSet<string> names)
    {
        var localNames = new HashSet<string>(StringComparer.Ordinal);
        CollectValueExpression(expression, localNames);
        RemoveParameterNames(parameters, localNames);
        names.UnionWith(localNames);
    }

    private static void RemoveParameterNames(
        IReadOnlyList<ParameterSyntax>? parameters,
        HashSet<string> names)
    {
        if (parameters is null)
        {
            return;
        }

        foreach (var parameter in parameters)
        {
            foreach (var name in EnumerateBindingNames(parameter.Name))
            {
                names.Remove(name);
            }
        }
    }

    private static void RemoveBlockDeclaredNames(
        IReadOnlyList<StatementSyntax> statements,
        HashSet<string> names)
    {
        foreach (var statement in statements)
        {
            switch (statement)
            {
                case VariableStatementSyntax variable:
                    foreach (var declaration in variable.DeclarationList.Declarations)
                    {
                        foreach (var name in EnumerateBindingNames(declaration.Name))
                        {
                            names.Remove(name);
                        }
                    }

                    break;
                case FunctionDeclarationSyntax function:
                    names.Remove(function.Name.Value);
                    break;
                case ClassDeclarationSyntax { Name: { } className }:
                    names.Remove(className.Value);
                    break;
                case EnumDeclarationSyntax enumDeclaration:
                    names.Remove(enumDeclaration.Name.Value);
                    break;
            }
        }
    }

    private static void CollectComputedNamesFromTypeMembers(IReadOnlyList<TypeElementSyntax> members, HashSet<string> names)
    {
        foreach (var member in members)
        {
            switch (member)
            {
                case PropertySignatureSyntax property:
                    CollectValueName(property.Name, names);
                    CollectComputedNamesFromType(property.Type, names);
                    break;
                case MethodSignatureSyntax method:
                    CollectValueName(method.Name, names);
                    foreach (var parameter in method.Parameters)
                    {
                        CollectComputedNamesFromType(parameter.Type, names);
                    }

                    CollectComputedNamesFromType(method.ReturnType, names);
                    break;
                case CallSignatureSyntax call:
                    foreach (var parameter in call.Parameters)
                    {
                        CollectComputedNamesFromType(parameter.Type, names);
                    }

                    CollectComputedNamesFromType(call.ReturnType, names);
                    break;
                case ConstructSignatureSyntax construct:
                    foreach (var parameter in construct.Parameters)
                    {
                        CollectComputedNamesFromType(parameter.Type, names);
                    }

                    CollectComputedNamesFromType(construct.ReturnType, names);
                    break;
                case IndexSignatureSyntax index:
                    CollectComputedNamesFromType(index.KeyType, names);
                    CollectComputedNamesFromType(index.ValueType, names);
                    break;
            }
        }
    }

    private static void CollectComputedNamesFromType(TypeSyntax? type, HashSet<string> names)
    {
        if (type is null)
        {
            return;
        }

        switch (type)
        {
            case ParenthesizedTypeSyntax parenthesized:
                CollectComputedNamesFromType(parenthesized.Type, names);
                break;
            case ArrayTypeSyntax array:
                CollectComputedNamesFromType(array.ElementType, names);
                break;
            case TupleTypeSyntax tuple:
                foreach (var element in tuple.Elements) CollectComputedNamesFromType(element, names);
                break;
            case UnionTypeSyntax union:
                foreach (var member in union.Types) CollectComputedNamesFromType(member, names);
                break;
            case IntersectionTypeSyntax intersection:
                foreach (var member in intersection.Types) CollectComputedNamesFromType(member, names);
                break;
            case ObjectTypeSyntax objectType:
                CollectComputedNamesFromTypeMembers(objectType.Members, names);
                break;
            case TypeReferenceSyntax reference:
                foreach (var argument in reference.TypeArguments) CollectComputedNamesFromType(argument, names);
                break;
            case TypeOperatorSyntax typeOperator:
                CollectComputedNamesFromType(typeOperator.Type, names);
                break;
            case KeyOfTypeSyntax keyOf:
                CollectComputedNamesFromType(keyOf.Type, names);
                break;
            case IndexedAccessTypeSyntax indexed:
                CollectComputedNamesFromType(indexed.ObjectType, names);
                CollectComputedNamesFromType(indexed.IndexType, names);
                break;
            case ConditionalTypeSyntax conditional:
                CollectComputedNamesFromType(conditional.CheckType, names);
                CollectComputedNamesFromType(conditional.ExtendsType, names);
                CollectComputedNamesFromType(conditional.TrueType, names);
                CollectComputedNamesFromType(conditional.FalseType, names);
                break;
            case MappedTypeSyntax mapped:
                CollectComputedNamesFromType(mapped.Constraint, names);
                CollectComputedNamesFromType(mapped.NameType, names);
                CollectComputedNamesFromType(mapped.Type, names);
                break;
            case FunctionTypeSyntax function:
                foreach (var parameter in function.Parameters) CollectComputedNamesFromType(parameter.Type, names);
                CollectComputedNamesFromType(function.ReturnType, names);
                break;
            case RestTypeSyntax rest:
                CollectComputedNamesFromType(rest.Type, names);
                break;
            case OptionalTypeSyntax optional:
                CollectComputedNamesFromType(optional.Type, names);
                break;
            case NamedTupleMemberSyntax namedTuple:
                CollectComputedNamesFromType(namedTuple.Type, names);
                break;
            case TypePredicateSyntax predicate:
                CollectComputedNamesFromType(predicate.Type, names);
                break;
            case InferTypeSyntax infer:
                CollectComputedNamesFromType(infer.Constraint, names);
                break;
            case ImportTypeSyntax importType:
                CollectComputedNamesFromType(importType.Argument, names);
                CollectComputedNamesFromType(importType.Attributes, names);
                foreach (var argument in importType.TypeArguments) CollectComputedNamesFromType(argument, names);
                break;
            case TypeQuerySyntax query:
                foreach (var argument in query.TypeArguments) CollectComputedNamesFromType(argument, names);
                break;
            case TemplateLiteralTypeSyntax template:
                foreach (var span in template.Spans) CollectComputedNamesFromType(span.Type, names);
                break;
        }
    }

    private static void CollectValueName(NameSyntax name, HashSet<string> names)
    {
        switch (name)
        {
            case ComputedPropertyNameSyntax computed:
                CollectValueExpression(computed.Expression, names);
                break;
            case ObjectBindingPatternSyntax objectPattern:
                foreach (var element in objectPattern.Elements)
                {
                    if (element.PropertyName is not null) CollectValueName(element.PropertyName, names);
                    CollectValueName(element.Name, names);
                    CollectValueExpression(element.Initializer, names);
                }

                break;
            case ArrayBindingPatternSyntax arrayPattern:
                foreach (var element in arrayPattern.Elements)
                {
                    if (element.PropertyName is not null) CollectValueName(element.PropertyName, names);
                    CollectValueName(element.Name, names);
                    CollectValueExpression(element.Initializer, names);
                }

                break;
        }
    }

    private static void CollectValueExpression(ExpressionSyntax? expression, HashSet<string> names)
    {
        if (expression is null) return;
        switch (expression)
        {
            case IdentifierNameSyntax identifierName:
                names.Add(identifierName.Value);
                break;
            case IdentifierExpressionSyntax identifier:
                names.Add(identifier.Value);
                break;
            case PropertyAccessExpressionSyntax access:
                CollectValueExpression(access.Expression, names);
                break;
            case ElementAccessExpressionSyntax element:
                CollectValueExpression(element.Expression, names);
                CollectValueExpression(element.ArgumentExpression, names);
                break;
            case CallExpressionSyntax call:
                CollectValueExpression(call.Expression, names);
                foreach (var argument in call.Arguments) CollectValueExpression(argument, names);
                break;
            case NewExpressionSyntax newExpression:
                CollectValueExpression(newExpression.Expression, names);
                foreach (var argument in newExpression.Arguments) CollectValueExpression(argument, names);
                break;
            case ArrayLiteralExpressionSyntax array:
                foreach (var element in array.Elements) CollectValueExpression(element, names);
                break;
            case ObjectLiteralExpressionSyntax objectLiteral:
                foreach (var property in objectLiteral.Properties)
                {
                    switch (property)
                    {
                        case PropertyAssignmentSyntax assignment:
                            CollectValueName(assignment.Name, names);
                            CollectValueExpression(assignment.Initializer, names);
                            break;
                        case ShorthandPropertyAssignmentSyntax shorthand:
                            names.Add(shorthand.Name.Value);
                            CollectValueExpression(shorthand.Initializer, names);
                            break;
                        case SpreadAssignmentSyntax spread:
                            CollectValueExpression(spread.Expression, names);
                            break;
                        case ClassElementSyntax member:
                            CollectValueClass([], [member], names);
                            break;
                    }
                }

                break;
            case ParenthesizedExpressionSyntax parenthesized:
                CollectValueExpression(parenthesized.Expression, names);
                break;
            case PrefixUnaryExpressionSyntax prefix:
                CollectValueExpression(prefix.Operand, names);
                break;
            case PostfixUnaryExpressionSyntax postfix:
                CollectValueExpression(postfix.Operand, names);
                break;
            case BinaryExpressionSyntax binary:
                CollectValueExpression(binary.Left, names);
                CollectValueExpression(binary.Right, names);
                break;
            case AssignmentExpressionSyntax assignment:
                CollectValueExpression(assignment.Left, names);
                CollectValueExpression(assignment.Right, names);
                break;
            case ConditionalExpressionSyntax conditional:
                CollectValueExpression(conditional.Condition, names);
                CollectValueExpression(conditional.WhenTrue, names);
                CollectValueExpression(conditional.WhenFalse, names);
                break;
            case SpreadElementSyntax spread:
                CollectValueExpression(spread.Expression, names);
                break;
            case TemplateExpressionSyntax template:
                foreach (var span in template.Spans) CollectValueExpression(span.Expression, names);
                break;
            case TaggedTemplateExpressionSyntax tagged:
                CollectValueExpression(tagged.Tag, names);
                CollectValueExpression(tagged.Template, names);
                break;
            case ArrowFunctionSyntax arrow:
                CollectValueParameters(arrow.Parameters, names);
                if (arrow.Body is ExpressionSyntax arrowExpression)
                {
                    CollectValueScopedExpression(arrowExpression, arrow.Parameters, names);
                }
                else if (arrow.Body is BlockSyntax arrowBlock)
                {
                    CollectValueScopedBlock(arrowBlock, arrow.Parameters, names);
                }

                break;
            case FunctionExpressionSyntax function:
                CollectValueParameters(function.Declaration.Parameters, names);
                if (function.Declaration.Body is not null)
                {
                    CollectValueScopedBlock(function.Declaration.Body, function.Declaration.Parameters, names);
                }

                break;
            case ClassExpressionSyntax classExpression:
                foreach (var decorator in classExpression.Decorators)
                {
                    CollectValueExpression(decorator.Expression, names);
                }

                CollectValueClass(classExpression.HeritageClauses, classExpression.Members, names);
                break;
            case AsExpressionSyntax asExpression:
                CollectValueExpression(asExpression.Expression, names);
                break;
            case TypeAssertionExpressionSyntax assertion:
                CollectValueExpression(assertion.Expression, names);
                break;
            case NonNullExpressionSyntax nonNull:
                CollectValueExpression(nonNull.Expression, names);
                break;
            case InstantiationExpressionSyntax instantiation:
                CollectValueExpression(instantiation.Expression, names);
                break;
            case YieldExpressionSyntax yield:
                CollectValueExpression(yield.Expression, names);
                break;
            case JsxElementSyntax jsxElement:
                CollectValueExpression(jsxElement.OpeningElement, names);
                foreach (var child in jsxElement.Children) CollectValueExpression(child, names);
                CollectValueExpression(jsxElement.ClosingElement, names);
                break;
            case JsxSelfClosingElementSyntax jsxSelfClosing:
                CollectValueExpression(jsxSelfClosing.TagName, names);
                CollectValueExpression(jsxSelfClosing.Attributes, names);
                break;
            case JsxOpeningElementSyntax jsxOpening:
                CollectValueExpression(jsxOpening.TagName, names);
                CollectValueExpression(jsxOpening.Attributes, names);
                break;
            case JsxClosingElementSyntax jsxClosing:
                CollectValueExpression(jsxClosing.TagName, names);
                break;
            case JsxAttributesSyntax jsxAttributes:
                foreach (var attribute in jsxAttributes.Attributes)
                {
                    if (attribute is JsxAttributeSyntax { Initializer: not null } jsxAttribute)
                    {
                        CollectValueExpression(jsxAttribute.Initializer, names);
                    }
                    else if (attribute is JsxSpreadAttributeSyntax jsxSpread)
                    {
                        CollectValueExpression(jsxSpread.Expression, names);
                    }
                }

                break;
            case JsxFragmentSyntax fragment:
                foreach (var child in fragment.Children) CollectValueExpression(child, names);
                break;
            case JsxExpressionSyntax { Expression: not null } jsxExpression:
                CollectValueExpression(jsxExpression.Expression, names);
                break;
        }
    }

    private void EmitCjsExportEqualsIfNeeded()
    {
        if (_cjsPlan is { IsActive: true, HasExportEquals: true, ExportEqualsExpression: not null, ExportEqualsAssignment: { } assignment })
        {
            EnterNode(assignment);
            _writer.Write("module.exports = ");
            WriteExpression(_cjsPlan.ExportEqualsExpression);
            _writer.Write(';');
            ExitNode(assignment);
            _writer.WriteLine();
        }
    }
}
