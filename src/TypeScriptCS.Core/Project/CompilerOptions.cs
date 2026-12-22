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
