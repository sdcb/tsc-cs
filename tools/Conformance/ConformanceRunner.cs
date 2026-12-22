using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TypeScriptCS.Conformance;

internal sealed class ConformanceRunOptions
{
    public required string ManifestPath { get; init; }
    public required string UpstreamRoot { get; init; }
    public required string TypeScriptSubmoduleRoot { get; init; }
    public required string LockPath { get; init; }
    public required string OraclePath { get; init; }
    public required string CandidatePath { get; init; }
    public required string OutputRoot { get; init; }
    public Regex? Filter { get; init; }
    public string? FilterPattern { get; init; }
    public int TimeoutMs { get; init; } = 15000;
}

internal sealed class ConformanceRunOutcome
{
    public required SummaryReport Summary { get; init; }
    public required ResultsReport Results { get; init; }
    public required InventoryReport Inventory { get; init; }
}

internal sealed class ConformanceRunner
{
    private readonly ConformanceRunOptions _options;
    private readonly LoadedManifest _manifest;
    private readonly ProvenanceInfo _provenance;
    private readonly string _outputRoot;
    private readonly string _workRoot;
    private readonly string _baselineRoot;

    internal ConformanceRunner(
        ConformanceRunOptions options,
        LoadedManifest manifest,
        ProvenanceInfo provenance)
    {
        _options = options;
        _manifest = manifest;
        _provenance = provenance;
        _outputRoot = Path.GetFullPath(options.OutputRoot);
        var runId = DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ", System.Globalization.CultureInfo.InvariantCulture) +
                    "-" + Guid.NewGuid().ToString("N")[..8];
        _workRoot = Path.Combine(_outputRoot, "work", runId);
        _baselineRoot = Path.Combine(
            options.TypeScriptSubmoduleRoot,
            "tests",
            "baselines",
            "reference");
    }

    internal async Task<ConformanceRunOutcome> RunAsync()
    {
        Directory.CreateDirectory(_outputRoot);
        Directory.CreateDirectory(_workRoot);
        var generatedAt = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        var inventory = InventoryBuilder.Build(_provenance, _manifest);

        var selectedCases = _manifest.Manifest.Cases
            .Where(manifestCase => _options.Filter is null ||
                                   _options.Filter.IsMatch(manifestCase.Id) ||
                                   _options.Filter.IsMatch(manifestCase.Source))
            .ToArray();
        if (selectedCases.Length == 0)
        {
            throw new InvalidOperationException("No manifest cases matched --filter.");
        }

        var results = new List<CaseResult>();
        var safeIdCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var manifestCase in selectedCases)
        {
            var sourcePath = _manifest.SourcePaths[manifestCase.Id];
            var container = OfficialTestParser.Parse(sourcePath);
            var expansion = OptionCatalog.Expand(container);
            var preSkip = GetPreExecutionSkip(container, sourcePath);

            if (preSkip is not null)
            {
                if (expansion.Configurations.Count == 0)
                {
                    results.Add(CreateSkipResult(manifestCase, container, expansion, configuration: null, preSkip));
                }
                else
                {
                    foreach (var configuration in expansion.Configurations)
                    {
                        results.Add(CreateSkipResult(manifestCase, container, expansion, configuration, preSkip));
                    }
                }

                continue;
            }

            if (expansion.GlobalSkip is not null)
            {
                results.Add(CreateSkipResult(manifestCase, container, expansion, configuration: null, expansion.GlobalSkip));
                continue;
            }

            foreach (var configuration in expansion.Configurations)
            {
                var resultId = MakeResultId(manifestCase.Id, configuration);
                var safeId = PathUtil.SanitizeComponent(resultId);
                if (!safeIdCounts.TryAdd(safeId, 1))
                {
                    safeId = PathUtil.SanitizeComponent(resultId + "-" + Guid.NewGuid().ToString("N")[..6]);
                    safeIdCounts[safeId] = 1;
                }

                var result = await ExecuteConfigurationAsync(
                    manifestCase,
                    container,
                    expansion,
                    configuration,
                    resultId,
                    safeId);
                results.Add(result);
            }
        }

        var resultsPath = Path.Combine(_outputRoot, "results.json");
        var inventoryPath = Path.Combine(_outputRoot, "inventory.json");
        var summaryPath = Path.Combine(_outputRoot, "summary.json");
        var resultsReport = new ResultsReport
        {
            GeneratedAtUtc = generatedAt,
            ManifestPath = PathUtil.ToSlash(_manifest.FullPath),
            ManifestSha256 = _manifest.Sha256,
            Filter = _options.FilterPattern,
            TimeoutMs = _options.TimeoutMs,
            Cases = results,
        };
        JsonIo.WriteJson(resultsPath, resultsReport);
        JsonIo.WriteJson(inventoryPath, inventory);

