namespace TypeScriptCS.Conformance;

internal enum OptionValueKind
{
    Boolean,
    Target,
    Module,
    ModuleResolution,
    ModuleDetection,
    Jsx,
    String,
    List,
    RelativePath,
    RootDirectory,
    HarnessBoolean,
}

internal sealed record OptionSpec(string Name, OptionValueKind Kind, bool Vary, string? TsConfigName)
{
    internal bool IsCompilerOption => Kind != OptionValueKind.HarnessBoolean;
}

internal sealed class ExpandedConfiguration
{
    public required string Name { get; init; }
    public required IReadOnlyDictionary<string, string> VaryingValues { get; init; }
    public required IReadOnlyDictionary<string, string> Values { get; init; }
}

internal sealed class ConfigurationExpansion
{
    public List<ExpandedConfiguration> Configurations { get; } = [];
    public SkipReason? GlobalSkip { get; set; }
    public List<string> UnsupportedDirectives { get; init; } = [];
}

internal static class OptionCatalog
{
    internal static readonly OptionSpec[] All =
    [
        new("target", OptionValueKind.Target, true, "target"),
        new("module", OptionValueKind.Module, true, "module"),
        new("moduleresolution", OptionValueKind.ModuleResolution, true, "moduleResolution"),
        new("moduledetection", OptionValueKind.ModuleDetection, true, "moduleDetection"),
        new("strict", OptionValueKind.Boolean, true, "strict"),
        new("strictnullchecks", OptionValueKind.Boolean, true, "strictNullChecks"),
        new("strictfunctiontypes", OptionValueKind.Boolean, true, "strictFunctionTypes"),
        new("strictbindcallapply", OptionValueKind.Boolean, true, "strictBindCallApply"),
        new("strictbuiltiniteratorreturn", OptionValueKind.Boolean, true, "strictBuiltinIteratorReturn"),
        new("strictpropertyinitialization", OptionValueKind.Boolean, true, "strictPropertyInitialization"),
        new("noimplicitany", OptionValueKind.Boolean, true, "noImplicitAny"),
        new("noimplicitthis", OptionValueKind.Boolean, true, "noImplicitThis"),
        new("noimplicitreturns", OptionValueKind.Boolean, true, "noImplicitReturns"),
        new("noimplicitoverride", OptionValueKind.Boolean, true, "noImplicitOverride"),
        new("nofallthroughcasesinswitch", OptionValueKind.Boolean, true, "noFallthroughCasesInSwitch"),
        new("exactoptionalpropertytypes", OptionValueKind.Boolean, true, "exactOptionalPropertyTypes"),
        new("nouncheckedindexedaccess", OptionValueKind.Boolean, true, "noUncheckedIndexedAccess"),
        new("nouncheckedsideeffectimports", OptionValueKind.Boolean, true, "noUncheckedSideEffectImports"),
        new("nopropertyaccessfromindexsignature", OptionValueKind.Boolean, true, "noPropertyAccessFromIndexSignature"),
        new("nounusedlocals", OptionValueKind.Boolean, true, "noUnusedLocals"),
        new("nounusedparameters", OptionValueKind.Boolean, true, "noUnusedParameters"),
        new("useunknownincatchvariables", OptionValueKind.Boolean, true, "useUnknownInCatchVariables"),
        new("usedefineforclassfields", OptionValueKind.Boolean, true, "useDefineForClassFields"),
        new("preserveconstenums", OptionValueKind.Boolean, true, "preserveConstEnums"),
        new("removecomments", OptionValueKind.Boolean, true, "removeComments"),
        new("esmoduleinterop", OptionValueKind.Boolean, true, "esModuleInterop"),
        new("allowsyntheticdefaultimports", OptionValueKind.Boolean, true, "allowSyntheticDefaultImports"),
        new("forceconsistentcasinginfilenames", OptionValueKind.Boolean, true, "forceConsistentCasingInFileNames"),
        new("isolatedmodules", OptionValueKind.Boolean, true, "isolatedModules"),
        new("isolateddeclarations", OptionValueKind.Boolean, true, "isolatedDeclarations"),
        new("verbatimmodulesyntax", OptionValueKind.Boolean, true, "verbatimModuleSyntax"),
        new("erasablesyntaxonly", OptionValueKind.Boolean, true, "erasableSyntaxOnly"),
        new("allowunreachablecode", OptionValueKind.Boolean, true, "allowUnreachableCode"),
        new("allowunusedlabels", OptionValueKind.Boolean, true, "allowUnusedLabels"),
        new("allowumdglobalaccess", OptionValueKind.Boolean, true, "allowUmdGlobalAccess"),
        new("noresolve", OptionValueKind.Boolean, true, "noResolve"),
        new("downleveliteration", OptionValueKind.Boolean, true, "downlevelIteration"),
        new("noemithelpers", OptionValueKind.Boolean, true, "noEmitHelpers"),
        new("importhelpers", OptionValueKind.Boolean, true, "importHelpers"),
        new("preservesymlinks", OptionValueKind.Boolean, true, "preserveSymlinks"),
        new("experimentaldecorators", OptionValueKind.Boolean, true, "experimentalDecorators"),
        new("emitdecoratormetadata", OptionValueKind.Boolean, true, "emitDecoratorMetadata"),
        new("skiplibcheck", OptionValueKind.Boolean, true, "skipLibCheck"),
        new("skipdefaultlibcheck", OptionValueKind.Boolean, true, "skipDefaultLibCheck"),
        new("noerrortruncation", OptionValueKind.Boolean, true, "noErrorTruncation"),
        new("declaration", OptionValueKind.Boolean, true, "declaration"),
        new("declarationmap", OptionValueKind.Boolean, true, "declarationMap"),
        new("emitdeclarationonly", OptionValueKind.Boolean, true, "emitDeclarationOnly"),
        new("sourcemap", OptionValueKind.Boolean, true, "sourceMap"),
        new("inlinesources", OptionValueKind.Boolean, true, "inlineSources"),
        new("noemit", OptionValueKind.Boolean, true, "noEmit"),
        new("noemitonerror", OptionValueKind.Boolean, true, "noEmitOnError"),
        new("nolib", OptionValueKind.Boolean, true, "noLib"),
        new("resolvejsonmodule", OptionValueKind.Boolean, true, "resolveJsonModule"),
        new("alwaysstrict", OptionValueKind.Boolean, true, "alwaysStrict"),
        new("lib", OptionValueKind.List, false, "lib"),
        new("outdir", OptionValueKind.RelativePath, false, "outDir"),
        new("rootdir", OptionValueKind.RootDirectory, false, "rootDir"),
        new("declarationdir", OptionValueKind.RelativePath, false, "declarationDir"),
        new("jsx", OptionValueKind.Jsx, true, "jsx"),
        new("jsxfactory", OptionValueKind.String, false, "jsxFactory"),
        new("jsxfragmentfactory", OptionValueKind.String, false, "jsxFragmentFactory"),
        new("jsximportsource", OptionValueKind.String, false, "jsxImportSource"),
        new("reactnamespace", OptionValueKind.String, false, "reactNamespace"),
        new("sourceroot", OptionValueKind.String, false, "sourceRoot"),
        new("maproot", OptionValueKind.String, false, "mapRoot"),
        new("noimplicitreferences", OptionValueKind.HarnessBoolean, false, null),
        new("notypesandsymbols", OptionValueKind.HarnessBoolean, false, null),
    ];

