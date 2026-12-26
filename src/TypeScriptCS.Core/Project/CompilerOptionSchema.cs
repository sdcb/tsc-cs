using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Text;

namespace TypeScriptCS.Project;

internal enum CompilerOptionValueKind
{
    Boolean,
    String,
    Number,
    Object,
    List,
    Enum,
}

internal readonly record struct CompilerOptionDeclaration(string Name, CompilerOptionValueKind Kind);

public static class CompilerOptionSchema
{
    // Provenance: option names and JSON value kinds mirror the public declarations in
    // pinned typescript-go internal/tsoptions/declscompiler.go. Keeping the full catalog
    // here lets tsconfig validation recognize options that tscs does not yet implement,
    // matching the oracle instead of reporting them as TS5023.
    private const string Catalog = """
help:Boolean
watch:Boolean
preserveWatchOutput:Boolean
listFiles:Boolean
explainFiles:Boolean
listEmittedFiles:Boolean
pretty:Boolean
traceResolution:Boolean
diagnostics:Boolean
extendedDiagnostics:Boolean
generateCpuProfile:String
generateTrace:String
incremental:Boolean
declaration:Boolean
declarationMap:Boolean
emitDeclarationOnly:Boolean
sourceMap:Boolean
inlineSourceMap:Boolean
noCheck:Boolean
deduplicatePackages:Boolean
noEmit:Boolean
assumeChangesOnlyAffectDirectDependencies:Boolean
locale:String
quiet:Boolean
singleThreaded:Boolean
pprofDir:String
checkers:Number
runExternalCode:Boolean
all:Boolean
version:Boolean
init:Boolean
project:String
showConfig:Boolean
listFilesOnly:Boolean
ignoreConfig:Boolean
target:Enum
module:Enum
lib:List
allowJs:Boolean
checkJs:Boolean
jsx:Enum
outFile:String
outDir:String
rootDir:String
composite:Boolean
tsBuildInfoFile:String
removeComments:Boolean
importHelpers:Boolean
downlevelIteration:Boolean
isolatedModules:Boolean
verbatimModuleSyntax:Boolean
isolatedDeclarations:Boolean
erasableSyntaxOnly:Boolean
libReplacement:Boolean
strict:Boolean
noImplicitAny:Boolean
strictNullChecks:Boolean
strictFunctionTypes:Boolean
strictBindCallApply:Boolean
strictPropertyInitialization:Boolean
strictBuiltinIteratorReturn:Boolean
noImplicitThis:Boolean
useUnknownInCatchVariables:Boolean
alwaysStrict:Boolean
stableTypeOrdering:Boolean
noUnusedLocals:Boolean
noUnusedParameters:Boolean
exactOptionalPropertyTypes:Boolean
noImplicitReturns:Boolean
noFallthroughCasesInSwitch:Boolean
noUncheckedIndexedAccess:Boolean
noImplicitOverride:Boolean
noPropertyAccessFromIndexSignature:Boolean
moduleResolution:Enum
baseUrl:String
paths:Object
rootDirs:List
typeRoots:List
types:List
allowSyntheticDefaultImports:Boolean
esModuleInterop:Boolean
preserveSymlinks:Boolean
allowUmdGlobalAccess:Boolean
moduleSuffixes:List
allowImportingTsExtensions:Boolean
rewriteRelativeImportExtensions:Boolean
resolvePackageJsonExports:Boolean
resolvePackageJsonImports:Boolean
customConditions:List
noUncheckedSideEffectImports:Boolean
sourceRoot:String
mapRoot:String
inlineSources:Boolean
experimentalDecorators:Boolean
emitDecoratorMetadata:Boolean
jsxFactory:String
jsxFragmentFactory:String
jsxImportSource:String
resolveJsonModule:Boolean
allowArbitraryExtensions:Boolean
reactNamespace:String
skipDefaultLibCheck:Boolean
emitBOM:Boolean
newLine:Enum
noErrorTruncation:Boolean
noLib:Boolean
noResolve:Boolean
stripInternal:Boolean
disableSizeLimit:Boolean
disableSourceOfProjectReferenceRedirect:Boolean
disableSolutionSearching:Boolean
disableReferencedProjectLoad:Boolean
noEmitHelpers:Boolean
noEmitOnError:Boolean
preserveConstEnums:Boolean
declarationDir:String
skipLibCheck:Boolean
allowUnusedLabels:Boolean
allowUnreachableCode:Boolean
forceConsistentCasingInFileNames:Boolean
maxNodeModuleJsDepth:Number
useDefineForClassFields:Boolean
plugins:List
moduleDetection:Enum
ignoreDeprecations:String
""";

