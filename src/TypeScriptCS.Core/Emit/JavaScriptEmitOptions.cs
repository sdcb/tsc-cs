namespace TypeScriptCS.Emit;

public sealed record JavaScriptEmitOptions(string ModuleKind = "esnext", string Target = "es2022")
{
    public bool IsCommonJs => string.Equals(ModuleKind, "commonjs", StringComparison.OrdinalIgnoreCase);
}
