using TypeScriptCS.Diagnostics;
using TypeScriptCS.Project;
using TypeScriptCS.Syntax;
using TypeScriptCS.Text;

namespace TypeScriptCS.Semantic;

public sealed record ModuleImport(string Specifier, string? ResolvedPath, bool IsTypeOnly, TextSpan Span);

internal sealed record ModuleImportTypeReference(
    string RawSpecifier,
    string Specifier,
    TextSpan SpecifierSpan,
    string ResolvedFilePath);

internal enum ExportLookupStatus
{
    Found,
    NotFound,
    Circular,
    MissingModule,
}

internal sealed class ExportBinding(ModuleBinder owner, TypeSymbol? typeSymbol, ValueSymbol? valueSymbol, bool isTypeOnly)
{
    public ModuleBinder Owner { get; } = owner;

    public TypeSymbol? TypeSymbol { get; } = typeSymbol;

    public ValueSymbol? ValueSymbol { get; } = valueSymbol;

    public bool IsTypeOnly { get; } = isTypeOnly;
}

internal readonly record struct ExportLookupResult(ExportLookupStatus Status, ExportBinding? Binding = null)
{
    public static ExportLookupResult NotFound { get; } = new(ExportLookupStatus.NotFound);

    public static ExportLookupResult Circular { get; } = new(ExportLookupStatus.Circular);

    public static ExportLookupResult MissingModule { get; } = new(ExportLookupStatus.MissingModule);
}

internal enum ImportedValueIssue
{
    None,
    Missing,
    OnlyType,
    ExportedTypeOnly,
    Circular,
}

internal sealed record ModuleEdge(
    SyntaxNode Node,
    string RawSpecifier,
    string Specifier,
    TextSpan SpecifierSpan,
    ResolvedModule? Resolution,
    bool IsImport);