    private sealed record EnumSpec(IReadOnlySet<string> Accepted, string[] Reported);

    private static readonly Dictionary<string, CompilerOptionDeclaration> Declarations = BuildCatalog();
    private static readonly string[] TargetValues =
    [
        "es6", "es2015", "es2016", "es2017", "es2018", "es2019", "es2020",
        "es2021", "es2022", "es2023", "es2024", "es2025", "esnext",
    ];
    private static readonly string[] ModuleValues =
    [
        "commonjs", "es6", "es2015", "es2020", "es2022", "esnext",
        "node16", "node18", "node20", "nodenext", "preserve",
    ];
    private static readonly string[] ModuleResolutionValues = ["node16", "nodenext", "bundler"];
    private static readonly string[] JsxValues = ["preserve", "react-native", "react-jsx", "react-jsxdev", "react"];
    private static readonly string[] NewLineValues = ["crlf", "lf"];
    private static readonly string[] ModuleDetectionValues = ["auto", "legacy", "force"];
    private static readonly string[] LibValues =
    [
        "es5", "es6", "es2015", "es7", "es2016", "es2017", "es2018", "es2019",
        "es2020", "es2021", "es2022", "es2023", "es2024", "es2025", "esnext",
        "dom", "dom.iterable", "dom.asynciterable", "webworker", "webworker.importscripts",
        "webworker.iterable", "webworker.asynciterable", "scripthost", "es2015.core",
        "es2015.collection", "es2015.generator", "es2015.iterable", "es2015.promise",
        "es2015.proxy", "es2015.reflect", "es2015.symbol", "es2015.symbol.wellknown",
        "es2016.array.include", "es2016.intl", "es2017.arraybuffer", "es2017.date",
        "es2017.object", "es2017.sharedmemory", "es2017.string", "es2017.intl",
        "es2017.typedarrays", "es2018.asyncgenerator", "es2018.asynciterable", "es2018.intl",
        "es2018.promise", "es2018.regexp", "es2019.array", "es2019.object", "es2019.string",
        "es2019.symbol", "es2019.intl", "es2020.bigint", "es2020.date", "es2020.promise",
        "es2020.sharedmemory", "es2020.string", "es2020.symbol.wellknown", "es2020.intl",
        "es2020.number", "es2021.promise", "es2021.string", "es2021.weakref", "es2021.intl",
        "es2022.array", "es2022.error", "es2022.intl", "es2022.object", "es2022.string",
        "es2022.regexp", "es2023.array", "es2023.collection", "es2023.intl",
        "es2024.arraybuffer", "es2024.collection", "es2024.object", "es2024.promise",
        "es2024.regexp", "es2024.sharedmemory", "es2024.string", "es2025.collection",
        "es2025.float16", "es2025.intl", "es2025.iterator", "es2025.promise", "es2025.regexp",
        "esnext.asynciterable", "esnext.symbol", "esnext.bigint", "esnext.weakref",
        "esnext.object", "esnext.regexp", "esnext.string", "esnext.float16", "esnext.iterator",
        "esnext.promise", "esnext.array", "esnext.collection", "esnext.date", "esnext.decorators",
        "esnext.disposable", "esnext.error", "esnext.intl", "esnext.sharedmemory",
        "esnext.temporal", "esnext.typedarrays", "decorators", "decorators.legacy",
    ];
    private static readonly HashSet<string> LibNameSet = new(LibValues, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, EnumSpec> EnumOptions = new(StringComparer.Ordinal)
    {
        ["target"] = new EnumSpec(WithExtra(TargetValues, "es5"), TargetValues),
        ["module"] = new EnumSpec(WithExtra(ModuleValues, "amd", "system", "umd"), ModuleValues),
        ["moduleResolution"] = new EnumSpec(WithExtra(ModuleResolutionValues, "classic", "node", "node10"), ModuleResolutionValues),
        ["jsx"] = new EnumSpec(SetOf(JsxValues), JsxValues),
        ["newLine"] = new EnumSpec(SetOf(NewLineValues), NewLineValues),
        ["moduleDetection"] = new EnumSpec(SetOf(ModuleDetectionValues), ModuleDetectionValues),
    };

    private static readonly HashSet<string> StringListOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "types", "typeRoots", "rootDirs", "customConditions", "moduleSuffixes",
    };
    private static readonly HashSet<string> CommandLineOnlyOptions = new(StringComparer.Ordinal)
    {
        "help", "watch", "locale", "runExternalCode", "showConfig", "listFilesOnly", "ignoreConfig",
    };

