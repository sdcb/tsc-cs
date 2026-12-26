using System.Text;
using TypeScriptCS.Diagnostics;
using TypeScriptCS.Text;

namespace TypeScriptCS.Project;

/// <summary>
/// Validates option relationships mirroring internal/compiler/program.go verifyCompilerOptions
/// in the pinned typescript-go checkout.
/// </summary>
public static class CompilerOptionValidator
{
    public static IReadOnlyList<Diagnostic> Validate(CompilerProject project)
    {
        var options = project.Options;
        OptionSpanLocator? locator = null;
        OptionSpanLocator GetLocator() => locator ??= new OptionSpanLocator(project);
        var diagnostics = new List<Diagnostic>();

        void Report(int code, TextSpan span, params object?[] args)
        {
            diagnostics.Add(new Diagnostic(
                GetLocator().FilePath,
                span,
                DiagnosticSeverity.Error,
                code,
                DiagnosticMessages.Format(code, args)));
        }

        void ReportOption(int code, string optionName, params object?[] args)
        {
            Report(code, GetLocator().GetKeySpan(optionName), args);
        }

        void ReportOptionValue(int code, string optionName, params object?[] args)
        {
            Report(code, GetLocator().GetValueSpan(optionName), args);
        }

        void ReportRemoved(string optionName, string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                ReportOption(5102, optionName, optionName);
            }
            else
            {
                ReportOptionValue(5108, optionName, optionName, value);
            }
        }

