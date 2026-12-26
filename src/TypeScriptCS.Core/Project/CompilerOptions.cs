namespace TypeScriptCS.Project;

public sealed class CompilerOptions
{
    private string? _target;
    private string? _module;
    private string? _moduleResolution;
    private string _jsx = "preserve";
    private IReadOnlyList<string>? _types;
    private IReadOnlyList<string>? _typeRoots;

    // Mirrors internal/core/compileroptions.go GetEmitScriptTarget in the pinned
    // typescript-go oracle: an omitted target defaults to ScriptTargetLatestStandard (ES2025).
    public string Target
    {
        get => _target ?? "es2025";
        set
        {
            _target = value.ToLowerInvariant();
            HasExplicitTarget = true;
        }
    }

    public bool HasExplicitTarget { get; private set; }

    // Mirrors GetEmitModuleKind: when module is omitted it is derived from the effective
    // target rather than unconditionally falling back to CommonJS.
    public string Module
    {
        get => _module ?? GetDefaultModuleKind(Target);
        set
        {
            _module = value.ToLowerInvariant();
            HasExplicitModule = true;
        }
    }

    public bool HasExplicitModule { get; private set; }

    // Mirrors GetModuleResolutionKind: node16/node18/node20 imply node16, nodenext implies
    // nodenext, and all remaining module kinds default to bundler in the pinned oracle.
    public string ModuleResolution
    {
        get => _moduleResolution ?? GetDefaultModuleResolution(Module);
        set
        {
            _moduleResolution = value.ToLowerInvariant();
            HasExplicitModuleResolution = true;
        }
    }

    public bool HasExplicitModuleResolution { get; private set; }

    // Nullable properties record whether a boolean option was omitted, so callers can apply
    // the pinned oracle's per-option defaults without losing explicit false values.
    public bool? Strict { get; set; }

    public bool? NoImplicitAny { get; set; }

    public bool? StrictNullChecks { get; set; }

    public bool? StrictPropertyInitialization { get; set; }

    // Mirrors core.CompilerOptions.NoUncheckedIndexedAccess (Tristate): omitted stays
    // disabled, and an explicit false overrides an inherited true value.
    public bool? NoUncheckedIndexedAccess { get; set; }

    public bool? ExactOptionalPropertyTypes { get; set; }

    public bool? NoUncheckedSideEffectImports { get; set; }

    public bool? AllowUnusedLabels { get; set; }

    public bool? AllowUnreachableCode { get; set; }

    public bool NoFallthroughCasesInSwitch { get; set; }

    public bool ErasableSyntaxOnly { get; set; }

    public bool? IsolatedModules { get; set; }

    public bool? VerbatimModuleSyntax { get; set; }

    public bool? AllowSyntheticDefaultImports { get; set; }

    public bool? EsModuleInterop { get; set; }

    public bool? UseDefineForClassFields { get; set; }

    public bool? ExperimentalDecorators { get; set; }

    public bool? EmitDecoratorMetadata { get; set; }

    public bool? ResolveJsonModule { get; set; }

    public bool? ResolvePackageJsonExports { get; set; }

    public bool? ResolvePackageJsonImports { get; set; }

    public bool? PreserveConstEnums { get; set; }

    public bool? Composite { get; set; }

    public IReadOnlyList<string> CustomConditions { get; set; } = [];

    public IReadOnlyList<string> ModuleSuffixes { get; set; } = [];

    public IReadOnlyList<string> RootDirs { get; set; } = [];

    public bool SkipLibCheck { get; set; }

    public bool SkipDefaultLibCheck { get; set; }

    public bool AllowJs { get; set; }

    public bool NoLib { get; set; }

    public bool Declaration { get; set; }

    public bool DeclarationMap { get; set; }

    public bool EmitDeclarationOnly { get; set; }

    public bool SourceMap { get; set; }

    public bool InlineSourceMap { get; set; }

    public bool InlineSources { get; set; }

    public bool RemoveComments { get; set; }

    public bool EmitBOM { get; set; }

    public string? SourceRoot { get; set; }

    public string? MapRoot { get; set; }

    public string? NewLine { get; set; }

    public bool NoEmit { get; set; }

    public bool NoEmitOnError { get; set; }

    public bool NoCheck { get; set; }

    public bool NoResolve { get; set; }

    public bool NoEmitHelpers { get; set; }

    public bool NoImplicitReturns { get; set; }

    public bool NoUnusedLocals { get; set; }

    public bool ImportHelpers { get; set; }

    public bool AllowImportingTsExtensions { get; set; }

    // Upstream core.CompilerOptions.RewriteRelativeImportExtensions: emits relative
    // TypeScript import specifiers with their JavaScript output extensions.
    public bool RewriteRelativeImportExtensions { get; set; }

    public string Jsx
    {
        get => _jsx;
        set
        {
            _jsx = value;
            HasExplicitJsx = true;
        }
    }

    // Upstream outputpaths.GetOutputExtension only uses the .jsx extension when the jsx
    // mode is explicitly preserve; an unset jsx option still preserves syntax but uses .js.
    public bool HasExplicitJsx { get; private set; }

    // Omitted JSX factory/import-source values stay empty here; the JavaScript emitter applies
    // the React.createElement / React.Fragment / "react" fallbacks (matching the pinned oracle's
    // zero-valued compiler options).
    public string JsxFactory { get; set; } = string.Empty;

    public string JsxFragmentFactory { get; set; } = string.Empty;

    public string JsxImportSource { get; set; } = string.Empty;

    public string ReactNamespace { get; set; } = "React";

    public string? RootDir { get; set; }

    public string? OutDir { get; set; }