    private readonly record struct ObjectProperty(string Name, TextSpan NameSpan, TextSpan ValueSpan);

    public static bool IsAllowedEnumValue(string optionName, string value) =>
        EnumOptions.TryGetValue(optionName, out var spec) && spec.Accepted.Contains(value);

    public static bool TryGetEnumValueError(string optionName, string value, out string error)
    {
        if (!EnumOptions.TryGetValue(optionName, out var spec) || spec.Accepted.Contains(value))
        {
            error = string.Empty;
            return false;
        }

        error = DiagnosticMessages.Format(6046, "--" + optionName, FormatQuotedValues(spec.Reported));
        return true;
    }

    public static bool TryGetLibValueError(string value, out string error)
    {
        if (LibNameSet.Contains(value))
        {
            error = string.Empty;
            return false;
        }

        error = DiagnosticMessages.Format(6046, "--lib", FormatQuotedValues(LibValues));
        return true;
    }

    public static void ValidateConfig(
        JsonElement root,
        byte[] sourceBytes,
        string configPath,
        List<Diagnostic> diagnostics)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var rootProperties = EnumerateObjectProperties(sourceBytes, 0, sourceBytes.Length);
        foreach (var property in root.EnumerateObject())
        {
            var location = FindLocation(rootProperties, property.Name);
            switch (property.Name)
            {
                case "compilerOptions":
                    if (property.Value.ValueKind != JsonValueKind.Object)
                    {
                        Add5024(diagnostics, configPath, location.ValueSpan, property.Name, "object");
                    }
                    else
                    {
                        ValidateCompilerOptions(property.Value, sourceBytes, location.ValueSpan, configPath, diagnostics);
                    }

                    break;
                case "files":
                case "include":
                case "exclude":
                case "references":
                case "contentMappers":
                    if (property.Value.ValueKind != JsonValueKind.Array)
                    {
                        Add5024(diagnostics, configPath, location.ValueSpan, property.Name, "Array");
                    }

                    break;
                case "typeAcquisition":
                    if (property.Value.ValueKind != JsonValueKind.Object)
                    {
                        Add5024(diagnostics, configPath, location.ValueSpan, property.Name, "object");
                    }

                    break;
                case "compileOnSave":
                    if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        Add5024(diagnostics, configPath, location.ValueSpan, property.Name, "boolean");
                    }

                    break;
            }
        }
    }

    private static void ValidateCompilerOptions(
        JsonElement options,
        byte[] sourceBytes,
        TextSpan optionsSpan,
        string configPath,
        List<Diagnostic> diagnostics)
    {
        var properties = EnumerateObjectProperties(sourceBytes, optionsSpan.Start, optionsSpan.End);
        foreach (var property in options.EnumerateObject())
        {
            var location = FindLocation(properties, property.Name);
            if (!Declarations.TryGetValue(property.Name, out var declaration))
            {
                var suggestion = FindSpellingSuggestion(property.Name);
                if (suggestion is not null)
                {
                    diagnostics.Add(new Diagnostic(
                        configPath,
                        location.NameSpan,
                        DiagnosticSeverity.Error,
                        5025,
                        DiagnosticMessages.Format(5025, property.Name, suggestion)));
                }
                else
                {
                    diagnostics.Add(new Diagnostic(
                        configPath,
                        location.NameSpan,
                        DiagnosticSeverity.Error,
                        5023,
                        DiagnosticMessages.Format(5023, property.Name)));
                }

                continue;
            }

            if (CommandLineOnlyOptions.Contains(declaration.Name))
            {
                diagnostics.Add(new Diagnostic(
                    configPath,
                    location.NameSpan,
                    DiagnosticSeverity.Error,
                    6266,
                    DiagnosticMessages.Format(6266, property.Name)));
                continue;
            }

            if (!MatchesKind(property.Value, declaration.Kind))
            {
                Add5024(diagnostics, configPath, location.ValueSpan, property.Name, ExpectedTypeName(declaration.Kind));
                continue;
            }

            if (declaration.Kind == CompilerOptionValueKind.Enum)
            {
                ValidateEnumValue(declaration.Name, property.Value.GetString()!, location.ValueSpan, configPath, diagnostics);
                continue;
            }

            if (declaration.Kind != CompilerOptionValueKind.List)
            {
                continue;
            }

            var elements = EnumerateArrayElements(sourceBytes, location.ValueSpan);
            if (declaration.Name.Equals("lib", StringComparison.OrdinalIgnoreCase))
            {
                ValidateLibElements(property.Value, elements, configPath, diagnostics);
            }
            else if (StringListOptions.Contains(declaration.Name))
            {
                var index = 0;
                foreach (var element in property.Value.EnumerateArray())
                {
                    var elementSpan = index < elements.Count ? elements[index] : location.ValueSpan;
                    if (element.ValueKind != JsonValueKind.String)
                    {
                        Add5024(diagnostics, configPath, elementSpan, declaration.Name, "string");
                    }

                    index++;
                }
            }
        }
    }

    private static void ValidateEnumValue(
        string optionName,
        string value,
        TextSpan span,
        string configPath,
        List<Diagnostic> diagnostics)
    {
        if (!EnumOptions.TryGetValue(optionName, out var spec) ||
            spec.Accepted.Contains(value))
        {
            return;
        }

        diagnostics.Add(new Diagnostic(
            configPath,
            span,
            DiagnosticSeverity.Error,
            6046,
            DiagnosticMessages.Format(6046, "--" + optionName, FormatQuotedValues(spec.Reported))));
    }

    private static void ValidateLibElements(
        JsonElement value,
        IReadOnlyList<TextSpan> elementSpans,
        string configPath,
        List<Diagnostic> diagnostics)
    {
        var index = 0;
        foreach (var element in value.EnumerateArray())
        {
            var elementSpan = index < elementSpans.Count ? elementSpans[index] : default;
            if (element.ValueKind != JsonValueKind.String)
            {
                Add5024(diagnostics, configPath, elementSpan, "lib", "string");
            }
            else if (!LibNameSet.Contains(element.GetString()!))
            {
                diagnostics.Add(new Diagnostic(
                    configPath,
                    elementSpan,
                    DiagnosticSeverity.Error,
                    6046,
                    DiagnosticMessages.Format(6046, "--lib", FormatQuotedValues(LibValues))));
            }

            index++;
        }
    }

    private static bool MatchesKind(JsonElement value, CompilerOptionValueKind kind) =>
        kind switch
        {
            CompilerOptionValueKind.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            CompilerOptionValueKind.String or CompilerOptionValueKind.Enum => value.ValueKind == JsonValueKind.String,
            CompilerOptionValueKind.Number => value.ValueKind == JsonValueKind.Number,
            CompilerOptionValueKind.Object => value.ValueKind == JsonValueKind.Object,
            CompilerOptionValueKind.List => value.ValueKind == JsonValueKind.Array,
            _ => false,
        };

    private static string ExpectedTypeName(CompilerOptionValueKind kind) =>
        kind switch
        {
            CompilerOptionValueKind.Boolean => "boolean",
            CompilerOptionValueKind.String => "string",
            CompilerOptionValueKind.Number => "number",
            CompilerOptionValueKind.Object => "object",
            CompilerOptionValueKind.List => "Array",
            CompilerOptionValueKind.Enum => "enum",
            _ => "unknown",
        };

    private static void Add5024(
        List<Diagnostic> diagnostics,
        string configPath,
        TextSpan span,
        string name,
        string expectedType) =>
        diagnostics.Add(new Diagnostic(
            configPath,
            span,
            DiagnosticSeverity.Error,
            5024,
            DiagnosticMessages.Format(5024, name, expectedType)));

    private static string FormatQuotedValues(IReadOnlyList<string> values) =>
        string.Join(", ", values.Select(static value => "'" + value + "'"));

    private static string? FindSpellingSuggestion(string name)
    {
        var maximumLengthDifference = Math.Max(2, (int)(name.Length * 0.34));
        var bestDistance = Math.Floor(name.Length * 0.4) + 0.9;
        string? best = null;
        foreach (var candidate in Declarations.Values)
        {
            var candidateName = candidate.Name;
            var lengthDifference = Math.Abs(candidateName.Length - name.Length);
            if (candidateName.Length == 0 || lengthDifference > maximumLengthDifference)
            {
                continue;
            }

            if (string.Equals(candidateName, name, StringComparison.Ordinal))
            {
                continue;
            }

            if (candidateName.Length < 3 &&
                !string.Equals(candidateName, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var distance = Levenshtein(name, candidateName);
            if (distance > bestDistance)
            {
                continue;
            }

            if (best is null ||
                distance < bestDistance ||
                distance == bestDistance && string.CompareOrdinal(candidateName, best) < 0)
            {
                best = candidateName;
                bestDistance = distance;
            }
        }

        return best;
    }

    private static int Levenshtein(string left, string right)
    {
        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (var index = 0; index <= right.Length; index++)
        {
            previous[index] = index;
        }

        for (var leftIndex = 1; leftIndex <= left.Length; leftIndex++)
        {
            current[0] = leftIndex;
            for (var rightIndex = 1; rightIndex <= right.Length; rightIndex++)
            {
                var substitution = previous[rightIndex - 1] +
                    (left[leftIndex - 1] == right[rightIndex - 1] ? 0 : 1);
                current[rightIndex] = Math.Min(
                    Math.Min(previous[rightIndex] + 1, current[rightIndex - 1] + 1),
                    substitution);
            }

            (previous, current) = (current, previous);
        }

        return previous[right.Length];
    }

    private static Dictionary<string, CompilerOptionDeclaration> BuildCatalog()
    {
        var result = new Dictionary<string, CompilerOptionDeclaration>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in Catalog.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = line.IndexOf(':');
            if (separator <= 0)
            {
                continue;
            }

            var name = line[..separator].Trim();
            var kind = line[(separator + 1)..].Trim() switch
            {
                "Boolean" => CompilerOptionValueKind.Boolean,
                "String" => CompilerOptionValueKind.String,
                "Number" => CompilerOptionValueKind.Number,
                "Object" => CompilerOptionValueKind.Object,
                "List" or "ListOrElement" => CompilerOptionValueKind.List,
                "Enum" => CompilerOptionValueKind.Enum,
                _ => CompilerOptionValueKind.String,
            };
            result[name] = new CompilerOptionDeclaration(name, kind);
        }

        return result;
    }

    private static HashSet<string> SetOf(IEnumerable<string> values) =>
        new(values, StringComparer.OrdinalIgnoreCase);

    private static HashSet<string> WithExtra(IEnumerable<string> values, params string[] extra) =>
        new(values.Concat(extra), StringComparer.OrdinalIgnoreCase);

    private static ObjectProperty FindLocation(IReadOnlyList<ObjectProperty> properties, string name)
    {
        foreach (var property in properties)
        {
            if (string.Equals(property.Name, name, StringComparison.Ordinal))
            {
                return property;
            }
        }

        return default;
    }

    private static List<ObjectProperty> EnumerateObjectProperties(ReadOnlySpan<byte> source, int start, int end)
    {
        var result = new List<ObjectProperty>();
        var position = SkipJsonTrivia(source, Math.Clamp(start, 0, source.Length), Math.Min(end, source.Length));
        if (position >= end || source[position] != (byte)'{')
        {
            return result;
        }

        position++;
        while (position < end)
        {
            position = SkipJsonTrivia(source, position, end);
            if (position >= end || source[position] == (byte)'}')
            {
                break;
            }

            if (source[position] != (byte)'"')
            {
                break;
            }

            var nameStart = position;
            var nameEnd = ScanJsonString(source, position, end);
            if (nameEnd < 0)
            {
                break;
            }

            var decodedName = DecodeJsonString(source[(nameStart + 1)..(nameEnd - 1)]);
            position = SkipJsonTrivia(source, nameEnd, end);
            if (position >= end || source[position] != (byte)':')
            {
                break;
            }

            position = SkipJsonTrivia(source, position + 1, end);
            var valueStart = position;
            var valueEnd = FindJsonValueEnd(source, position, end);
            if (valueEnd <= valueStart)
            {
                break;
            }

            result.Add(new ObjectProperty(
                decodedName,
                new TextSpan(nameStart, nameEnd - nameStart),
                new TextSpan(valueStart, valueEnd - valueStart)));

            position = SkipJsonTrivia(source, valueEnd, end);
            if (position < end && source[position] == (byte)',')
            {
                position++;
                continue;
            }

            break;
        }

        return result;
    }

    private static List<TextSpan> EnumerateArrayElements(ReadOnlySpan<byte> source, TextSpan arraySpan)
    {
        var result = new List<TextSpan>();
        var start = Math.Clamp(arraySpan.Start, 0, source.Length);
        var end = Math.Clamp(arraySpan.End, start, source.Length);
        var position = SkipJsonTrivia(source, start, end);
        if (position >= end || source[position] != (byte)'[')
        {
            return result;
        }

        position++;
        while (position < end)
        {
            position = SkipJsonTrivia(source, position, end);
            if (position >= end || source[position] == (byte)']')
            {
                break;
            }

            var valueStart = position;
            var valueEnd = FindJsonValueEnd(source, position, end);
            if (valueEnd <= valueStart)
            {
                break;
            }

            result.Add(new TextSpan(valueStart, valueEnd - valueStart));
            position = SkipJsonTrivia(source, valueEnd, end);
            if (position < end && source[position] == (byte)',')
            {
                position++;
                continue;
            }

            break;
        }

        return result;
    }

    private static int FindJsonValueEnd(ReadOnlySpan<byte> source, int start, int end)
    {
        if (start >= end)
        {
            return start;
        }

        var first = source[start];
        if (first == (byte)'"')
        {
            return ScanJsonString(source, start, end);
        }

        if (first is (byte)'{' or (byte)'[')
        {
            var depth = 0;
            var position = start;
            while (position < end)
            {
                var current = source[position];
                if (current == (byte)'"')
                {
                    position = ScanJsonString(source, position, end);
                    if (position < 0)
                    {
                        return end;
                    }

                    continue;
                }

                if (current == (byte)'/' && position + 1 < end)
                {
                    if (source[position + 1] == (byte)'/')
                    {
                        position += 2;
                        while (position < end && source[position] is not ((byte)'\r' or (byte)'\n'))
                        {
                            position++;
                        }

                        continue;
                    }

                    if (source[position + 1] == (byte)'*')
                    {
                        position += 2;
                        while (position + 1 < end &&
                               !(source[position] == (byte)'*' && source[position + 1] == (byte)'/'))
                        {
                            position++;
                        }

                        position = Math.Min(end, position + 2);
                        continue;
                    }
                }

                if (current is (byte)'{' or (byte)'[')
                {
                    depth++;
                }
                else if (current is (byte)'}' or (byte)']')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return position + 1;
                    }
                }

                position++;
            }

            return end;
        }

        var scalarEnd = start;
        while (scalarEnd < end && source[scalarEnd] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)',' or (byte)'}' or (byte)']'))
        {
            scalarEnd++;
        }

        return scalarEnd;
    }

    private static int ScanJsonString(ReadOnlySpan<byte> source, int start, int end)
    {
        if (start >= end || source[start] != (byte)'"')
        {
            return -1;
        }

        var position = start + 1;
        while (position < end)
        {
            var current = source[position];
            if (current == (byte)'\\')
            {
                position += 2;
                continue;
            }

            if (current == (byte)'"')
            {
                return position + 1;
            }

            position++;
        }

        return -1;
    }

    private static int SkipJsonTrivia(ReadOnlySpan<byte> source, int position, int end)
    {
        while (position < end)
        {
            if (position == 0 && source.Length >= 3 &&
                source[0] == 0xEF && source[1] == 0xBB && source[2] == 0xBF)
            {
                position = 3;
                continue;
            }

            var current = source[position];
            if (current is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                position++;
                continue;
            }

            if (current == (byte)'/' && position + 1 < end)
            {
                if (source[position + 1] == (byte)'/')
                {
                    position += 2;
                    while (position < end && source[position] is not ((byte)'\r' or (byte)'\n'))
                    {
                        position++;
                    }

                    continue;
                }

                if (source[position + 1] == (byte)'*')
                {
                    position += 2;
                    while (position + 1 < end &&
                           !(source[position] == (byte)'*' && source[position + 1] == (byte)'/'))
                    {
                        position++;
                    }

                    position = Math.Min(end, position + 2);
                    continue;
                }
            }

            break;
        }

        return position;
    }

    private static string DecodeJsonString(ReadOnlySpan<byte> raw)
    {
        if (raw.IndexOf((byte)'\\') < 0)
        {
            return Encoding.UTF8.GetString(raw);
        }

        var builder = new StringBuilder(raw.Length);
        for (var index = 0; index < raw.Length; index++)
        {
            var current = raw[index];
            if (current != (byte)'\\' || index + 1 >= raw.Length)
            {
                builder.Append((char)current);
                continue;
            }

            var escaped = raw[++index];
            switch (escaped)
            {
                case (byte)'"': builder.Append('"'); break;
                case (byte)'\\': builder.Append('\\'); break;
                case (byte)'/': builder.Append('/'); break;
                case (byte)'b': builder.Append('\b'); break;
                case (byte)'f': builder.Append('\f'); break;
                case (byte)'n': builder.Append('\n'); break;
                case (byte)'r': builder.Append('\r'); break;
                case (byte)'t': builder.Append('\t'); break;
                case (byte)'u' when index + 4 < raw.Length:
                    var value = 0;
                    for (var digit = 1; digit <= 4; digit++)
                    {
                        var hex = raw[index + digit];
                        value = (value << 4) | (hex <= (byte)'9' ? hex - (byte)'0' : (hex | 0x20) - (byte)'a' + 10);
                    }

                    builder.Append((char)value);
                    index += 4;
                    break;
                default:
                    builder.Append((char)escaped);
                    break;
            }
        }

        return builder.ToString();
    }
}