    internal static readonly IReadOnlyDictionary<string, OptionSpec> ByName =
        All.ToDictionary(static spec => spec.Name, StringComparer.Ordinal);

    internal static readonly HashSet<string> StructuralDirectiveNames = new(StringComparer.Ordinal)
    {
        "filename",
        "currentdirectory",
        "symlink",
        "link",
    };

    internal static readonly HashSet<string> LayoutDirectiveNames = new(StringComparer.Ordinal)
    {
        "currentdirectory",
        "symlink",
        "link",
    };

    internal static readonly HashSet<string> KnownDirectiveNames =
        new(ByName.Keys.Concat(StructuralDirectiveNames), StringComparer.Ordinal);

    private static readonly HashSet<string> SupportedTargets = new(StringComparer.Ordinal)
    {
        "es6", "es2015", "es2016", "es2017", "es2018", "es2019", "es2020", "es2021", "es2022",
        "es2023", "es2024", "es2025", "esnext",
    };

    private static readonly HashSet<string> RemovedTargets = new(StringComparer.Ordinal) { "es3", "es5" };

    private static readonly HashSet<string> SupportedModules = new(StringComparer.Ordinal)
    {
        "commonjs", "es6", "es2015", "es2020", "es2022", "esnext", "node16", "node18", "node20",
        "nodenext", "preserve",
    };