    public string? DeclarationDir { get; set; }

    public string? BaseUrl { get; set; }

    // The directory of the config file that supplied `paths`. Relative path mappings
    // use baseUrl when present, otherwise this directory (matching typescript-go's
    // pathsBasePath handling across extended configs).
    public string? PathsBasePath { get; set; }

    public string? ConfigDirectory { get; set; }

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Paths { get; set; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    private IReadOnlyList<string> _lib = [];

    public IReadOnlyList<string> Lib
    {
        get => _lib;
        set
        {
            _lib = value;
            HasExplicitLib = true;
        }
    }

    // Upstream keeps the distinction between an omitted `lib` option (use the target
    // default library) and an explicit empty `lib: []` (load only reference directives).
    public bool HasExplicitLib { get; private set; }

    // Explicit `types` entries requested by tsconfig. Omitted types keep the existing
    // behavior (no automatic type-package roots), while an explicit empty list selects none.
    public IReadOnlyList<string> Types
    {
        get => _types ?? [];
        set
        {
            _types = value;
            HasExplicitTypes = true;
        }
    }

    public bool HasExplicitTypes { get; private set; }

    // `typeRoots` entries are resolved to absolute paths when each config layer is applied.
    public IReadOnlyList<string> TypeRoots
    {
        get => _typeRoots ?? [];
        set
        {
            _typeRoots = value;
            HasExplicitTypeRoots = true;
        }
    }

    public bool HasExplicitTypeRoots { get; private set; }

    public bool EffectiveStrict => Strict != false;

    public bool EffectiveNoImplicitAny => NoImplicitAny ?? EffectiveStrict;

    public bool EffectiveStrictNullChecks => StrictNullChecks ?? EffectiveStrict;

    public bool EffectiveStrictPropertyInitialization =>
        EffectiveStrictNullChecks && (StrictPropertyInitialization ?? EffectiveStrict);

    public bool EffectiveNoUncheckedIndexedAccess => NoUncheckedIndexedAccess == true;

    public bool EffectiveExactOptionalPropertyTypes => ExactOptionalPropertyTypes == true;

    // Matches NoUncheckedSideEffectImports.IsTrueOrUnknown() in the pinned oracle.
    public bool EffectiveNoUncheckedSideEffectImports => NoUncheckedSideEffectImports != false;

    public bool EffectiveIsolatedModules => IsolatedModules == true || VerbatimModuleSyntax == true;

    public bool EffectiveVerbatimModuleSyntax => VerbatimModuleSyntax == true;

    // The pinned typescript-go oracle always enables ESM/CommonJS interop; explicit false is
    // rejected as a removed option (TS5108).
    public bool EffectiveAllowSyntheticDefaultImports => AllowSyntheticDefaultImports != false;

    public bool EffectiveEsModuleInterop => EsModuleInterop != false;

    public bool EffectiveUseDefineForClassFields => UseDefineForClassFields ?? IsTargetAtLeast(2022);

    public bool EffectiveExperimentalDecorators => ExperimentalDecorators == true;

    public bool EffectiveEmitDecoratorMetadata => EmitDecoratorMetadata == true;

    public bool EffectiveResolveJsonModule => ResolveJsonModule ?? (
        Module is "node20" or "nodenext" || ModuleResolution == "bundler");

    public bool EffectiveResolvePackageJsonExports => ResolvePackageJsonExports != false;

    public bool EffectiveResolvePackageJsonImports => ResolvePackageJsonImports != false;

    public string EffectiveModuleKind => Module;

    public string EffectiveModuleResolutionKind
    {
        get
        {
            var normalized = ModuleResolution;
            // TS7 removed node10/classic/node resolution values. The oracle reports TS5108 for
            // them while using the inferred default resolution for downstream behavior.
            return normalized is "node10" or "classic" or "node"
                ? GetDefaultModuleResolution(Module)
                : normalized;
        }
    }

    public bool IsTargetAtLeast(int year) => TargetVersion >= year;

    public int TargetVersion => Target switch
    {
        "esnext" => int.MaxValue,
        "es6" => 2015,
        var value when value.StartsWith("es", StringComparison.Ordinal) && int.TryParse(value.AsSpan(2), out var parsed) => parsed,
        _ => 2025,
    };

    public bool HasCompositeOrDeclaration => Declaration || Composite == true;

    internal static string GetDefaultModuleKind(string target)
    {
        var normalized = target.Trim().ToLowerInvariant();
        if (normalized == "esnext")
        {
            return "esnext";
        }

        var year = normalized == "es6"
            ? 2015
            : normalized.StartsWith("es", StringComparison.Ordinal) && int.TryParse(normalized.AsSpan(2), out var parsed)
                ? parsed
                : 2025;
        return year switch
        {
            >= 2022 => "es2022",
            >= 2020 => "es2020",
            >= 2015 => "es2015",
            _ => "commonjs",
        };
    }

    internal static string GetDefaultModuleResolution(string module)
    {
        var normalized = module.Trim().ToLowerInvariant();
        return normalized switch
        {
            "node16" or "node18" or "node20" => "node16",
            "nodenext" => "nodenext",
            _ => "bundler",
        };
    }
}

public sealed class CompilerProject
{
    public required string ConfigPath { get; init; }

    public required string Directory { get; init; }

    public required CompilerOptions Options { get; init; }

    public required IReadOnlyList<string> SourceFiles { get; init; }

    public IReadOnlyDictionary<string, string> FileInclusionReasons { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlySet<string> TypeDirectiveFiles { get; init; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<TypeScriptCS.Diagnostics.Diagnostic> ConfigDiagnostics { get; init; } = [];
}
