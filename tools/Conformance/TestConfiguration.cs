namespace TypeScriptCS.Conformance;

internal enum OptionValueKind
{
    Boolean,
    Target,
    Module,
    ModuleResolution,
    List,
    RelativePath,
    RootDirectory,
}

internal sealed record OptionSpec(string Name, OptionValueKind Kind, bool Vary);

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
        new("target", OptionValueKind.Target, true),
        new("module", OptionValueKind.Module, true),
        new("moduleresolution", OptionValueKind.ModuleResolution, true),
        new("strict", OptionValueKind.Boolean, true),
        new("skiplibcheck", OptionValueKind.Boolean, true),
        new("declaration", OptionValueKind.Boolean, true),
        new("emitdeclarationonly", OptionValueKind.Boolean, true),
        new("noemit", OptionValueKind.Boolean, true),
        new("noemitonerror", OptionValueKind.Boolean, true),
        new("lib", OptionValueKind.List, false),
        new("outdir", OptionValueKind.RelativePath, false),
        new("rootdir", OptionValueKind.RootDirectory, false),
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
        "node", "node10", "node16", "nodenext", "bundler",
    };

    private static readonly HashSet<string> RemovedModuleResolutions = new(StringComparer.Ordinal) { "classic" };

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

        var variationCount = 1;
        foreach (var variation in varyingOptions)
        {
            variationCount *= variation.Values.Count;
        }

        if (variationCount > 25)
        {
            result.GlobalSkip = new SkipReason
            {
                Code = "too-many-variations",
                Detail = $"{variationCount} combinations exceeds the upstream test harness limit of 25",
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

        var emitDeclarationOnly = values.TryGetValue("emitdeclarationonly", out var emitOnly) && emitOnly == "true";
        var declaration = values.TryGetValue("declaration", out var declarationValue) && declarationValue == "true";
        if (emitDeclarationOnly && !declaration)
        {
            return new SkipReason
            {
                Code = "invalid-option-combination",
                Detail = "emitDeclarationOnly=true requires declaration=true in this runner",
            };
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
                var pathValue = rawValue.Trim();
                if (!PathUtil.IsSafeRelativePath(pathValue, allowCurrentDirectory: true))
                {
                    return (null, new SkipReason
                    {
                        Code = "unsafe-or-unsupported-path-directive",
                        Detail = $"@{spec.Name}: {rawValue}",
                    });
                }

                return (pathValue, null);

            case OptionValueKind.RootDirectory:
                var rootValue = rawValue.Trim().Replace('\\', '/').TrimEnd('/');
                if (rootValue.Length == 0)
                {
                    rootValue = ".";
                }

                if (rootValue != ".")
                {
                    return (null, new SkipReason
                    {
                        Code = "unsupported-rootdir-layout",
                        Detail = $"rootDir={rawValue} requires a multi-directory fixture layout not yet implemented",
                    });
                }

                return (".", null);

            default:
                return NormalizeScalarValue(spec, rawValue, out var skip) is { } normalized
                    ? (normalized, skip)
                    : (null, skip);
        }
    }

    private static string? NormalizeScalarValue(OptionSpec spec, string rawValue, out SkipReason? skip)
    {
        var value = rawValue.Trim().ToLowerInvariant();
        if (value.Length == 0)
        {
            skip = InvalidValue(spec.Name, rawValue, "empty value");
            return null;
        }

        if (spec.Kind == OptionValueKind.Boolean && value is not ("true" or "false"))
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