    private static readonly HashSet<string> RemovedModules = new(StringComparer.Ordinal) { "amd", "umd", "system" };

    private static readonly HashSet<string> SupportedModuleResolutions = new(StringComparer.Ordinal)
    {
        "node16", "nodenext", "bundler",
    };

    private static readonly HashSet<string> RemovedModuleResolutions = new(StringComparer.Ordinal)
    {
        "classic", "node", "node10",
    };

    private static readonly HashSet<string> SupportedModuleDetections = new(StringComparer.Ordinal)
    {
        "auto", "legacy", "force",
    };

    private static readonly HashSet<string> SupportedJsx = new(StringComparer.Ordinal)
    {
        "preserve", "react", "react-native", "react-jsx", "react-jsxdev",
    };

    private static readonly HashSet<string> SupportedLibs = new(StringComparer.Ordinal)
    {
        "es5", "es6", "es2015", "es7", "es2016", "es2017", "es2018", "es2019", "es2020", "es2021",
        "es2022", "es2023", "es2024", "es2025", "esnext", "dom", "dom.iterable", "dom.asynciterable",
        "webworker", "webworker.importscripts", "webworker.iterable", "webworker.asynciterable", "scripthost",
        "es2015.core", "es2015.collection", "es2015.generator", "es2015.iterable", "es2015.promise",
        "es2015.proxy", "es2015.reflect", "es2015.symbol", "es2015.symbol.wellknown", "es2016.array.include",
        "es2016.intl", "es2017.arraybuffer", "es2017.date", "es2017.object", "es2017.sharedmemory",
        "es2017.string", "es2017.intl", "es2017.typedarrays", "es2018.asyncgenerator", "es2018.asynciterable",
        "esnext.asynciterable", "es2018.intl", "es2018.promise", "es2018.regexp", "es2019.array",
        "es2019.object", "es2019.string", "es2019.symbol", "esnext.symbol", "es2019.intl", "es2020.bigint",
        "esnext.bigint", "es2020.date", "es2020.promise", "es2020.sharedmemory", "es2020.string",
        "es2020.symbol.wellknown", "es2020.intl", "es2020.number", "es2021.promise", "es2021.string",
        "es2021.weakref", "esnext.weakref", "es2021.intl", "es2022.array", "es2022.error", "es2022.intl",
        "es2022.object", "es2022.string", "es2022.regexp", "es2023.array", "es2023.collection", "es2023.intl",
        "es2024.arraybuffer", "es2024.collection", "es2024.object", "esnext.object", "es2024.promise",
        "es2024.regexp", "esnext.regexp", "es2024.sharedmemory", "es2024.string", "esnext.string",
        "es2025.collection", "es2025.float16", "esnext.float16", "es2025.intl", "es2025.iterator",
        "esnext.iterator", "es2025.promise", "esnext.promise", "es2025.regexp", "esnext.array",
        "esnext.collection", "esnext.date", "esnext.decorators", "esnext.disposable", "esnext.error",
        "esnext.intl", "esnext.sharedmemory", "esnext.temporal", "esnext.typedarrays", "decorators",
        "decorators.legacy",
    };

