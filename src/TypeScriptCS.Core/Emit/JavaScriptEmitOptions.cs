namespace TypeScriptCS.Emit;

public sealed record JavaScriptEmitOptions(string ModuleKind = "esnext", string Target = "es2022")
{
    public bool? UseDefineForClassFields { get; init; }

    public string Jsx { get; init; } = "preserve";

    public string JsxFactory { get; init; } = "React.createElement";

    public string JsxFragmentFactory { get; init; } = "React.Fragment";

    public string JsxImportSource { get; init; } = "react";

    public string ReactNamespace { get; init; } = "React";

    public bool ExperimentalDecorators { get; init; }

    public bool PreserveConstEnums { get; init; }

    public bool NoEmitHelpers { get; init; }

    public bool ImportHelpers { get; init; }

    public bool RewriteRelativeImportExtensions { get; init; }

    public bool EmitDecoratorMetadata { get; init; }

    public string SourceRoot { get; init; } = "";

    public string MapRoot { get; init; } = "";

    public bool IsCommonJs => string.Equals(ModuleKind, "commonjs", StringComparison.OrdinalIgnoreCase);

    public bool IsTargetEsNext => string.Equals(Target, "esnext", StringComparison.OrdinalIgnoreCase);

    public bool EffectiveUseDefineForClassFields => UseDefineForClassFields ?? IsTargetAtLeast(2022);

    public bool IsTargetAtLeast(int year) => TargetVersion >= year;

    public int TargetVersion => Target.Trim().ToLowerInvariant() switch
    {
        "esnext" => int.MaxValue,
        "es6" => 2015,
        var value when value.StartsWith("es", StringComparison.Ordinal) && int.TryParse(value.AsSpan(2), out var parsed) => parsed,
        _ => 2022,
    };
}
