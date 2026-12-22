namespace TypeScriptCS.Project;

public sealed class CompilerOptions
{
    public string Target { get; set; } = "es5";

    public string Module { get; set; } = "commonjs";

    public string ModuleResolution { get; set; } = "node10";

    public bool Strict { get; set; }

    public bool SkipLibCheck { get; set; }

    public bool Declaration { get; set; }

    public bool DeclarationMap { get; set; }

    public bool EmitDeclarationOnly { get; set; }

    public bool SourceMap { get; set; }

    public bool InlineSources { get; set; }

    public bool NoEmit { get; set; }

    public bool NoEmitOnError { get; set; }

    private string _jsx = "preserve";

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

    public string JsxFactory { get; set; } = "React.createElement";

    public string JsxFragmentFactory { get; set; } = "React.Fragment";

    public string JsxImportSource { get; set; } = "react";

    public string? RootDir { get; set; }

    public string? OutDir { get; set; }

    public string? BaseUrl { get; set; }

    public string? ConfigDirectory { get; set; }

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Paths { get; set; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    public IReadOnlyList<string> Lib { get; set; } = [];
}

public sealed class CompilerProject
{
    public required string ConfigPath { get; init; }

    public required string Directory { get; init; }

    public required CompilerOptions Options { get; init; }

    public required IReadOnlyList<string> SourceFiles { get; init; }
}
