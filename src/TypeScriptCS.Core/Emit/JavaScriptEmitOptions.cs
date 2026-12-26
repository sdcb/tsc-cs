using System.Runtime.CompilerServices;

namespace TypeScriptCS.Emit;

public sealed record JavaScriptEmitOptions(string ModuleKind = "esnext", string Target = "es2022")
{
    internal sealed record ParsedOptions(
        bool IsCommonJs,
        bool IsTargetEsNext,
        int TargetVersion,
        bool EffectiveUseDefineForClassFields,
        string JsxMode);

    private static readonly ConditionalWeakTable<JavaScriptEmitOptions, ParsedOptions> ParsedOptionsCache = new();

    private static readonly ConditionalWeakTable<JavaScriptEmitOptions, ParsedOptions>.CreateValueCallback ParsedOptionsFactory =
        static options =>
        {
            var targetVersion = ParseTargetVersion(options.Target);
            var jsxMode = (options.Jsx ?? "preserve").Trim().ToLowerInvariant();
            return new ParsedOptions(
                string.Equals(options.ModuleKind, "commonjs", StringComparison.OrdinalIgnoreCase),
                string.Equals(options.Target, "esnext", StringComparison.OrdinalIgnoreCase),
                targetVersion,
                options.UseDefineForClassFields ?? targetVersion >= 2022,
                jsxMode);
        };

    internal ParsedOptions Parsed => ParsedOptionsCache.GetValue(this, ParsedOptionsFactory);

    public bool? UseDefineForClassFields { get; init; }

    public string Jsx { get; init; } = "preserve";

    public string JsxFactory { get; init; } = "React.createElement";

    public string JsxFragmentFactory { get; init; } = "React.Fragment";

    public string JsxImportSource { get; init; } = "react";

    public string ReactNamespace { get; init; } = "React";

    public bool ExperimentalDecorators { get; init; }

    public bool PreserveConstEnums { get; init; }

    public bool InlineConstEnums { get; init; } = true;

    public bool InlineSourceMap { get; init; }

    public bool RemoveComments { get; init; }

    public string NewLine { get; init; } = "\n";

    public bool NoEmitHelpers { get; init; }

    public bool ImportHelpers { get; init; }

    public bool RewriteRelativeImportExtensions { get; init; }

    public bool EmitDecoratorMetadata { get; init; }

    public string SourceRoot { get; init; } = "";

    public string MapRoot { get; init; } = "";

    public bool IsCommonJs => Parsed.IsCommonJs;

    public bool IsTargetEsNext => Parsed.IsTargetEsNext;

    public bool EffectiveUseDefineForClassFields => Parsed.EffectiveUseDefineForClassFields;

    public bool IsTargetAtLeast(int year) => Parsed.TargetVersion >= year;

    public int TargetVersion => Parsed.TargetVersion;

    private static int ParseTargetVersion(string target) => target.Trim().ToLowerInvariant() switch
    {
        "esnext" => int.MaxValue,
        "es6" => 2015,
        var value when value.StartsWith("es", StringComparison.Ordinal) && int.TryParse(value.AsSpan(2), out var parsed) => parsed,
        _ => 2022,
    };
}