    internal static ConfigurationExpansion Expand(ParsedTestContainer container)
    {
        var result = new ConfigurationExpansion();
        var unsupported = container.CompilerSettings.Keys
            .Where(name => !ByName.ContainsKey(name))
            .Order(StringComparer.Ordinal)
            .ToArray();
        result.UnsupportedDirectives.AddRange(unsupported);
        if (unsupported.Length > 0)
        {
            result.GlobalSkip = new SkipReason
            {
                Code = "unsupported-directive",
                Detail = string.Join(", ", unsupported.Select(name => $"@{name}")),
            };
            return result;
        }

        var fixedValues = new Dictionary<string, string>(StringComparer.Ordinal);
        var varyingOptions = new List<(OptionSpec Spec, List<string> Values)>();
        foreach (var spec in All)
        {
            if (!container.CompilerSettings.TryGetValue(spec.Name, out var rawValue))
            {
                continue;
            }

            if (spec.Vary)
            {
                var parsed = ParseVaryingEntries(spec, rawValue);
                if (parsed.Skip is not null)
                {
                    result.GlobalSkip = parsed.Skip;
                    return result;
                }

                if (parsed.Values.Count > 1)
                {
                    varyingOptions.Add((spec, parsed.Values));
                }
                else if (parsed.Values.Count == 1)
                {
                    fixedValues[spec.Name] = parsed.Values[0];
                }

                continue;
            }

            var single = ParseSingleValue(spec, rawValue);
            if (single.Skip is not null)
            {
                result.GlobalSkip = single.Skip;
                return result;
            }

            fixedValues[spec.Name] = single.Value!;
        }

        const int maxVariations = 25;
        long variationCount = 1;
        foreach (var variation in varyingOptions)
        {
            variationCount *= variation.Values.Count;
            if (variationCount > maxVariations)
            {
                break;
            }
        }

        if (variationCount > maxVariations)
        {
            result.GlobalSkip = new SkipReason
            {
                Code = "too-many-variations",
                Detail = $"{variationCount} combinations exceeds the upstream test harness limit of {maxVariations}",
            };
            return result;
        }

        if (varyingOptions.Count == 0)
        {
            result.Configurations.Add(new ExpandedConfiguration
            {
                Name = string.Empty,
                VaryingValues = new Dictionary<string, string>(StringComparer.Ordinal),
                Values = new Dictionary<string, string>(fixedValues, StringComparer.Ordinal),
            });
            return result;
        }

        var orderedVarying = varyingOptions
            .OrderBy(static item => item.Spec.Name, StringComparer.Ordinal)
            .ToArray();
        var chosen = new Dictionary<string, string>(StringComparer.Ordinal);
        ExpandVariations(result.Configurations, orderedVarying, 0, chosen, fixedValues);
        return result;
    }