        var passed = results.Count(static item => item.Status == "pass");
        var failed = results.Count(static item => item.Status == "fail");
        var skipped = results.Count(static item => item.Status == "skip");
        var executed = passed + failed;
        var skipReasons = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var result in results.Where(static item => item.Status == "skip" && item.Skip is not null))
        {
            var code = result.Skip!.Code;
            skipReasons[code] = skipReasons.GetValueOrDefault(code) + 1;
        }

        var failedChecks = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var result in results)
        {
            foreach (var check in result.Checks.Where(static item => !item.Passed))
            {
                failedChecks[check.Name] = failedChecks.GetValueOrDefault(check.Name) + 1;
            }
        }

        var officialBySuite = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var pair in inventory.Official.BySuite)
        {
            officialBySuite[pair.Key] = pair.Value;
        }
        var scope = new ScopeInfo
        {
            OfficialCaseCount = inventory.Official.TotalCases,
            OfficialCasesBySuite = officialBySuite,
            ManifestCaseCount = _manifest.Manifest.Cases.Count,
            SelectedManifestCaseCount = selectedCases.Length,
            ExpandedConfigurationCount = results.Count,
            ExecutedCount = executed,
            PassedCount = passed,
            FailedCount = failed,
            SkippedCount = skipped,
            PassRateOfExecuted = executed == 0 ? null : Math.Round((double)passed / executed, 6),
            PassRateOfSelectedConfigurations = results.Count == 0 ? 0 : Math.Round((double)passed / results.Count, 6),
            Denominator = $"{selectedCases.Length} curated manifest source cases expanded to {results.Count} configurations " +
                          $"({executed} executed, {skipped} skipped), sampled from {inventory.Official.TotalCases} official " +
                          $"compiler/conformance .ts/.tsx cases in the pinned TypeScript submodule.",
        };

        var byMode = BuildModeCounts(results);
        var byTag = BuildTagCounts(results);
        var summary = new SummaryReport
        {
            GeneratedAtUtc = generatedAt,
            Outcome = failed > 0 ? "fail" : (executed > 0 ? "pass" : "no-executed-cases"),
            ManifestName = _manifest.Manifest.Name,
            ManifestPath = PathUtil.ToSlash(_manifest.FullPath),
            ManifestSha256 = _manifest.Sha256,
            Filter = _options.FilterPattern,
            TimeoutMs = _options.TimeoutMs,
            Upstream = _provenance,
            Oracle = ProbeTool(_options.OraclePath),
            Candidate = ProbeTool(_options.CandidatePath),
            Scope = scope,
            SkipReasons = new Dictionary<string, int>(skipReasons, StringComparer.Ordinal),
            FailedChecks = new Dictionary<string, int>(failedChecks, StringComparer.Ordinal),
            ByMode = byMode,
            ByTag = byTag,
            Reports = new ReportPaths
            {
                Summary = PathUtil.ToSlash(summaryPath),
                Inventory = PathUtil.ToSlash(inventoryPath),
                Results = PathUtil.ToSlash(resultsPath),
                WorkDirectory = PathUtil.ToSlash(_workRoot),
            },
        };
        JsonIo.WriteJson(summaryPath, summary);

        return new ConformanceRunOutcome
        {
            Summary = summary,
            Results = resultsReport,
            Inventory = inventory,
        };
    }

    private async Task<CaseResult> ExecuteConfigurationAsync(
        ManifestCase manifestCase,
        ParsedTestContainer container,
        ConfigurationExpansion expansion,
        ExpandedConfiguration configuration,
        string resultId,
        string safeId)
    {
        var validationSkip = OptionCatalog.ValidateForOracle(configuration.Values);
        if (validationSkip is not null)
        {
            return CreateSkipResult(manifestCase, container, expansion, configuration, validationSkip);
        }

        var unit = container.Units[0];
        var sourceFileName = unit.Name;
        var sourceStem = Path.GetFileNameWithoutExtension(sourceFileName);
        var configuredStem = configuration.Name.Length == 0
            ? sourceStem
            : $"{sourceStem}({configuration.Name})";
        var errorsBaselinePath = Path.Combine(_baselineRoot, configuredStem + ".errors.txt");
        var errorsBaselineExists = File.Exists(errorsBaselinePath);
        var expectedParse = errorsBaselineExists
            ? DiagnosticTextParser.ParseExpected(TextSourceReader.ReadUtf8(errorsBaselinePath))
            : new DiagnosticParseResult();
        var expectedDiagnostics = expectedParse.Diagnostics;
        var expectedErrorCount = expectedDiagnostics.Count(static diagnostic => diagnostic.Category == "error");

        var modeForcesNoEmit = manifestCase.Mode == "check";
        var effectiveNoEmit = modeForcesNoEmit ||
                              (configuration.Values.TryGetValue("noemit", out var noEmitValue) && noEmitValue == "true");
        var noEmitOnError = configuration.Values.TryGetValue("noemitonerror", out var noEmitOnErrorValue) &&
                            noEmitOnErrorValue == "true";
        var emitBaselinePath = Path.Combine(_baselineRoot, configuredStem + ".js");
        EmitBaseline? emitBaseline = null;
        if (!effectiveNoEmit)
        {
            if (File.Exists(emitBaselinePath))
            {
                emitBaseline = EmitBaselineLoader.Load(emitBaselinePath, sourceFileName);
                if (emitBaseline.HasDtsFileErrorsSection)
                {
                    return CreateSkipResult(
                        manifestCase,
                        container,
                        expansion,
                        configuration,
                        new SkipReason
                        {
                            Code = "baseline-has-dts-diagnostics",
                            Detail = "official emit baseline contains a DtsFileErrors section that requires a second declaration compilation",
                        });
                }
            }
            else if (!(expectedErrorCount > 0 && noEmitOnError))
            {
                return CreateSkipResult(
                    manifestCase,
                    container,
                    expansion,
                    configuration,
                    new SkipReason
                    {
                        Code = "missing-official-emit-baseline",
                        Detail = PathUtil.ToSlash(Path.GetRelativePath(_baselineRoot, emitBaselinePath)),
                    });
            }
        }

        var expectedOutputs = emitBaseline?.Outputs ?? [];
        var expectedInfo = new ExpectedInfo
        {
            DiagnosticsBaselinePresent = errorsBaselineExists,
            DiagnosticsBaselinePath = errorsBaselineExists
                ? PathUtil.ToSlash(Path.GetRelativePath(_options.TypeScriptSubmoduleRoot, errorsBaselinePath))
                : null,
            DiagnosticsBaselineSha256 = errorsBaselineExists ? PathUtil.FileSha256(errorsBaselinePath) : null,
            Diagnostics = DiagnosticTextParser.SortCanonical(expectedDiagnostics),
            EmitBaselinePath = emitBaseline?.Exists == true
                ? PathUtil.ToSlash(Path.GetRelativePath(_options.TypeScriptSubmoduleRoot, emitBaselinePath))
                : null,
            EmitBaselineSha256 = emitBaseline?.RawSha256,
            Artifacts = expectedOutputs.Select(static output => new ExpectedArtifactInfo
            {
                FileName = output.FileName,
                Sha256 = output.Sha256,
                Text = output.Text,
            }).ToList(),
            EmitBaselinePresent = emitBaseline?.Exists == true,
        };

        var caseWorkDirectory = Path.Combine(_workRoot, safeId);
        var oracleDirectory = Path.Combine(caseWorkDirectory, "oracle");
        var candidateDirectory = Path.Combine(caseWorkDirectory, "candidate");
        PrepareProject(oracleDirectory, unit, configuration, manifestCase.Mode, effectiveNoEmit);
        PrepareProject(candidateDirectory, unit, configuration, manifestCase.Mode, effectiveNoEmit);

        var oracleRun = await RunProcessAsync(
            _options.OraclePath,
            oracleDirectory,
            ["--project", "tsconfig.json", "--pretty", "false"],
            _options.TimeoutMs);
        var candidateRun = await RunProcessAsync(
            _options.CandidatePath,
            candidateDirectory,
            ["--project", "tsconfig.json", "--pretty", "false"],
            _options.TimeoutMs);

        WriteLogs(caseWorkDirectory, "oracle", oracleRun);
        WriteLogs(caseWorkDirectory, "candidate", candidateRun);

        var oracleArtifacts = SnapshotArtifacts(oracleDirectory, ["tsconfig.json", sourceFileName]);
        var candidateArtifacts = SnapshotArtifacts(candidateDirectory, ["tsconfig.json", sourceFileName]);
        var oracleProcess = BuildProcessInfo(oracleRun, oracleDirectory, oracleArtifacts);
        var candidateProcess = BuildProcessInfo(candidateRun, candidateDirectory, candidateArtifacts);
        var checks = new List<CheckResult>();
        var differences = new List<Difference>();

        var expectedBaselineValid = expectedParse.UnparsedOutput.Count == 0;
        AddCheck(
            checks,
            "expected-diagnostics-baseline-valid",
            expectedBaselineValid,
            expectedBaselineValid ? null : "unexpected non-diagnostic lines in official errors baseline");
        if (!expectedBaselineValid)
        {
            differences.Add(new Difference
            {
                Check = "expected-diagnostics-baseline-valid",
                Summary = "Could not parse every line before the detail block in the official errors baseline.",
                Expected = "Only diagnostics and blank lines",
                Actual = PathUtil.Truncate(string.Join("\n", expectedParse.UnparsedOutput), 4000),
            });
        }

        var oracleCompleted = oracleProcess.StartError is null && !oracleProcess.TimedOut;
        var candidateCompleted = candidateProcess.StartError is null && !candidateProcess.TimedOut;
        AddCheck(
            checks,
            "oracle-process-completed",
            oracleCompleted,
            oracleProcess.StartError ?? (oracleProcess.TimedOut ? $"timed out after {_options.TimeoutMs} ms" : null));
        AddCheck(
            checks,
            "candidate-process-completed",
            candidateCompleted,
            candidateProcess.StartError ?? (candidateProcess.TimedOut ? $"timed out after {_options.TimeoutMs} ms" : null));

        var oracleDiagnosticsMatch = oracleCompleted &&
                                     expectedBaselineValid &&
                                     DiagnosticTextParser.SequencesEqual(oracleProcess.Diagnostics, expectedDiagnostics);
        AddCheck(checks, "oracle-diagnostics-match-baseline", oracleDiagnosticsMatch);
        if (!oracleDiagnosticsMatch)
        {
            AddDifference(
                differences,
                "oracle-diagnostics-match-baseline",
                "Pinned oracle diagnostics differ from the official errors baseline.",
                DiagnosticTextParser.FormatDiagnostics(expectedDiagnostics),
                oracleCompleted
                    ? DiagnosticTextParser.FormatDiagnostics(oracleProcess.Diagnostics)
                    : oracleProcess.StartError ?? "oracle timed out");
        }

        // Pinned typescript-go 7.1 maps diagnostics to 2 even when noEmit is set; it maps
        // an error-suppressed emit (noEmitOnError) to 1. Keep that pinned CLI behavior explicit.
        var expectedOracleExitCode = expectedErrorCount == 0
            ? 0
            : (noEmitOnError && oracleProcess.Artifacts.Count == 0 ? 1 : 2);
        var oracleExitConsistent = oracleCompleted && oracleProcess.ExitCode == expectedOracleExitCode;
        AddCheck(checks, "oracle-exit-code-consistent", oracleExitConsistent);
        if (!oracleExitConsistent)
        {
            AddDifference(
                differences,
                "oracle-exit-code-consistent",
                "Pinned oracle exit code does not match the pinned typescript-go exit-status convention for the baseline result.",
                expectedOracleExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture),
                oracleProcess.ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "<no exit code>");
        }

        var oracleEmitSummary = string.Empty;
        var oracleEmitMatch = oracleCompleted && ExpectedOutputsMatch(oracleProcess.Artifacts, expectedOutputs, out oracleEmitSummary);
        AddCheck(checks, "oracle-emissions-match-baseline", oracleEmitMatch);
        if (!oracleEmitMatch)
        {
            if (!oracleCompleted)
            {
                oracleEmitSummary = "Oracle did not complete; emission comparison is unavailable.";
            }

            AddDifference(
                differences,
                "oracle-emissions-match-baseline",
                oracleEmitSummary,
                FormatExpectedOutputs(expectedOutputs),
                oracleCompleted ? FormatArtifacts(oracleProcess.Artifacts) : oracleProcess.StartError ?? "oracle timed out");
        }

        var candidateDiagnosticsMatch = oracleCompleted && candidateCompleted &&
                                        DiagnosticTextParser.SequencesEqual(
                                            candidateProcess.Diagnostics,
                                            oracleProcess.Diagnostics);
        AddCheck(checks, "candidate-diagnostics-match-oracle", candidateDiagnosticsMatch);
        if (!candidateDiagnosticsMatch)
        {
            AddDifference(
                differences,
                "candidate-diagnostics-match-oracle",
                "Candidate diagnostics differ from the pinned oracle.",
                DiagnosticTextParser.FormatDiagnostics(oracleProcess.Diagnostics),
                candidateCompleted
                    ? DiagnosticTextParser.FormatDiagnostics(candidateProcess.Diagnostics)
                    : candidateProcess.StartError ?? "candidate timed out");
        }

        var exitCodesMatch = oracleCompleted && candidateCompleted && oracleProcess.ExitCode == candidateProcess.ExitCode;
        AddCheck(checks, "candidate-exit-code-matches-oracle", exitCodesMatch);
        if (!exitCodesMatch)
        {
            AddDifference(
                differences,
                "candidate-exit-code-matches-oracle",
                "Candidate exit code differs from the pinned oracle.",
                oracleProcess.ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "<oracle failed>",
                candidateProcess.ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "<candidate failed>");
        }

        var artifactSummary = string.Empty;
        var candidateEmitMatch = oracleCompleted && candidateCompleted &&
                                 ArtifactSetsEqual(candidateProcess.Artifacts, oracleProcess.Artifacts, out artifactSummary);
        AddCheck(checks, "candidate-emissions-match-oracle", candidateEmitMatch);
        if (!candidateEmitMatch)
        {
            if (!oracleCompleted || !candidateCompleted)
            {
                artifactSummary = "At least one process did not complete; emission comparison is unavailable.";
            }

            AddDifference(
                differences,
                "candidate-emissions-match-oracle",
                artifactSummary,
                FormatArtifacts(oracleProcess.Artifacts),
                candidateCompleted ? FormatArtifacts(candidateProcess.Artifacts) : candidateProcess.StartError ?? "candidate timed out");
        }

        var candidateBaselineSummary = string.Empty;
        var candidateEmitBaselineMatch = candidateCompleted &&
                                         ExpectedOutputsMatch(candidateProcess.Artifacts, expectedOutputs, out candidateBaselineSummary);
        AddCheck(checks, "candidate-emissions-match-baseline", candidateEmitBaselineMatch);
        if (!candidateEmitBaselineMatch)
        {
            if (!candidateCompleted)
            {
                candidateBaselineSummary = "Candidate did not complete; emission comparison is unavailable.";
            }

            AddDifference(
                differences,
                "candidate-emissions-match-baseline",
                candidateBaselineSummary,
                FormatExpectedOutputs(expectedOutputs),
                candidateCompleted ? FormatArtifacts(candidateProcess.Artifacts) : candidateProcess.StartError ?? "candidate timed out");
        }

        var oracleOtherOutput = oracleProcess.UnparsedOutput.Order(StringComparer.Ordinal).ToArray();
        var candidateOtherOutput = candidateProcess.UnparsedOutput.Order(StringComparer.Ordinal).ToArray();
        var otherOutputMatches = oracleCompleted && candidateCompleted &&
                                 oracleOtherOutput.SequenceEqual(candidateOtherOutput);
        AddCheck(checks, "candidate-output-matches-oracle", otherOutputMatches);
        if (!otherOutputMatches)
        {
            var expectedOtherOutput = oracleCompleted
                ? (oracleOtherOutput.Length == 0 ? "<none>" : PathUtil.Truncate(string.Join("\n", oracleOtherOutput), 4000))
                : oracleProcess.StartError ?? "oracle timed out";
            var actualOtherOutput = candidateCompleted
                ? (candidateOtherOutput.Length == 0 ? "<none>" : PathUtil.Truncate(string.Join("\n", candidateOtherOutput), 4000))
                : candidateProcess.StartError ?? "candidate timed out";
            AddDifference(
                differences,
                "candidate-output-matches-oracle",
                "Non-diagnostic process output differs from the pinned oracle.",
                expectedOtherOutput,
                actualOtherOutput);
        }

        var failedChecks = checks.Where(static check => !check.Passed).Select(static check => check.Name).ToList();
        return new CaseResult
        {
            Id = resultId,
            ManifestId = manifestCase.Id,
            Source = manifestCase.Source,
            Suite = GetSuite(manifestCase.Source),
            Mode = manifestCase.Mode,
            Tags = manifestCase.Tags,
            Status = failedChecks.Count == 0 ? "pass" : "fail",
            Reasons = failedChecks,
            Directives = container.Directives.ToList(),
            UnsupportedDirectives = expansion.UnsupportedDirectives,
            Configuration = BuildConfigurationInfo(configuration, manifestCase.Mode),
            SourceMaterialization = BuildMaterializationInfo(container, manifestCase.Source),
            Expected = expectedInfo,
            Oracle = oracleProcess,
            Candidate = candidateProcess,
            Checks = checks,
            Differences = differences,
            WorkDirectory = PathUtil.ToSlash(Path.GetRelativePath(_outputRoot, caseWorkDirectory)),
        };
    }

    private CaseResult CreateSkipResult(
        ManifestCase manifestCase,
        ParsedTestContainer container,
        ConfigurationExpansion expansion,
        ExpandedConfiguration? configuration,
        SkipReason skip)
    {
        return new CaseResult
        {
            Id = configuration is null ? manifestCase.Id : MakeResultId(manifestCase.Id, configuration),
            ManifestId = manifestCase.Id,
            Source = manifestCase.Source,
            Suite = GetSuite(manifestCase.Source),
            Mode = manifestCase.Mode,
            Tags = manifestCase.Tags,
            Status = "skip",
            Reasons = [],
            Skip = skip,
            Directives = container.Directives.ToList(),
            UnsupportedDirectives = expansion.UnsupportedDirectives,
            Configuration = configuration is null ? null : BuildConfigurationInfo(configuration, manifestCase.Mode),
            SourceMaterialization = BuildMaterializationInfo(container, manifestCase.Source),
            Checks = [],
            Differences = [],
        };
    }

    private static SkipReason? GetPreExecutionSkip(ParsedTestContainer container, string sourcePath)
    {
        if (sourcePath.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase))
        {
            return new SkipReason
            {
                Code = "tsx-not-in-wave1",
                Detail = "TSX/JSX compilation is outside the initial single-file .ts conformance slice",
            };
        }

        var structuralDirectives = container.Directives
            .Where(static directive => OptionCatalog.StructuralDirectiveNames.Contains(directive.Name))
            .Select(static directive => "@" + directive.Name)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (container.HadCodeBeforeFirstFilename || container.HasStructuralDirective || container.Units.Count != 1)
        {
            var details = new List<string>();
            if (structuralDirectives.Length > 0)
            {
                details.Add("directives: " + string.Join(", ", structuralDirectives));
            }

            details.Add($"parsed units: {container.Units.Count}");
            if (container.HadCodeBeforeFirstFilename)
            {
                details.Add("code appears before the first @filename directive");
            }

            return new SkipReason
            {
                Code = "multi-file-or-structural-directive",
                Detail = string.Join("; ", details),
            };
        }

        if (container.Units.Count == 0)
        {
            return new SkipReason { Code = "empty-test-container", Detail = "no source units were materialized" };
        }

        var unit = container.Units[0];
        if (string.IsNullOrWhiteSpace(unit.Name) ||
            unit.Name.Contains('/', StringComparison.Ordinal) ||
            unit.Name.Contains('\\', StringComparison.Ordinal) ||
            Path.IsPathRooted(unit.Name) ||
            unit.Name is "." or "..")
        {
            return new SkipReason
            {
                Code = "unsupported-unit-name",
                Detail = $"unit name '{unit.Name}' is not a simple file name",
            };
        }

        if (!unit.Name.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
            unit.Name.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase))
        {
            return new SkipReason
            {
                Code = "unsupported-source-extension",
                Detail = $"unit name '{unit.Name}' is not a .ts implementation file",
            };
        }

        if (unit.Content.Contains("/.lib/", StringComparison.Ordinal))
        {
            return new SkipReason
            {
                Code = "custom-lib-fixture",
                Detail = "test references the upstream /.lib virtual fixture directory",
            };
        }

        return null;
    }

    private static void PrepareProject(
        string projectDirectory,
        ParsedTestUnit unit,
        ExpandedConfiguration configuration,
        string mode,
        bool effectiveNoEmit)
    {
        Directory.CreateDirectory(projectDirectory);
        var compilerOptions = new JsonObject();
        AddStringOption(compilerOptions, "target", configuration.Values, "target");
        AddStringOption(compilerOptions, "module", configuration.Values, "module");
        AddStringOption(compilerOptions, "moduleResolution", configuration.Values, "moduleresolution");
        AddBoolOption(compilerOptions, "strict", configuration.Values, "strict");
        AddBoolOption(compilerOptions, "skipLibCheck", configuration.Values, "skiplibcheck");
        AddBoolOption(compilerOptions, "declaration", configuration.Values, "declaration");
        AddBoolOption(compilerOptions, "emitDeclarationOnly", configuration.Values, "emitdeclarationonly");
        if (mode == "check")
        {
            compilerOptions["noEmit"] = true;
        }
        else
        {
            AddBoolOption(compilerOptions, "noEmit", configuration.Values, "noemit");
        }

        AddBoolOption(compilerOptions, "noEmitOnError", configuration.Values, "noemitonerror");
        if (configuration.Values.TryGetValue("lib", out var lib))
        {
            var libraries = new JsonArray();
            foreach (var library in lib.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                libraries.Add(library);
            }

            compilerOptions["lib"] = libraries;
        }

        AddStringOption(compilerOptions, "rootDir", configuration.Values, "rootdir");
        var outDir = configuration.Values.TryGetValue("outdir", out var explicitOutDir) ? explicitOutDir : "out";
        compilerOptions["outDir"] = outDir;

        // Match the upstream test harness defaults that do not change the compiler's language semantics.
        compilerOptions["noErrorTruncation"] = true;
        compilerOptions["skipDefaultLibCheck"] = true;

        var files = new JsonArray(unit.Name);
        var root = new JsonObject
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = files,
        };
        JsonIo.WriteText(Path.Combine(projectDirectory, "tsconfig.json"), root.ToJsonString(JsonIo.Indented) + "\n");
        JsonIo.WriteText(Path.Combine(projectDirectory, unit.Name), unit.Content);
    }

    private static void AddStringOption(
        JsonObject target,
        string tsconfigName,
        IReadOnlyDictionary<string, string> values,
        string directiveName)
    {
        if (values.TryGetValue(directiveName, out var value))
        {
            target[tsconfigName] = value;
        }
    }

    private static void AddBoolOption(
        JsonObject target,
        string tsconfigName,
        IReadOnlyDictionary<string, string> values,
        string directiveName)
    {
        if (values.TryGetValue(directiveName, out var value))
        {
            target[tsconfigName] = value == "true";
        }
    }

    private static async Task<RawProcessResult> RunProcessAsync(
        string executable,
        string workingDirectory,
        IReadOnlyList<string> arguments,
        int timeoutMs)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["DOTNET_gcServer"] = "0";
        startInfo.Environment["COMPlus_gcServer"] = "0";
        var stopwatch = Stopwatch.StartNew();
        Process? process = null;
        try
        {
            process = Process.Start(startInfo);
            if (process is null)
            {
                return RawProcessResult.Failed("process failed to start");
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            var timedOut = false;
            using var cancellation = new CancellationTokenSource(timeoutMs);
            try
            {
                await process.WaitForExitAsync(cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                timedOut = true;
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // The process may already have exited between cancellation and the kill.
                }

                try
                {
                    await process.WaitForExitAsync();
                }
                catch (InvalidOperationException)
                {
                    // Exit code is reported as unavailable below.
                }
            }

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            stopwatch.Stop();
            int? exitCode = null;
            if (!timedOut)
            {
                try
                {
                    exitCode = process.ExitCode;
                }
                catch (InvalidOperationException)
                {
                    exitCode = null;
                }
            }

            return new RawProcessResult
            {
                ExitCode = exitCode,
                TimedOut = timedOut,
                DurationMs = Math.Round(stopwatch.Elapsed.TotalMilliseconds, 3),
                StandardOutput = stdout,
                StandardError = stderr,
            };
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            stopwatch.Stop();
            return RawProcessResult.Failed($"{exception.GetType().Name}: {exception.Message}", stopwatch.Elapsed.TotalMilliseconds);
        }
        finally
        {
            process?.Dispose();
        }
    }

    private ProcessInfo BuildProcessInfo(
        RawProcessResult run,
        string projectDirectory,
        List<ArtifactInfo> artifacts)
    {
        var parsed = DiagnosticTextParser.ParseProcessOutput(
            run.StandardOutput,
            run.StandardError,
            projectDirectory);
        return new ProcessInfo
        {
            ExitCode = run.ExitCode,
            TimedOut = run.TimedOut,
            DurationMs = run.DurationMs,
            StartError = run.StartError,
            StandardOutput = NormalizeProcessLog(run.StandardOutput, projectDirectory),
            StandardError = NormalizeProcessLog(run.StandardError, projectDirectory),
            StandardOutputSha256 = PathUtil.Sha256Hex(run.StandardOutput),
            StandardErrorSha256 = PathUtil.Sha256Hex(run.StandardError),
            Diagnostics = DiagnosticTextParser.SortCanonical(parsed.Diagnostics),
            UnparsedOutput = parsed.UnparsedOutput,
            Artifacts = artifacts,
        };
    }

    private static string NormalizeProcessLog(string text, string projectDirectory)
    {
        var normalized = PathUtil.NormalizeTextLineEndings(text);
        var root = Path.GetFullPath(projectDirectory).TrimEnd('\\', '/');
        normalized = normalized.Replace(root, "<project>", StringComparison.OrdinalIgnoreCase);
        normalized = normalized.Replace(root.Replace('\\', '/'), "<project>", StringComparison.OrdinalIgnoreCase);
        return PathUtil.Truncate(normalized, 100000);
    }

    private static List<ArtifactInfo> SnapshotArtifacts(string projectDirectory, IReadOnlyList<string> excludedRelativePaths)
    {
        var excluded = new HashSet<string>(
            excludedRelativePaths.Select(path => Path.GetFullPath(Path.Combine(projectDirectory, path))),
            StringComparer.OrdinalIgnoreCase);
        var artifacts = new List<ArtifactInfo>();
        foreach (var file in Directory.EnumerateFiles(projectDirectory, "*", SearchOption.AllDirectories))
        {
            var fullPath = Path.GetFullPath(file);
            if (excluded.Contains(fullPath))
            {
                continue;
            }

            var bytes = File.ReadAllBytes(fullPath);
            string? text = null;
            try
            {
                text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                text = null;
            }

            artifacts.Add(new ArtifactInfo
            {
                RelativePath = PathUtil.ToSlash(Path.GetRelativePath(projectDirectory, fullPath)),
                SizeBytes = bytes.LongLength,
                Sha256 = PathUtil.Sha256Hex(bytes),
                Text = text,
            });
        }

        artifacts.Sort(static (left, right) => string.Compare(left.RelativePath, right.RelativePath, StringComparison.Ordinal));
        return artifacts;
    }

    private static void WriteLogs(string caseWorkDirectory, string backend, RawProcessResult run)
    {
        Directory.CreateDirectory(caseWorkDirectory);
        JsonIo.WriteText(Path.Combine(caseWorkDirectory, backend + ".stdout.log"), run.StandardOutput);
        JsonIo.WriteText(Path.Combine(caseWorkDirectory, backend + ".stderr.log"), run.StandardError);
    }

    private static bool ExpectedOutputsMatch(
        IReadOnlyList<ArtifactInfo> actualArtifacts,
        IReadOnlyList<EmitOutputBaseline> expectedOutputs,
        out string summary)
    {
        var actualByName = new Dictionary<string, ArtifactInfo>(StringComparer.Ordinal);
        foreach (var artifact in actualArtifacts)
        {
            var name = Path.GetFileName(artifact.RelativePath);
            if (!actualByName.TryAdd(name, artifact))
            {
                summary = $"multiple emitted artifacts share the file name '{name}'";
                return false;
            }
        }

        var expectedByName = expectedOutputs.ToDictionary(static output => output.FileName, StringComparer.Ordinal);
        var missing = expectedByName.Keys.Where(name => !actualByName.ContainsKey(name)).Order(StringComparer.Ordinal).ToArray();
        var unexpected = actualByName.Keys.Where(name => !expectedByName.ContainsKey(name)).Order(StringComparer.Ordinal).ToArray();
        var changed = expectedByName.Keys
            .Where(name => actualByName.TryGetValue(name, out var actual) && actual.Sha256 != expectedByName[name].Sha256)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (missing.Length == 0 && unexpected.Length == 0 && changed.Length == 0)
        {
            summary = "all expected outputs match";
            return true;
        }

        var parts = new List<string>();
        if (missing.Length > 0) parts.Add("missing: " + string.Join(", ", missing));
        if (unexpected.Length > 0) parts.Add("unexpected: " + string.Join(", ", unexpected));
        if (changed.Length > 0) parts.Add("content differs: " + string.Join(", ", changed));
        summary = string.Join("; ", parts);
        return false;
    }

    private static bool ArtifactSetsEqual(
        IReadOnlyList<ArtifactInfo> left,
        IReadOnlyList<ArtifactInfo> right,
        out string summary)
    {
        var rightMap = right.ToDictionary(static artifact => artifact.RelativePath, StringComparer.Ordinal);
        var leftMap = left.ToDictionary(static artifact => artifact.RelativePath, StringComparer.Ordinal);
        var missing = rightMap.Keys.Where(path => !leftMap.ContainsKey(path)).Order(StringComparer.Ordinal).ToArray();
        var unexpected = leftMap.Keys.Where(path => !rightMap.ContainsKey(path)).Order(StringComparer.Ordinal).ToArray();
        var changed = rightMap.Keys
            .Where(path => leftMap.TryGetValue(path, out var actual) &&
                           (actual.Sha256 != rightMap[path].Sha256 || actual.SizeBytes != rightMap[path].SizeBytes))
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (missing.Length == 0 && unexpected.Length == 0 && changed.Length == 0)
        {
            summary = "artifact paths and bytes match";
            return true;
        }

        var parts = new List<string>();
        if (missing.Length > 0) parts.Add("candidate missing: " + string.Join(", ", missing));
        if (unexpected.Length > 0) parts.Add("candidate unexpected: " + string.Join(", ", unexpected));
        if (changed.Length > 0) parts.Add("content differs: " + string.Join(", ", changed));
        summary = string.Join("; ", parts);
        return false;
    }

    private static string FormatExpectedOutputs(IReadOnlyList<EmitOutputBaseline> outputs)
    {
        if (outputs.Count == 0)
        {
            return "<no emitted files expected>";
        }

        var builder = new StringBuilder();
        foreach (var output in outputs)
        {
            if (builder.Length > 0) builder.Append("\n\n");
            builder.Append("//// [").Append(output.FileName).Append("] [sha256 ")
                .Append(output.Sha256[..12]).Append("]\n").Append(output.Text);
        }

        return PathUtil.Truncate(builder.ToString().TrimEnd('\n'), 12000);
    }

    private static string FormatArtifacts(IReadOnlyList<ArtifactInfo> artifacts)
    {
        if (artifacts.Count == 0)
        {
            return "<no emitted files>";
        }

        var builder = new StringBuilder();
        foreach (var artifact in artifacts)
        {
            if (builder.Length > 0) builder.Append("\n\n");
            builder.Append("//// [").Append(artifact.RelativePath).Append("] [")
                .Append(artifact.SizeBytes).Append(" bytes, sha256 ").Append(artifact.Sha256[..12]).Append("]\n");
            builder.Append(artifact.Text ?? "<binary output>");
        }

        return PathUtil.Truncate(builder.ToString().TrimEnd('\n'), 12000);
    }

    private static void AddCheck(List<CheckResult> checks, string name, bool passed, string? detail = null)
    {
        checks.Add(new CheckResult { Name = name, Passed = passed, Detail = detail });
    }

    private static void AddDifference(
        List<Difference> differences,
        string check,
        string summary,
        string? expected,
        string? actual)
    {
        differences.Add(new Difference
        {
            Check = check,
            Summary = summary,
            Expected = expected,
            Actual = actual,
        });
    }

    private static string MakeResultId(string manifestId, ExpandedConfiguration configuration) =>
        configuration.Name.Length == 0 ? manifestId : $"{manifestId}({configuration.Name})";

    private static string GetSuite(string source) =>
        source.Contains("/compiler/", StringComparison.Ordinal) ? "compiler" : "conformance";

    private static SourceMaterializationInfo BuildMaterializationInfo(ParsedTestContainer container, string manifestSource)
    {
        var rawNormalized = PathUtil.NormalizeTextLineEndings(container.RawText);
        var originalLineCount = CountTextLines(rawNormalized);
        var unit = container.Units.FirstOrDefault();
        var materialized = unit?.Content ?? string.Empty;
        var materializedLineCount = CountTextLines(materialized);
        return new SourceMaterializationInfo
        {
            SourcePath = manifestSource,
            RawSha256 = container.RawSha256,
            MaterializedSha256 = PathUtil.Sha256Hex(Encoding.UTF8.GetBytes(materialized)),
            OriginalLineCount = originalLineCount,
            MaterializedLineCount = materializedLineCount,
            UnitCount = container.Units.Count,
            UnitName = unit?.Name,
            StrippedDirectiveLineCount = container.StrippedDirectiveLineCount,
        };
    }

    private static int CountTextLines(string text)
    {
        if (text.Length == 0)
        {
            return 0;
        }

        var newlineCount = text.Count(static character => character == '\n');
        return text.EndsWith('\n') ? newlineCount : newlineCount + 1;
    }

    private static ConfigurationInfo BuildConfigurationInfo(ExpandedConfiguration configuration, string mode)
    {
        var varying = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in configuration.VaryingValues)
        {
            varying[ToTsConfigName(pair.Key)] = pair.Value;
        }

        var effective = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in configuration.Values)
        {
            effective[ToTsConfigName(pair.Key)] = pair.Value;
        }

        var runnerDefaults = new List<string>();
        if (!effective.ContainsKey("outDir"))
        {
            effective["outDir"] = "out";
            runnerDefaults.Add("outDir=out (isolated runner output directory)");
        }

        if (mode == "check")
        {
            effective["noEmit"] = "true";
            runnerDefaults.Add("noEmit=true (forced by manifest mode=check)");
        }

        effective["noErrorTruncation"] = "true";
        effective["skipDefaultLibCheck"] = "true";
        runnerDefaults.Add("noErrorTruncation=true (upstream harness default)");
        runnerDefaults.Add("skipDefaultLibCheck=true (upstream harness default)");

        return new ConfigurationInfo
        {
            Name = configuration.Name.Length == 0 ? null : configuration.Name,
            VaryingValues = new Dictionary<string, string>(varying, StringComparer.Ordinal),
            EffectiveOptions = new Dictionary<string, string>(effective, StringComparer.Ordinal),
            RunnerDefaults = runnerDefaults,
        };
    }

    private static string ToTsConfigName(string directiveName) => directiveName switch
    {
        "moduleresolution" => "moduleResolution",
        "skiplibcheck" => "skipLibCheck",
        "emitdeclarationonly" => "emitDeclarationOnly",
        "noemit" => "noEmit",
        "noemitonerror" => "noEmitOnError",
        "rootdir" => "rootDir",
        "outdir" => "outDir",
        _ => directiveName,
    };

    private static Dictionary<string, ModeCounts> BuildModeCounts(IReadOnlyList<CaseResult> results)
    {
        var modes = new SortedDictionary<string, ModeCounts>(StringComparer.Ordinal);
        foreach (var result in results)
        {
            if (!modes.TryGetValue(result.Mode, out var counts))
            {
                counts = new ModeCounts();
                modes[result.Mode] = counts;
            }

            switch (result.Status)
            {
                case "pass":
                    counts.Passed++;
                    break;
                case "fail":
                    counts.Failed++;
                    break;
                default:
                    counts.Skipped++;
                    break;
            }
        }

        return new Dictionary<string, ModeCounts>(modes, StringComparer.Ordinal);
    }

    private static List<TagCounts> BuildTagCounts(IReadOnlyList<CaseResult> results)
    {
        var tags = new SortedDictionary<string, TagCounts>(StringComparer.Ordinal);
        foreach (var result in results)
        {
            foreach (var tag in result.Tags)
            {
                if (!tags.TryGetValue(tag, out var counts))
                {
                    counts = new TagCounts { Tag = tag };
                    tags[tag] = counts;
                }

                switch (result.Status)
                {
                    case "pass":
                        counts.Passed++;
                        break;
                    case "fail":
                        counts.Failed++;
                        break;
                    default:
                        counts.Skipped++;
                        break;
                }
            }
        }

        return tags.Values.ToList();
    }

    private static ToolInfo ProbeTool(string executablePath)
    {
        var fullPath = Path.GetFullPath(executablePath);
        string? version = null;
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = fullPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("--version");
            using var process = Process.Start(startInfo);
            if (process is not null)
            {
                var output = process.StandardOutput.ReadToEnd();
                _ = process.StandardError.ReadToEnd();
                if (process.WaitForExit(5000))
                {
                    version = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
                }
                else
                {
                    process.Kill(entireProcessTree: true);
                }
            }
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            version = null;
        }

        return new ToolInfo
        {
            Path = PathUtil.ToSlash(fullPath),
            SizeBytes = new FileInfo(fullPath).Length,
            Sha256 = PathUtil.FileSha256(fullPath),
            Version = version,
        };
    }

    private sealed class RawProcessResult
    {
        public int? ExitCode { get; init; }
        public bool TimedOut { get; init; }
        public double DurationMs { get; init; }
        public string StandardOutput { get; init; } = string.Empty;
        public string StandardError { get; init; } = string.Empty;
        public string? StartError { get; init; }

        public static RawProcessResult Failed(string error, double durationMs = 0) => new()
        {
            StartError = error,
            DurationMs = Math.Round(durationMs, 3),
        };
    }
}