internal sealed class SourceModule(
    string filePath,
    SourceText source,
    SourceFileSyntax syntax,
    DiagnosticBag diagnostics,
    bool isGeneratedLibrary = false)
{
    private static readonly string[] ModuleIdExtensions =
        [".d.ts", ".d.mts", ".d.cts", ".tsx", ".mts", ".cts", ".ts"];

    private Dictionary<SyntaxNode, ModuleEdge>? _edges;
    private List<ModuleImport>? _imports;
    private List<ModuleImportTypeReference>? _importTypeReferences;

    public string FilePath { get; } = filePath;

    public SourceText Source { get; } = source;

    public SourceFileSyntax Syntax { get; } = syntax;

    public DiagnosticBag Diagnostics { get; } = diagnostics;

    public bool IsGeneratedLibrary { get; } = isGeneratedLibrary;

    /// <summary>
    /// True for the synthetic module that carries triple-slash reference-path
    /// include diagnostics. Those diagnostics are reported during the semantic
    /// include-processing stage and are not blocking parser syntax errors.
    /// </summary>
    public bool IsReferencePathDiagnosticModule { get; init; }

    public bool IsDeclarationFile { get; } = isGeneratedLibrary || IsDeclarationPath(filePath);

    public bool IsTypeDirectiveFile { get; init; }

    /// <summary>
    /// True when top-level declarations live in an ambient context (declaration files,
    /// ambient external modules, and ambient namespaces). Mirrors the binder's ambient
    /// flag that drives export-context handling in the pinned oracle.
    /// </summary>
    public bool IsAmbientContext { get; init; } = IsDeclarationPath(filePath);

    /// <summary>
    /// True when the container has explicit export declarations or export assignments.
    /// A declaration-only ambient container without them treats declarations as exports.
    /// </summary>
    public bool HasExportDeclarations { get; init; } = HasTopLevelExportDeclarations(syntax.Statements);

    public bool ImplicitlyExportsDeclarations => IsAmbientContext && !HasExportDeclarations;

    /// <summary>
    /// Per-statement implicit-export map for synthetic nested namespace modules that combine
    /// ambient and non-ambient blocks. A null map preserves the module-wide ambient rule.
    /// </summary>
    public IReadOnlySet<StatementSyntax>? ImplicitExportStatements { get; init; }

    public bool IsImplicitlyExported(StatementSyntax statement) =>
        ImplicitExportStatements is { } implicitStatements
            ? implicitStatements.Contains(statement)
            : ImplicitlyExportsDeclarations;

    public ModuleFormat ImpliedNodeFormat { get; set; }

    public bool IsJsonFile { get; set; }

    public bool IsEsmFormat => ImpliedNodeFormat == ModuleFormat.EsModule;

    public Dictionary<string, TypeSymbol> Types { get; } = new(GetInitialSymbolCapacity(syntax.Statements.Count), StringComparer.Ordinal);

    public Dictionary<string, ValueSymbol> Values { get; } = new(GetInitialSymbolCapacity(syntax.Statements.Count), StringComparer.Ordinal);

    /// <summary>
    /// UMD globals declared with <c>export as namespace X</c>. External modules may use
    /// these names in qualified type positions, while value access remains a module-scope
    /// lookup (so the checker can still report TS2686 unless UMD access is enabled).
    /// </summary>
    public Dictionary<string, ModuleBinder> UmdNamespaceTargets { get; } = new(StringComparer.Ordinal);

    public Dictionary<SyntaxNode, ModuleEdge> Edges => _edges ??= new();

    public IReadOnlyList<ModuleImport> Imports =>
        _imports ?? (IReadOnlyList<ModuleImport>)Array.Empty<ModuleImport>();

    internal void AddImport(ModuleImport import) =>
        (_imports ??= new List<ModuleImport>(4)).Add(import);

    public IReadOnlyList<ModuleImportTypeReference> ImportTypeReferences =>
        _importTypeReferences ?? (IReadOnlyList<ModuleImportTypeReference>)Array.Empty<ModuleImportTypeReference>();

    internal void AddImportTypeReference(ModuleImportTypeReference reference)
    {
        _importTypeReferences ??= new List<ModuleImportTypeReference>(4);
        for (var i = 0; i < _importTypeReferences.Count; i++)
        {
            var existing = _importTypeReferences[i];
            if (existing.SpecifierSpan.Start == reference.SpecifierSpan.Start &&
                string.Equals(existing.ResolvedFilePath, reference.ResolvedFilePath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        _importTypeReferences.Add(reference);
    }

    public ModuleBinder Binder { get; set; } = null!;

    public Checker Checker { get; set; } = null!;

    public string ModuleId { get; } = GetModuleId(filePath);

    public static bool IsDeclarationPath(string path) =>
        path.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".d.mts", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".d.cts", StringComparison.OrdinalIgnoreCase);

    internal static bool HasTopLevelExportDeclarations(IReadOnlyList<StatementSyntax> statements)
    {
        for (var i = 0; i < statements.Count; i++)
        {
            if (statements[i] is ExportDeclarationSyntax or ExportAssignmentSyntax)
            {
                return true;
            }
        }

        return false;
    }

    private static int GetInitialSymbolCapacity(int statementCount) =>
        statementCount > 0 ? Math.Min(statementCount, 64) : 0;

    private static string GetModuleId(string path)
    {
        foreach (var extension in ModuleIdExtensions)
        {
            if (path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                path = path[..^extension.Length];
                break;
            }
        }

        return path.Replace('\\', '/');
    }
}

internal sealed class ErrorTypeSymbol(string name, TextSpan span) : TypeSymbol(name, span)
{
    public override TsType Type => ErrorType.Instance;
}

internal sealed class AnyTypeSymbol(string name, TextSpan span) : TypeSymbol(name, span)
{
    public override TsType Type => PrimitiveType.Any;
}

internal sealed class ImportedTypeSymbol(
    ModuleBinder importer,
    ModuleBinder? target,
    string exportName,
    string localName,
    TextSpan span,
    bool isTypeOnlyImport)
    : TypeSymbol(localName, span)
{
    private TsType? _type;
    private bool _resolving;

    public ModuleBinder? Target { get; } = target;

    public string ExportName { get; } = exportName;

    public bool IsTypeOnlyImport { get; } = isTypeOnlyImport;

    public ExportLookupResult LookupTarget() => Target is null
        ? ExportLookupResult.MissingModule
        : importer.Context.LookupExport(Target, ExportName);

    public override TsType Type
    {
        get
        {
            if (_type is not null)
            {
                return _type;
            }

            if (_resolving)
            {
                return new OpaqueType(Name);
            }

            _resolving = true;
            try
            {
                var resolution = LookupTarget();
                _type = resolution.Status == ExportLookupStatus.Found && resolution.Binding?.TypeSymbol is { } symbol
                    ? symbol.Type
                    : ErrorType.Instance;
                return _type;
            }
            finally
            {
                _resolving = false;
            }
        }
    }
}

internal sealed class ImportedValueSymbol(
    ModuleBinder importer,
    ModuleBinder? target,
    string exportName,
    string localName,
    TextSpan span,
    bool isTypeOnlyImport)
    : ValueSymbol(localName, span)
{
    public ModuleBinder Importer { get; } = importer;

    public ModuleBinder? Target { get; } = target;

    public string ExportName { get; } = exportName;

    public bool IsTypeOnlyImport { get; } = isTypeOnlyImport;

    public ImportedValueIssue Issue { get; set; }

    public bool UseSyntheticDefault { get; set; }

    /// <summary>
    /// True for ESM imports of a CommonJS module's default export under node16/node18/
    /// node20/nodenext: the oracle models the default binding as the CJS module namespace
    /// (typeof import("mod")) rather than unwrapping its exported default value.
    /// </summary>
    public bool UseNodeCjsDefaultWrapper { get; set; }
}

internal sealed class NamespaceValueSymbol(
    ModuleBinder? target,
    string localName,
    TextSpan span,
    bool isTypeOnlyImport)
    : ValueSymbol(localName, span)
{
    public ModuleBinder? Target { get; } = target;

    public bool IsTypeOnlyImport { get; } = isTypeOnlyImport;

    public ModuleNamespaceType? NamespaceType { get; } = target is null ? null : new ModuleNamespaceType(target, isTypeOnlyImport);
}

internal sealed class ModuleNamespaceType(ModuleBinder target, bool isTypeOnlyImport, bool isCjsModuleExports = false) : TsType
{
    public ModuleBinder Target { get; } = target;

    public bool IsTypeOnlyImport { get; } = isTypeOnlyImport;

    public bool IsCjsModuleExports { get; } = isCjsModuleExports;

    public override string DisplayName
    {
        get
        {
            // Synthetic nested namespace binders use `file::Namespace` module ids; the
            // pinned checker prints `typeof Namespace`, while real module namespaces print
            // `typeof import("specifier")`.
            var path = Target.Module.FilePath;
            var marker = path.LastIndexOf("::", StringComparison.Ordinal);
            return marker >= 0
                ? $"typeof {path[(marker + 2)..]}"
                : $"typeof import(\"{Target.Module.ModuleId}\")";
        }
    }
}