    internal static SkipReason? ValidateForOracle(IReadOnlyDictionary<string, string> values)
    {
        if (values.TryGetValue("target", out var target))
        {
            if (RemovedTargets.Contains(target))
            {
                return new SkipReason
                {
                    Code = "oracle-option-removed",
                    Detail = $"target={target} was removed in the pinned typescript-go 7.1 oracle",
                };
            }

            if (!SupportedTargets.Contains(target))
            {
                return new SkipReason
                {
                    Code = "unsupported-oracle-option-value",
                    Detail = $"target={target}",
                };
            }
        }

        if (values.TryGetValue("module", out var module))
        {
            if (RemovedModules.Contains(module))
            {
                return new SkipReason
                {
                    Code = "oracle-option-removed",
                    Detail = $"module={module} was removed in the pinned typescript-go 7.1 oracle",
                };
            }

            if (!SupportedModules.Contains(module))
            {
                return new SkipReason
                {
                    Code = "unsupported-oracle-option-value",
                    Detail = $"module={module}",
                };
            }
        }

        if (values.TryGetValue("moduleresolution", out var moduleResolution))
        {
            if (RemovedModuleResolutions.Contains(moduleResolution))
            {
                return new SkipReason
                {
                    Code = "oracle-option-removed",
                    Detail = $"moduleResolution={moduleResolution} was removed in the pinned typescript-go 7.1 oracle",
                };
            }

            if (!SupportedModuleResolutions.Contains(moduleResolution))
            {
                return new SkipReason
                {
                    Code = "unsupported-oracle-option-value",
                    Detail = $"moduleResolution={moduleResolution}",
                };
            }
        }

        if (values.TryGetValue("moduledetection", out var moduleDetection) &&
            !SupportedModuleDetections.Contains(moduleDetection))
        {
            return new SkipReason
            {
                Code = "unsupported-oracle-option-value",
                Detail = $"moduleDetection={moduleDetection}",
            };
        }

        if (values.TryGetValue("jsx", out var jsx) && !SupportedJsx.Contains(jsx))
        {
            return new SkipReason
            {
                Code = "unsupported-oracle-option-value",
                Detail = $"jsx={jsx}",
            };
        }

        if (values.TryGetValue("esmoduleinterop", out var esModuleInterop) && esModuleInterop == "false")
        {
            return new SkipReason
            {
                Code = "oracle-option-unsupported",
                Detail = "esModuleInterop=false is unsupported by the pinned typescript-go harness",
            };
        }

        if (values.TryGetValue("allowsyntheticdefaultimports", out var allowSyntheticDefaultImports) &&
            allowSyntheticDefaultImports == "false")
        {
            return new SkipReason
            {
                Code = "oracle-option-unsupported",
                Detail = "allowSyntheticDefaultImports=false is unsupported by the pinned typescript-go harness",
            };
        }

        if (values.TryGetValue("alwaysstrict", out var alwaysStrict) && alwaysStrict == "false")
        {
            return new SkipReason
            {
                Code = "oracle-option-unsupported",
                Detail = "alwaysStrict=false is unsupported by the pinned typescript-go harness",
            };
        }

        if (values.TryGetValue("lib", out var lib))
        {
            foreach (var library in lib.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!SupportedLibs.Contains(library))
                {
                    return new SkipReason
                    {
                        Code = "unsupported-lib-value",
                        Detail = $"lib={library}",
                    };
                }
            }
        }