        var hasInvalidOutputPath =
            (options.OutDir?.IndexOf('\0') ?? -1) >= 0 ||
            (options.DeclarationDir?.IndexOf('\0') ?? -1) >= 0;
        if (!options.NoEmit &&
            !hasInvalidOutputPath &&
            options.Composite != true &&
            string.IsNullOrEmpty(options.RootDir) &&
            !string.IsNullOrEmpty(project.ConfigPath) &&
            (!string.IsNullOrEmpty(options.OutDir) ||
             options.HasCompositeOrDeclaration && !string.IsNullOrEmpty(options.DeclarationDir)))
        {
            var configDirectory = Path.GetFullPath(project.Directory);
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            // Mirrors sourceFileMayBeEmitted's JSON path in internal/compiler/emitter.go and
            // outputpaths.GetSourceFilePathInNewDirWorker/tspath.CombinePaths in the pinned
            // typescript-go checkout. GetNormalizedAbsolutePath removes the config directory's
            // trailing separator except at a path root, so trimming that prefix leaves a rooted
            // suffix for files inside the directory and ComparePaths keeps them distinct.
            var configRoot = Path.GetPathRoot(configDirectory) ?? string.Empty;
            var configPrefix = configDirectory.Length > configRoot.Length
                ? configDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                : configDirectory;
            string? outDirectory = null;
            if (!string.IsNullOrEmpty(options.OutDir))
            {
                outDirectory = Path.GetFullPath(Path.IsPathRooted(options.OutDir)
                    ? options.OutDir
                    : Path.Combine(configDirectory, options.OutDir));
            }

            bool MayBeEmitted(string file)
            {
                if (file.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
                    file.EndsWith(".d.mts", StringComparison.OrdinalIgnoreCase) ||
                    file.EndsWith(".d.cts", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (!file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (outDirectory is null)
                {
                    return false;
                }

                var sourcePath = Path.GetFullPath(file);
                var trimmedPath = sourcePath.StartsWith(configPrefix, comparison)
                    ? sourcePath[configPrefix.Length..]
                    : sourcePath;
                var outputPath = Path.GetFullPath(Path.Combine(outDirectory, trimmedPath));
                return !string.Equals(sourcePath, outputPath, comparison);
            }

            var emittedDirectories = project.SourceFiles
                .Where(MayBeEmitted)
                .Select(Path.GetDirectoryName)
                .Where(static directory => !string.IsNullOrEmpty(directory))
                .Select(static directory => Path.GetFullPath(directory!))
                .ToArray();
            if (emittedDirectories.Length > 0)
            {
                var commonDirectory = GetCommonDirectory(emittedDirectories);
                var normalizedCommon = commonDirectory.TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar);
                var normalizedConfig = configDirectory.TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar);
                if (!string.Equals(normalizedCommon, normalizedConfig, comparison))
                {
                    var primaryOption = !string.IsNullOrEmpty(options.OutDir)
                        ? "outDir"
                        : "declarationDir";
                    var relativeDirectory = Path.GetRelativePath(configDirectory, commonDirectory)
                        .Replace('\\', '/');
                    if (relativeDirectory is not ("." or "..") &&
                        !relativeDirectory.StartsWith("./", StringComparison.Ordinal) &&
                        !relativeDirectory.StartsWith("../", StringComparison.Ordinal))
                    {
                        relativeDirectory = "./" + relativeDirectory;
                    }

                    var configName = Path.GetFileName(project.ConfigPath);
                    if (GetLocator().HasOptionLocation(primaryOption))
                    {
                        ReportOption(5011, primaryOption, configName, relativeDirectory);
                        diagnostics[^1] = diagnostics[^1] with
                        {
                            Message = diagnostics[^1].Message +
                                "\n  " + DiagnosticMessages.Format(5111),
                        };
                    }
                    else
                    {
                        diagnostics.Add(new Diagnostic(
                            string.Empty,
                            default,
                            DiagnosticSeverity.Error,
                            5011,
                            DiagnosticMessages.Format(5011, configName, relativeDirectory) +
                            "\n  " + DiagnosticMessages.Format(5111)));
                    }
                }
            }
        }

        var target = options.Target;
        if (options.HasExplicitTarget && target is "es3" or "es5")
        {
            ReportRemoved("target", target == "es5" ? "ES5" : "ES3");
        }

        var moduleKind = options.Module;
        if (options.HasExplicitModule && moduleKind is "amd" or "umd" or "system")
        {
            ReportRemoved("module", moduleKind switch
            {
                "amd" => "AMD",
                "umd" => "UMD",
                _ => "System",
            });
        }

        if (options.HasExplicitModuleResolution
            && options.ModuleResolution is "node10" or "classic" or "node")
        {
            var removedValue = options.ModuleResolution switch
            {
                "classic" => "Classic",
                "node" => "node10",
                _ => "node10",
            };
            ReportRemoved("moduleResolution", removedValue);
        }

        if (options.EsModuleInterop == false)
        {
            ReportOptionValue(5108, "esModuleInterop", "esModuleInterop", "false");
        }

        if (options.AllowSyntheticDefaultImports == false)
        {
            ReportOptionValue(5108, "allowSyntheticDefaultImports", "allowSyntheticDefaultImports", "false");
        }

        if (options.ExactOptionalPropertyTypes == true && !options.EffectiveStrictNullChecks)
        {
            ReportOption(5052, "exactOptionalPropertyTypes", "exactOptionalPropertyTypes", "strictNullChecks");
        }

        if (options.StrictPropertyInitialization == true && !options.EffectiveStrictNullChecks)
        {
            ReportOption(
                5052,
                "strictPropertyInitialization",
                "strictPropertyInitialization",
                "strictNullChecks");
        }

        if (options.EmitDecoratorMetadata == true && !options.EffectiveExperimentalDecorators)
        {
            ReportOption(5052, "emitDecoratorMetadata", "emitDecoratorMetadata", "experimentalDecorators");
        }

        if (options.PreserveConstEnums == false &&
            (options.EffectiveIsolatedModules || options.EffectiveVerbatimModuleSyntax))
        {
            var flagName = options.EffectiveVerbatimModuleSyntax ? "verbatimModuleSyntax" : "isolatedModules";
            Report(5091, GetLocator().GetKeySpan(flagName), flagName);
        }

        if (options.SourceMap && options.InlineSourceMap)
        {
            Report(5053, GetLocator().GetFirstKeySpan("sourceMap", "inlineSourceMap"), "sourceMap", "inlineSourceMap");
        }

        if (options.InlineSourceMap && !string.IsNullOrEmpty(options.MapRoot))
        {
            Report(5053, GetLocator().GetFirstKeySpan("mapRoot", "inlineSourceMap"), "mapRoot", "inlineSourceMap");
        }

        if (!options.SourceMap && !options.InlineSourceMap)
        {
            if (options.InlineSources)
            {
                ReportOption(5051, "inlineSources", "inlineSources");
            }

            if (!string.IsNullOrEmpty(options.SourceRoot))
            {
                ReportOption(5051, "sourceRoot", "sourceRoot");
            }
        }

        if (!string.IsNullOrEmpty(options.MapRoot) && !(options.SourceMap || options.DeclarationMap))
        {
            ReportOption(5069, "mapRoot", "mapRoot", "sourceMap", "declarationMap");
        }

        if (options.DeclarationMap && !options.HasCompositeOrDeclaration)
        {
            ReportOption(5069, "declarationMap", "declarationMap", "declaration", "composite");
        }

        if (options.DeclarationDir is not null && !options.HasCompositeOrDeclaration)
        {
            ReportOption(5069, "declarationDir", "declarationDir", "declaration", "composite");
        }

        if (options.EmitDeclarationOnly && !options.HasCompositeOrDeclaration)
        {
            ReportOption(5069, "emitDeclarationOnly", "emitDeclarationOnly", "declaration", "composite");
        }

        if (options.AllowImportingTsExtensions &&
            !options.NoEmit &&
            !options.EmitDeclarationOnly &&
            !options.RewriteRelativeImportExtensions)
        {
            ReportOption(5096, "allowImportingTsExtensions");
        }

        var effectiveResolution = options.EffectiveModuleResolutionKind;
        if (effectiveResolution == "bundler" &&
            !(moduleKind is "preserve" or "commonjs" or "es2015" or "es2016" or "es2017" or "es2018" or "es2019" or "es2020" or "es2021" or "es2022" or "es2023" or "es2024" or "es2025" or "esnext" or "es6"))
        {
            ReportOptionValue(5095, "moduleResolution", "bundler");
        }

        if (moduleKind is "node16" or "node18" or "node20" or "nodenext" &&
            effectiveResolution is not ("node16" or "nodenext"))
        {
            var resolutionName = moduleKind == "nodenext" ? "NodeNext" : "Node16";
            var moduleName = moduleKind switch
            {
                "node16" => "Node16",
                "node18" => "Node18",
                "node20" => "Node20",
                _ => "NodeNext",
            };
            ReportOptionValue(5109, "moduleResolution", resolutionName, moduleName);
        }
        else if (effectiveResolution is "node16" or "nodenext" &&
                 moduleKind is not ("node16" or "node18" or "node20" or "nodenext"))
        {
            var resolutionName = effectiveResolution == "nodenext" ? "NodeNext" : "Node16";
            ReportOptionValue(5110, "module", resolutionName, resolutionName);
        }

        var supportsPackageJsonConditions = effectiveResolution is "node16" or "nodenext" or "bundler";
        if (options.ResolvePackageJsonExports == true && !supportsPackageJsonConditions)
        {
            ReportOption(5098, "resolvePackageJsonExports", "resolvePackageJsonExports");
        }

        if (options.ResolvePackageJsonImports == true && !supportsPackageJsonConditions)
        {
            ReportOption(5098, "resolvePackageJsonImports", "resolvePackageJsonImports");
        }

        if (options.CustomConditions.Count > 0 && !supportsPackageJsonConditions)
        {
            ReportOption(5098, "customConditions", "customConditions");
        }

        if (!string.IsNullOrEmpty(options.JsxFactory) &&
            !IsIdentifierOrQualifiedName(options.JsxFactory))
        {
            Report(5067, GetLocator().GetValueSpan("jsxFactory"), options.JsxFactory);
        }

        if (!string.IsNullOrEmpty(options.JsxFragmentFactory) &&
            !IsIdentifierOrQualifiedName(options.JsxFragmentFactory))
        {
            Report(18035, GetLocator().GetValueSpan("jsxFragmentFactory"), options.JsxFragmentFactory);
        }

        diagnostics.Sort(static (left, right) =>
        {
            var start = left.Span.Start.CompareTo(right.Span.Start);
            return start != 0 ? start : left.Code.CompareTo(right.Code);
        });
        return diagnostics;
    }