        return null;
    }

    private static (List<string> Values, SkipReason? Skip) ParseVaryingEntries(OptionSpec spec, string rawValue)
    {
        var entries = rawValue.Split(',', StringSplitOptions.TrimEntries)
            .Where(static entry => entry.Length > 0)
            .ToArray();
        if (entries.Length == 0)
        {
            return ([], InvalidValue(spec.Name, rawValue, "empty value"));
        }

        if (entries.Any(static entry => entry == "*" || entry.StartsWith('-') || entry.StartsWith('!')))
        {
            return ([], new SkipReason
            {
                Code = "unsupported-variation-expression",
                Detail = $"@{spec.Name}: {rawValue} uses wildcard or exclusion syntax",
            });
        }

        var values = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var normalized = NormalizeScalarValue(spec, entry, out var skip);
            if (skip is not null || normalized is null)
            {
                return ([], skip ?? InvalidValue(spec.Name, entry, "invalid value"));
            }

            var canonical = CanonicalValue(spec, normalized);
            if (seen.Add(canonical))
            {
                values.Add(normalized);
            }
        }

        return (values, null);
    }

    private static (string? Value, SkipReason? Skip) ParseSingleValue(OptionSpec spec, string rawValue)
    {
        switch (spec.Kind)
        {
            case OptionValueKind.List:
                var entries = rawValue.Split(',', StringSplitOptions.TrimEntries)
                    .Where(static entry => entry.Length > 0)
                    .Select(static entry => entry.ToLowerInvariant())
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                if (entries.Length == 0)
                {
                    return (null, InvalidValue(spec.Name, rawValue, "empty list"));
                }

                return (string.Join(',', entries), null);

            case OptionValueKind.RelativePath:
            case OptionValueKind.RootDirectory:
                return ParseDirectoryPath(spec, rawValue);

            default:
                return NormalizeScalarValue(spec, rawValue, out var skip) is { } normalized
                    ? (normalized, skip)
                    : (null, skip);
        }
    }

    private static (string? Value, SkipReason? Skip) ParseDirectoryPath(OptionSpec spec, string rawValue)
    {
        var trimmed = rawValue.Trim();
        var normalized = ConformanceRunner.TryNormalizeUnitPath(trimmed);
        if (normalized is not null)
        {
            return (normalized, null);
        }

        // Preserve explicit current-directory directives such as "." or "./" while keeping
        // root-only "/" and "/." rejected instead of folding them to ".".
        if (trimmed.Length > 0)
        {
            var slashNormalized = trimmed.Replace('\\', '/');
            if (!slashNormalized.StartsWith('/', StringComparison.Ordinal) &&
                slashNormalized.Split('/', StringSplitOptions.RemoveEmptyEntries)
                    .All(static segment => segment == "."))
            {
                return (".", null);
            }
        }

        return (null, new SkipReason
        {
            Code = "unsafe-or-unsupported-path-directive",
            Detail = $"@{spec.Name}: {rawValue}",
        });
    }

    private static string? NormalizeScalarValue(OptionSpec spec, string rawValue, out SkipReason? skip)
    {
        if (spec.Kind == OptionValueKind.String)
        {
            var stringValue = rawValue.Trim();
            if (stringValue.Length == 0)
            {
                skip = InvalidValue(spec.Name, rawValue, "empty value");
                return null;
            }

            if (stringValue.Any(static character => char.IsControl(character)))
            {
                skip = InvalidValue(spec.Name, rawValue, "control characters are not allowed");
                return null;
            }

            skip = null;
            return stringValue;
        }

        var value = rawValue.Trim().ToLowerInvariant();
        if (value.Length == 0)
        {
            skip = InvalidValue(spec.Name, rawValue, "empty value");
            return null;
        }

        if ((spec.Kind is OptionValueKind.Boolean or OptionValueKind.HarnessBoolean) &&
            value is not ("true" or "false"))
        {
            skip = InvalidValue(spec.Name, rawValue, "expected true or false");
            return null;
        }

        skip = null;
        return value;
    }

    private static string CanonicalValue(OptionSpec spec, string normalizedValue) => spec.Kind switch
    {
        OptionValueKind.Target when normalizedValue == "es6" => "es2015",
        OptionValueKind.Module when normalizedValue == "es6" => "es2015",
        OptionValueKind.ModuleResolution when normalizedValue == "node" => "node10",
        _ => normalizedValue,
    };

    internal static string ToTsConfigName(string directiveName) =>
        ByName.TryGetValue(directiveName, out var spec) && spec.TsConfigName is not null
            ? spec.TsConfigName
            : directiveName;

    private static SkipReason InvalidValue(string name, string rawValue, string reason) => new()
    {
        Code = "invalid-directive-value",
        Detail = $"@{name}: '{rawValue}' ({reason})",
    };

    private static void ExpandVariations(
        List<ExpandedConfiguration> output,
        IReadOnlyList<(OptionSpec Spec, List<string> Values)> varyingOptions,
        int index,
        Dictionary<string, string> chosen,
        Dictionary<string, string> fixedValues)
    {
        if (index == varyingOptions.Count)
        {
            var varyingCopy = new SortedDictionary<string, string>(chosen, StringComparer.Ordinal);
            var allValues = new Dictionary<string, string>(fixedValues, StringComparer.Ordinal);
            foreach (var pair in chosen)
            {
                allValues[pair.Key] = pair.Value;
            }

            var name = string.Join(
                ",",
                varyingCopy.Select(pair => $"{pair.Key}={pair.Value.ToLowerInvariant()}"));
            output.Add(new ExpandedConfiguration
            {
                Name = name,
                VaryingValues = new Dictionary<string, string>(varyingCopy, StringComparer.Ordinal),
                Values = allValues,
            });
            return;
        }

        var (spec, values) = varyingOptions[index];
        foreach (var value in values)
        {
            chosen[spec.Name] = value;
            ExpandVariations(output, varyingOptions, index + 1, chosen, fixedValues);
        }

        chosen.Remove(spec.Name);
    }
}