    private static bool IsIdentifierOrQualifiedName(string value)
    {
        var segments = value.Split('.');
        if (segments.Length == 0)
        {
            return false;
        }

        foreach (var segment in segments)
        {
            if (segment.Length == 0 || !IsIdentifierStart(segment[0]))
            {
                return false;
            }

            for (var i = 1; i < segment.Length; i++)
            {
                if (!IsIdentifierPart(segment[i]))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsIdentifierStart(char character) =>
        character is '_' or '$' || char.IsLetter(character);

    private static bool IsIdentifierPart(char character) =>
        IsIdentifierStart(character) || char.IsDigit(character);

    private static string GetCommonDirectory(IReadOnlyList<string> directories)
    {
        var parts = directories
            .Select(static directory => directory.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            .ToArray();
        var common = new List<string>();
        var minimumLength = parts.Min(static part => part.Length);
        for (var i = 0; i < minimumLength; i++)
        {
            var candidate = parts[0][i];
            if (parts.All(part => string.Equals(part[i], candidate, StringComparison.OrdinalIgnoreCase)))
            {
                common.Add(candidate);
            }
            else
            {
                break;
            }
        }

        var result = string.Join(Path.DirectorySeparatorChar, common);
        return result.Length == 0 ? Path.DirectorySeparatorChar.ToString() : result;
    }

    private sealed class OptionSpanLocator
    {
        private readonly byte[]? _bytes;

        public OptionSpanLocator(CompilerProject project)
        {
            FilePath = !string.IsNullOrEmpty(project.ConfigPath)
                ? project.ConfigPath
                : string.Empty;
            if (!string.IsNullOrEmpty(project.ConfigPath) && File.Exists(project.ConfigPath))
            {
                try
                {
                    _bytes = File.ReadAllBytes(project.ConfigPath);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    _bytes = null;
                }
            }
        }

        public string FilePath { get; }

        public bool HasOptionLocation(string optionName) =>
            _bytes is not null &&
            (FindProperty(_bytes, optionName) >= 0 || FindProperty(_bytes, "compilerOptions") >= 0);

        public TextSpan GetKeySpan(string optionName)
        {
            if (_bytes is null)
            {
                return default;
            }

            var start = FindProperty(_bytes, optionName);
            return start < 0 ? GetCompilerOptionsSpan() : new TextSpan(start, optionName.Length + 2);
        }

        public TextSpan GetFirstKeySpan(params string[] optionNames)
        {
            if (_bytes is null)
            {
                return default;
            }

            var bestStart = int.MaxValue;
            var bestLength = 0;
            foreach (var optionName in optionNames)
            {
                var start = FindProperty(_bytes, optionName);
                if (start >= 0 && start < bestStart)
                {
                    bestStart = start;
                    bestLength = optionName.Length + 2;
                }
            }

            return bestStart == int.MaxValue ? GetCompilerOptionsSpan() : new TextSpan(bestStart, bestLength);
        }

        public TextSpan GetValueSpan(string optionName)
        {
            if (_bytes is null)
            {
                return default;
            }

            var propertyStart = FindProperty(_bytes, optionName);
            if (propertyStart < 0)
            {
                // Mirrors createOptionDiagnosticInObjectLiteralSyntax falling back to the
                // compilerOptions property name when the option was not written in tsconfig.
                return GetCompilerOptionsSpan();
            }

            var cursor = propertyStart + optionName.Length + 2;
            while (cursor < _bytes.Length && _bytes[cursor] != (byte)':') cursor++;
            if (cursor >= _bytes.Length) return default;
            cursor++;
            while (cursor < _bytes.Length && _bytes[cursor] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') cursor++;
            if (cursor >= _bytes.Length) return default;

            var start = cursor;
            if (_bytes[cursor] == (byte)'"')
            {
                cursor++;
                while (cursor < _bytes.Length)
                {
                    if (_bytes[cursor] == (byte)'\\')
                    {
                        cursor += 2;
                        continue;
                    }

                    if (_bytes[cursor] == (byte)'"')
                    {
                        cursor++;
                        break;
                    }

                    cursor++;
                }
            }
            else
            {
                while (cursor < _bytes.Length && _bytes[cursor] is not ((byte)',' or (byte)'}' or (byte)']' or (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
                {
                    cursor++;
                }
            }

            return new TextSpan(start, cursor - start);
        }

        private TextSpan GetCompilerOptionsSpan()
        {
            if (_bytes is null) return default;
            var start = FindProperty(_bytes, "compilerOptions");
            return start < 0 ? default : new TextSpan(start, "compilerOptions".Length + 2);
        }

        private static int FindProperty(byte[] bytes, string propertyName)
        {
            var needle = Encoding.UTF8.GetBytes($"\"{propertyName}\"");
            var searchStart = 0;
            while (searchStart <= bytes.Length - needle.Length)
            {
                var index = bytes.AsSpan(searchStart).IndexOf(needle);
                if (index < 0)
                {
                    return -1;
                }

                var absolute = searchStart + index;
                var cursor = absolute + needle.Length;
                while (cursor < bytes.Length && bytes[cursor] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
                {
                    cursor++;
                }

                if (cursor < bytes.Length && bytes[cursor] == (byte)':')
                {
                    return absolute;
                }

                searchStart = absolute + 1;
            }

            return -1;
        }
    }
}
