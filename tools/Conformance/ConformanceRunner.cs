using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TypeScriptCS.Processes;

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
    public string? BaselinePath { get; init; }
    public string? GateBaselinePath { get; init; }
    public bool Gate { get; init; }
    public Regex? Filter { get; init; }
    public string? FilterPattern { get; init; }
    public int TimeoutMs { get; init; } = 15000;
}

internal sealed class ConformanceRunOutcome
{
    public required SummaryReport Summary { get; init; }
    public required ResultsReport Results { get; init; }
    public required InventoryReport Inventory { get; init; }
    public ComparisonReport? Comparison { get; init; }
    public RegressionGateReport? Gate { get; init; }
}

internal sealed class ConformanceRunner
{
    private static readonly Regex ReferencePathRegex = new(
        @"reference\s+path",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly ConformanceRunOptions _options;
    private readonly LoadedManifest _manifest;
    private readonly ProvenanceInfo _provenance;
    private readonly string _outputRoot;
    private readonly string _workRoot;
    private readonly string _baselineRoot;
    private readonly LoadedConformanceBaseline? _comparisonBaseline;
    private readonly LoadedConformanceBaseline? _gateBaseline;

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
        if (!string.IsNullOrWhiteSpace(options.BaselinePath))
        {
            _comparisonBaseline = BaselineLoader.Load(options.BaselinePath);
        }

        if (options.Gate)
        {
            if (string.IsNullOrWhiteSpace(options.GateBaselinePath))
            {
                throw new ArgumentException("--gate requires a conformance baseline; provide --gate-baseline <path>.");
            }

            var gatePath = Path.GetFullPath(options.GateBaselinePath);
            var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            _gateBaseline = _comparisonBaseline is not null &&
                            string.Equals(_comparisonBaseline.FullPath, gatePath, pathComparison)
                ? _comparisonBaseline
                : BaselineLoader.Load(gatePath);
        }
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
            if (expansion.Configurations.Count == 0)
            {
                var preSkip = GetPreExecutionSkip(container, sourcePath, manifestCase.Mode, container.CompilerSettings);
                if (preSkip is not null)
                {
                    results.Add(CreateSkipResult(manifestCase, container, expansion, configuration: null, preSkip));
                }
                else if (expansion.GlobalSkip is not null)
                {
                    results.Add(CreateSkipResult(manifestCase, container, expansion, configuration: null, expansion.GlobalSkip));
                }

                continue;
            }

            foreach (var configuration in expansion.Configurations)
            {
                var preSkip = GetPreExecutionSkip(container, sourcePath, manifestCase.Mode, configuration.Values);
                if (preSkip is not null)
                {
                    results.Add(CreateSkipResult(manifestCase, container, expansion, configuration, preSkip));
                    continue;
                }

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

        var triageGroups = BuildTriageGroups(results);
        var oracleDiscrepancies = BuildOracleDiscrepancies(results);
        ComparisonReport? comparison = null;
        ComparisonSummary? comparisonSummary = null;
        string? comparisonPath = null;
        if (_comparisonBaseline is not null)
        {
            comparisonPath = Path.Combine(_outputRoot, "comparison.json");
            comparison = BuildComparison(results, generatedAt);
            JsonIo.WriteJson(comparisonPath, comparison);
            comparisonSummary = new ComparisonSummary
            {
                BaselineName = comparison.BaselineName,
                BaselinePath = comparison.BaselinePath,
                Filtered = comparison.Filtered,
                Baseline = comparison.Baseline,
                Current = comparison.Current,
                MatchedBaseline = comparison.MatchedBaseline,
                BaselineCohortInCurrent = comparison.BaselineCohortInCurrent,
                NewCohortInCurrent = comparison.NewCohortInCurrent,
                AddedConfigurationCount = comparison.AddedConfigurationCount,
                RemovedConfigurationCount = comparison.RemovedConfigurationCount,
                BaselineExecutedPassRate = comparison.Baseline.PassRateOfExecuted,
                CurrentExecutedPassRate = comparison.Current.PassRateOfExecuted,
                BaselineCohortExecutedPassRate = comparison.BaselineCohortInCurrent.PassRateOfExecuted,
                NewCohortExecutedPassRate = comparison.NewCohortInCurrent.PassRateOfExecuted,
                MatchedBaselineExecutedPassRate = comparison.MatchedBaseline.PassRateOfExecuted,
                ExecutedPassRateDeltaPoints = DeltaPoints(
                    comparison.Current.PassRateOfExecuted,
                    comparison.Baseline.PassRateOfExecuted),
                CohortExecutedPassRateDeltaPoints = DeltaPoints(
                    comparison.BaselineCohortInCurrent.PassRateOfExecuted,
                    comparison.MatchedBaseline.PassRateOfExecuted),
                NewlyFixedCount = comparison.NewlyFixed.Count,
                NewlyPassingAfterSkipCount = comparison.NewlyPassingAfterSkip.Count,
                NewlyExecutedCount = comparison.NewlyExecuted.Count,
                RegressionCount = comparison.Regressions.Count,
                NewlySkippedCount = comparison.NewlySkipped.Count,
                NewlyFixedIds = comparison.NewlyFixed.Select(static item => item.Id).ToList(),
                NewlyPassingAfterSkipIds = comparison.NewlyPassingAfterSkip.Select(static item => item.Id).ToList(),
                NewlyExecutedIds = comparison.NewlyExecuted.Select(static item => item.Id).ToList(),
                RegressionIds = comparison.Regressions.Select(static item => item.Id).ToList(),
                NewlySkippedIds = comparison.NewlySkipped.Select(static item => item.Id).ToList(),
                NewlyPassedClusters = BuildChangeClusters(
                    comparison.NewlyFixed.Concat(comparison.NewlyPassingAfterSkip),
                    static change => change.ManifestCluster),
                NewlyExecutedClusters = BuildChangeClusters(
                    comparison.NewlyExecuted,
                    static change => change.ManifestCluster),
                RegressionClusters = BuildChangeClusters(
                    comparison.Regressions,
                    static change => change.ManifestCluster),
                RegressionTriageClusters = BuildChangeClusters(
                    comparison.Regressions,
                    static change => change.TriageCluster ?? "unclassified"),
                ReportPath = PathUtil.ToSlash(comparisonPath),
            };
        }

        RegressionGateReport? gateReport = null;
        GateSummary? gateSummary = null;
        string? gatePath = null;
        if (_options.Gate)
        {
            gatePath = Path.Combine(_outputRoot, "gate.json");
            var selectedManifestIds = selectedCases.Select(static item => item.Id).ToHashSet(StringComparer.Ordinal);
            var currentCases = results
                .Select(static result => new GateCurrentCase(
                    OutcomeNormalizer.Normalize(
                        result.Id,
                        result.ManifestId,
                        result.Status,
                        result.Skip?.Code,
                        result.Checks.Where(static check => !check.Passed).Select(static check => check.Name)),
                    result.Cluster,
                    result.Triage?.Cluster))
                .ToList();
            gateReport = RegressionGateEvaluator.Evaluate(
                _gateBaseline!,
                currentCases,
                filtered: _options.Filter is not null,
                filterPattern: _options.FilterPattern,
                selectedManifestIds,
                _manifest.Manifest.Name,
                _manifest.Sha256,
                generatedAt);
            JsonIo.WriteJson(gatePath, gateReport);
            gateSummary = RegressionGateEvaluator.ToSummary(gateReport, gatePath);
        }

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
        var byCluster = BuildClusterCounts(results);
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
            ByCluster = byCluster,
            TriageGroups = triageGroups,
            OracleDiscrepancies = oracleDiscrepancies,
            Comparison = comparisonSummary,
            Gate = gateSummary,
            Reports = new ReportPaths
            {
                Summary = PathUtil.ToSlash(summaryPath),
                Inventory = PathUtil.ToSlash(inventoryPath),
                Results = PathUtil.ToSlash(resultsPath),
                WorkDirectory = PathUtil.ToSlash(_workRoot),
                Comparison = comparisonPath is null ? null : PathUtil.ToSlash(comparisonPath),
                Gate = gatePath is null ? null : PathUtil.ToSlash(gatePath),
            },
        };
        JsonIo.WriteJson(summaryPath, summary);

        return new ConformanceRunOutcome
        {
            Summary = summary,
            Results = resultsReport,
            Inventory = inventory,
            Comparison = comparison,
            Gate = gateReport,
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

        var units = container.Units;
        var sourceStem = Path.GetFileNameWithoutExtension(container.SourcePath);
        var configuredStem = configuration.Name.Length == 0
            ? sourceStem
            : $"{sourceStem}({configuration.Name})";
        var rootUnitPaths = SelectRootUnitPaths(container);
        var errorsBaselinePath = Path.Combine(_baselineRoot, configuredStem + ".errors.txt");
        var errorsBaselineExists = File.Exists(errorsBaselinePath);
        var expectedParse = errorsBaselineExists
            ? DiagnosticTextParser.ParseExpected(TextSourceReader.ReadUtf8(errorsBaselinePath))
            : new DiagnosticParseResult();
        var expectedDiagnostics = expectedParse.Diagnostics;
        var expectedDiagnosticCount = expectedDiagnostics.Count;

        var effectiveNoEmit = IsEffectiveNoEmit(manifestCase.Mode, configuration.Values);
        var noEmitOnError = configuration.Values.TryGetValue("noemitonerror", out var noEmitOnErrorValue) &&
                            noEmitOnErrorValue == "true";
        var hasNonDtsFiles = units.Any(static unit => !IsDeclarationUnitPath(NormalizeUnitPath(unit.Name)));
        var emitBaselinePath = Path.Combine(_baselineRoot, configuredStem + ".js");
        EmitBaseline? emitBaseline = null;
        EmitBaseline? mapBaseline = null;
        if (!effectiveNoEmit)
        {
            if (File.Exists(emitBaselinePath))
            {
                emitBaseline = EmitBaselineLoader.Load(emitBaselinePath, units);
                if (!emitBaseline.LayoutValid)
                {
                    return CreateSkipResult(
                        manifestCase,
                        container,
                        expansion,
                        configuration,
                        new SkipReason
                        {
                            Code = "emit-baseline-layout-mismatch",
                            Detail = emitBaseline.LayoutDetail ?? "could not align baseline source sections with materialized units",
                        });
                }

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

                if (emitBaseline.HasDuplicateOutputNames)
                {
                    return CreateSkipResult(
                        manifestCase,
                        container,
                        expansion,
                        configuration,
                        new SkipReason
                        {
                            Code = "duplicate-emit-section-name",
                            Detail = "official emit baseline contains multiple output sections with the same base file name",
                        });
                }
            }
            else if (hasNonDtsFiles && !(expectedDiagnosticCount > 0 && noEmitOnError))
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

            var usesSourceMap = configuration.Values.TryGetValue("sourcemap", out var sourceMapValue) && sourceMapValue == "true";
            var usesDeclarationMap = configuration.Values.TryGetValue("declarationmap", out var declarationMapValue) &&
                                     declarationMapValue == "true";
            if (usesSourceMap || usesDeclarationMap)
            {
                var mapBaselinePath = Path.Combine(_baselineRoot, configuredStem + ".js.map");
                if (File.Exists(mapBaselinePath))
                {
                    mapBaseline = EmitBaselineLoader.LoadMapBaseline(mapBaselinePath);
                    if (!mapBaseline.LayoutValid)
                    {
                        return CreateSkipResult(
                            manifestCase,
                            container,
                            expansion,
                            configuration,
                            new SkipReason
                            {
                                Code = "map-baseline-layout-mismatch",
                                Detail = mapBaseline.LayoutDetail ?? "could not parse official map baseline sections",
                            });
                    }

                    if (mapBaseline.HasDuplicateOutputNames)
                    {
                        return CreateSkipResult(
                            manifestCase,
                            container,
                            expansion,
                            configuration,
                            new SkipReason
                            {
                                Code = "duplicate-map-section-name",
                                Detail = "official map baseline contains duplicate output section names",
                            });
                    }
                }
            }
        }

        var expectedOutputs = new List<EmitOutputBaseline>();
        if (emitBaseline is not null)
        {
            expectedOutputs.AddRange(emitBaseline.Outputs);
        }

        if (mapBaseline is not null)
        {
            expectedOutputs.AddRange(mapBaseline.Outputs);
        }

        var expectedInfo = new ExpectedInfo
        {
            DiagnosticsBaselinePresent = errorsBaselineExists,
            DiagnosticsBaselinePath = errorsBaselineExists
                ? PathUtil.ToSlash(Path.GetRelativePath(_options.TypeScriptSubmoduleRoot, errorsBaselinePath))
                : null,
            DiagnosticsBaselineSha256 = errorsBaselineExists ? PathUtil.FileSha256(errorsBaselinePath) : null,
            Diagnostics = expectedDiagnostics.ToList(),
            EmitBaselinePath = emitBaseline?.Exists == true
                ? PathUtil.ToSlash(Path.GetRelativePath(_options.TypeScriptSubmoduleRoot, emitBaselinePath))
                : null,
            EmitBaselineSha256 = emitBaseline?.RawSha256,
            MapBaselinePresent = mapBaseline?.Exists == true,
            MapBaselinePath = mapBaseline?.Exists == true
                ? PathUtil.ToSlash(Path.GetRelativePath(_options.TypeScriptSubmoduleRoot, mapBaseline.Path!))
                : null,
            MapBaselineSha256 = mapBaseline?.RawSha256,
            Artifacts = expectedOutputs.Select(static output => new ExpectedArtifactInfo
            {
                FileName = output.FileName,
                Sha256 = output.Sha256,
                Text = output.Text,
                Kind = output.Kind,
            }).ToList(),
            EmitBaselinePresent = emitBaseline?.Exists == true,
        };

        var caseWorkDirectory = Path.Combine(_workRoot, safeId);
        var oracleDirectory = Path.Combine(caseWorkDirectory, "oracle");
        var candidateDirectory = Path.Combine(caseWorkDirectory, "candidate");
        PrepareProject(oracleDirectory, units, rootUnitPaths, configuration, manifestCase.Mode, effectiveNoEmit);
        PrepareProject(candidateDirectory, units, rootUnitPaths, configuration, manifestCase.Mode, effectiveNoEmit);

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

        var excludedInputs = new List<string> { "tsconfig.json" };
        excludedInputs.AddRange(units.Select(static unit => NormalizeUnitPath(unit.Name)));
        var oracleArtifacts = SnapshotArtifacts(oracleDirectory, excludedInputs);
        var candidateArtifacts = SnapshotArtifacts(candidateDirectory, excludedInputs);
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

        // Pinned typescript-go 7.1 exit statuses distinguish diagnostics with outputs
        // generated (2) from diagnostics with outputs skipped (1). noEmit diagnostics still
        // exit 2; noEmitOnError forces status 1. Without noEmitOnError, declaration emit can
        // still be blocked by declaration diagnostics while JS emits, so both 1 and 2 are
        // valid diagnostic statuses when emit is enabled.
        var allowedOracleExitCodes = GetAllowedOracleExitCodes(expectedDiagnosticCount, effectiveNoEmit, noEmitOnError);
        var expectedOracleExitLabel = string.Join(
            " or ",
            allowedOracleExitCodes.Select(static code => code.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var oracleExitConsistent = oracleCompleted &&
                                   oracleProcess.ExitCode is { } oracleExitCode &&
                                   allowedOracleExitCodes.Contains(oracleExitCode);
        AddCheck(checks, "oracle-exit-code-consistent", oracleExitConsistent);
        if (!oracleExitConsistent)
        {
            AddDifference(
                differences,
                "oracle-exit-code-consistent",
                "Pinned oracle exit code does not match the pinned typescript-go exit-status convention for the baseline result.",
                expectedOracleExitLabel,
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

        var candidateExitConsistent = candidateCompleted &&
                                      candidateProcess.ExitCode is { } candidateExitCode &&
                                      allowedOracleExitCodes.Contains(candidateExitCode);
        AddCheck(checks, "candidate-exit-code-consistent", candidateExitConsistent);
        if (!candidateExitConsistent)
        {
            AddDifference(
                differences,
                "candidate-exit-code-consistent",
                "Candidate exit code does not match the pinned typescript-go exit-status convention for the baseline result.",
                expectedOracleExitLabel,
                candidateProcess.ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "<no exit code>");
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
        var status = failedChecks.Count == 0 ? "pass" : "fail";
        var triage = status == "fail"
            ? BuildTriageInfo(failedChecks, differences, expectedDiagnostics, oracleProcess.Diagnostics, candidateProcess.Diagnostics)
            : null;
        return new CaseResult
        {
            Id = resultId,
            ManifestId = manifestCase.Id,
            Source = manifestCase.Source,
            Suite = GetSuite(manifestCase.Source),
            Mode = manifestCase.Mode,
            Cluster = manifestCase.Cluster,
            Tags = manifestCase.Tags,
            Status = status,
            Reasons = failedChecks,
            Directives = container.Directives.ToList(),
            UnsupportedDirectives = expansion.UnsupportedDirectives,
            Configuration = BuildConfigurationInfo(configuration, manifestCase.Mode),
            SourceMaterialization = BuildMaterializationInfo(container, manifestCase.Source),
            Expected = expectedInfo,
            Oracle = oracleProcess,
            Candidate = candidateProcess,
            Triage = triage,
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
            Cluster = manifestCase.Cluster,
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

    internal static bool IsEffectiveNoEmit(
        string mode,
        IReadOnlyDictionary<string, string>? effectiveOptions)
    {
        if (string.Equals(mode, "check", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return effectiveOptions is not null &&
               effectiveOptions.TryGetValue("noemit", out var noEmitValue) &&
               string.Equals(noEmitValue, "true", StringComparison.OrdinalIgnoreCase);
    }

    internal static int[] GetAllowedOracleExitCodes(
        int expectedDiagnosticCount,
        bool effectiveNoEmit,
        bool noEmitOnError)
    {
        if (expectedDiagnosticCount == 0)
        {
            return [0];
        }

        if (effectiveNoEmit)
        {
            return [2];
        }

        return noEmitOnError ? [1] : [1, 2];
    }

    internal static SkipReason? GetPreExecutionSkip(
        ParsedTestContainer container,
        string sourcePath,
        string mode = "official",
        IReadOnlyDictionary<string, string>? effectiveOptions = null)
    {
        var currentDirectory = container.Directives
            .LastOrDefault(static directive => directive.Name == "currentdirectory");
        if (currentDirectory is not null &&
            currentDirectory.Value.Length > 0 &&
            currentDirectory.Value != ".")
        {
            return new SkipReason
            {
                Code = "unsupported-current-directory",
                Detail = $"@currentdirectory: {currentDirectory.Value} requires virtual-root filesystem mapping",
            };
        }

        var symlinkDirectives = container.Directives
            .Where(static directive => directive.Name is "symlink" or "link")
            .Select(static directive => "@" + directive.Name)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (symlinkDirectives.Length > 0)
        {
            return new SkipReason
            {
                Code = "unsupported-symlink-fixture",
                Detail = "directives: " + string.Join(", ", symlinkDirectives),
            };
        }

        if (container.HadCodeBeforeFirstFilename)
        {
            return new SkipReason
            {
                Code = "code-before-first-filename",
                Detail = "non-comment test content appears before the first @filename directive",
            };
        }

        if (container.Units.Count == 0)
        {
            return new SkipReason { Code = "empty-test-container", Detail = "no source units were materialized" };
        }

        var normalizedUnitPaths = new List<string>(container.Units.Count);
        var seenUnitPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var unit in container.Units)
        {
            var normalizedPath = TryNormalizeUnitPath(unit.Name);
            if (normalizedPath is null)
            {
                return new SkipReason
                {
                    Code = "unsafe-or-unsupported-unit-path",
                    Detail = $"unit name '{unit.Name}' is rooted, escapes the project, or is empty",
                };
            }

            if (!seenUnitPaths.Add(normalizedPath))
            {
                return new SkipReason
                {
                    Code = "duplicate-unit-name",
                    Detail = $"multiple units resolve to '{normalizedPath}'",
                };
            }

            var baseName = normalizedPath[(normalizedPath.LastIndexOf('/') + 1)..];
            if (baseName.Equals("tsconfig.json", StringComparison.OrdinalIgnoreCase) ||
                baseName.Equals("jsconfig.json", StringComparison.OrdinalIgnoreCase))
            {
                return new SkipReason
                {
                    Code = "embedded-tsconfig-fixture",
                    Detail = $"unit '{normalizedPath}' is an embedded project configuration",
                };
            }

            if (!IsSupportedUnitPath(normalizedPath))
            {
                return new SkipReason
                {
                    Code = "unsupported-source-extension",
                    Detail = $"unit '{unit.Name}' is not a supported .ts/.tsx/.mts/.cts/.json or declaration file",
                };
            }

            normalizedUnitPaths.Add(normalizedPath);
        }

        if (!normalizedUnitPaths.Any(static path => !IsJsonUnitPath(path)))
        {
            return new SkipReason
            {
                Code = "no-source-units",
                Detail = "no .ts, .tsx, .mts, or .cts source units were materialized",
            };
        }

        if (container.Units.Any(static unit => unit.Content.Contains("/.lib/", StringComparison.Ordinal)))
        {
            return new SkipReason
            {
                Code = "custom-lib-fixture",
                Detail = "test references the upstream /.lib virtual fixture directory",
            };
        }

        var effectiveNoEmit = IsEffectiveNoEmit(mode, effectiveOptions ?? container.CompilerSettings);
        if (!effectiveNoEmit)
        {
            var hasExplicitOutDir = container.CompilerSettings.TryGetValue("outdir", out var configuredOutDir);
            var outDir = hasExplicitOutDir ? TryNormalizeUnitPath(configuredOutDir!) ?? "." : null;
            if (outDir is not null && outDir != ".")
            {
                var outPrefix = outDir + "/";
                if (normalizedUnitPaths.Any(path => path.Equals(outDir, StringComparison.OrdinalIgnoreCase) ||
                                                    path.StartsWith(outPrefix, StringComparison.OrdinalIgnoreCase)))
                {
                    return new SkipReason
                    {
                        Code = "unit-collides-with-output-directory",
                        Detail = $"a materialized unit is inside outDir '{outDir}'",
                    };
                }
            }

            var hasExplicitDeclarationDir = container.CompilerSettings.TryGetValue("declarationdir", out var configuredDeclarationDir);
            var declarationDir = hasExplicitDeclarationDir ? TryNormalizeUnitPath(configuredDeclarationDir!) ?? "." : null;
            var willEmitDeclarations =
                (container.CompilerSettings.TryGetValue("declaration", out var declarationSetting) &&
                 declarationSetting.Equals("true", StringComparison.OrdinalIgnoreCase)) ||
                (container.CompilerSettings.TryGetValue("emitdeclarationonly", out var emitDeclarationOnlySetting) &&
                 emitDeclarationOnlySetting.Equals("true", StringComparison.OrdinalIgnoreCase));
            if (willEmitDeclarations && declarationDir is not null && declarationDir != ".")
            {
                var declarationPrefix = declarationDir + "/";
                if (normalizedUnitPaths.Any(path => path.Equals(declarationDir, StringComparison.OrdinalIgnoreCase) ||
                                                    path.StartsWith(declarationPrefix, StringComparison.OrdinalIgnoreCase)))
                {
                    return new SkipReason
                    {
                        Code = "unit-collides-with-output-directory",
                        Detail = $"a materialized unit is inside declarationDir '{declarationDir}'",
                    };
                }
            }

            if (willEmitDeclarations &&
                (outDir is null || outDir == ".") &&
                (declarationDir is null || declarationDir == "."))
            {
                var unitPathSet = normalizedUnitPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var path in normalizedUnitPaths)
                {
                    var emittedDeclaration = GetDeclarationOutputPath(path);
                    if (emittedDeclaration is not null && unitPathSet.Contains(emittedDeclaration))
                    {
                        return new SkipReason
                        {
                            Code = "unit-collides-with-emitted-output",
                            Detail = $"unit '{path}' would emit a declaration over materialized unit '{emittedDeclaration}'",
                        };
                    }
                }
            }
        }

        return null;
    }

    internal static List<string> SelectRootUnitPaths(ParsedTestContainer container)
    {
        var units = container.Units
            .Select(static unit =>
            {
                var path = NormalizeUnitPath(unit.Name);
                return (Unit: unit, Path: path, IsJson: IsJsonUnitPath(path));
            })
            .Where(static unit => !unit.IsJson)
            .ToList();
        var paths = units.Select(static unit => unit.Path).ToList();
        if (paths.Count <= 1)
        {
            return paths;
        }

        var lastContent = units[^1].Unit.Content;
        var hasNoImplicitReferences = container.CompilerSettings.TryGetValue("noimplicitreferences", out var value) &&
                                      value.Length > 0;
        if (hasNoImplicitReferences ||
            lastContent.Contains("require(", StringComparison.Ordinal) ||
            ReferencePathRegex.IsMatch(lastContent))
        {
            return [units[^1].Path];
        }

        return paths;
    }

    internal static bool IsSupportedUnitPath(string normalizedPath) =>
        normalizedPath.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
        normalizedPath.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase) ||
        normalizedPath.EndsWith(".mts", StringComparison.OrdinalIgnoreCase) ||
        normalizedPath.EndsWith(".cts", StringComparison.OrdinalIgnoreCase) ||
        IsJsonUnitPath(normalizedPath);

    internal static bool IsJsonUnitPath(string normalizedPath) =>
        normalizedPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    internal static bool IsDeclarationUnitPath(string normalizedPath) =>
        normalizedPath.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase) ||
        normalizedPath.EndsWith(".d.mts", StringComparison.OrdinalIgnoreCase) ||
        normalizedPath.EndsWith(".d.cts", StringComparison.OrdinalIgnoreCase);

    private static string? GetDeclarationOutputPath(string normalizedPath)
    {
        if (IsJsonUnitPath(normalizedPath) || IsDeclarationUnitPath(normalizedPath))
        {
            return null;
        }

        if (normalizedPath.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase) ||
            normalizedPath.EndsWith(".ts", StringComparison.OrdinalIgnoreCase))
        {
            var extensionLength = normalizedPath.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase) ? 4 : 3;
            return normalizedPath[..^extensionLength] + ".d.ts";
        }

        if (normalizedPath.EndsWith(".mts", StringComparison.OrdinalIgnoreCase))
        {
            return normalizedPath[..^4] + ".d.mts";
        }

        if (normalizedPath.EndsWith(".cts", StringComparison.OrdinalIgnoreCase))
        {
            return normalizedPath[..^4] + ".d.cts";
        }

        return null;
    }

    internal static string? TryNormalizeUnitPath(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return null;
        }

        var trimmed = rawName.Trim();
        var normalized = trimmed.Replace('\\', '/');
        // Official fixtures use a single leading '/' for paths rooted at the virtual project root.
        // Keep Windows rooted paths and UNC paths rejected; map one leading '/' into the project root.
        if (trimmed.StartsWith('\\') ||
            normalized.StartsWith("//", StringComparison.Ordinal))
        {
            return null;
        }

        if (normalized.StartsWith('/', StringComparison.Ordinal))
        {
            normalized = normalized[1..];
        }

        if (string.IsNullOrEmpty(normalized) ||
            normalized.Contains(':', StringComparison.Ordinal) ||
            Path.IsPathRooted(normalized))
        {
            return null;
        }

        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var cleaned = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            if (part == ".")
            {
                continue;
            }

            if (part == ".." || part.Length == 0)
            {
                return null;
            }

            if (part.EndsWith(' ') || part.EndsWith('.') ||
                part.Any(static character => character < 32 || character is '<' or '>' or ':' or '"' or '|' or '?' or '*') ||
                IsWindowsReservedName(part))
            {
                return null;
            }

            cleaned.Add(part);
        }

        return cleaned.Count == 0 ? null : string.Join('/', cleaned);
    }

    private static bool IsWindowsReservedName(string part)
    {
        var stem = part.Split('.', 2)[0];
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("NUL", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return stem.Length == 4 &&
               (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
               stem[3] is >= '1' and <= '9';
    }

    private static string NormalizeUnitPath(string rawName) =>
        TryNormalizeUnitPath(rawName) ?? rawName.Replace('\\', '/');

    private static void PrepareProject(
        string projectDirectory,
        IReadOnlyList<ParsedTestUnit> units,
        IReadOnlyList<string> rootUnitPaths,
        ExpandedConfiguration configuration,
        string mode,
        bool effectiveNoEmit)
    {
        Directory.CreateDirectory(projectDirectory);
        // Match the upstream test harness defaults, then let explicit directives override them.
        var compilerOptions = new JsonObject
        {
            ["noErrorTruncation"] = true,
            ["skipDefaultLibCheck"] = true,
        };
        foreach (var spec in OptionCatalog.All)
        {
            if (!spec.IsCompilerOption ||
                !configuration.Values.TryGetValue(spec.Name, out var value) ||
                spec.TsConfigName is null)
            {
                continue;
            }

            switch (spec.Kind)
            {
                case OptionValueKind.Boolean:
                    compilerOptions[spec.TsConfigName] = value == "true";
                    break;
                case OptionValueKind.List:
                    var list = new JsonArray();
                    foreach (var library in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        list.Add(library);
                    }

                    compilerOptions[spec.TsConfigName] = list;
                    break;
                default:
                    compilerOptions[spec.TsConfigName] = value;
                    break;
            }
        }

        if (mode == "check")
        {
            compilerOptions["noEmit"] = true;
        }

        var files = new JsonArray();
        foreach (var rootUnitPath in rootUnitPaths)
        {
            files.Add(rootUnitPath);
        }

        var root = new JsonObject
        {
            ["compilerOptions"] = compilerOptions,
            ["files"] = files,
        };
        JsonIo.WriteText(Path.Combine(projectDirectory, "tsconfig.json"), root.ToJsonString(JsonIo.Indented) + "\n");
        var projectFull = Path.GetFullPath(projectDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                          Path.DirectorySeparatorChar;
        foreach (var unit in units)
        {
            var relativePath = NormalizeUnitPath(unit.Name);
            var fullPath = Path.GetFullPath(Path.Combine(
                projectDirectory,
                relativePath.Replace('/', Path.DirectorySeparatorChar)));
            if (!fullPath.StartsWith(projectFull, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Refusing to materialize unit outside project directory: {unit.Name}");
            }

            var parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            JsonIo.WriteText(fullPath, unit.Content);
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
            using var job = ProcessTreeJob.TryAttach(process);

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
            ProcessTreeJob.KillIfRunning(process);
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
        var normalizedStdout = NormalizeProcessLog(run.StandardOutput, projectDirectory);
        var normalizedStderr = NormalizeProcessLog(run.StandardError, projectDirectory);
        return new ProcessInfo
        {
            ExitCode = run.ExitCode,
            TimedOut = run.TimedOut,
            DurationMs = run.DurationMs,
            StartError = run.StartError,
            StandardOutput = normalizedStdout,
            StandardError = normalizedStderr,
            StandardOutputSha256 = PathUtil.Sha256Hex(normalizedStdout),
            StandardErrorSha256 = PathUtil.Sha256Hex(normalizedStderr),
            Diagnostics = parsed.Diagnostics.ToList(),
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
        var unitInfos = new List<SourceUnitInfo>(container.Units.Count);
        var materializedLineCount = 0;
        foreach (var unit in container.Units)
        {
            var normalizedPath = NormalizeUnitPath(unit.Name);
            var lineCount = CountTextLines(unit.Content);
            materializedLineCount += lineCount;
            unitInfos.Add(new SourceUnitInfo
            {
                Name = unit.Name,
                RelativePath = normalizedPath,
                Sha256 = PathUtil.Sha256Hex(Encoding.UTF8.GetBytes(unit.Content)),
                LineCount = lineCount,
                IsDeclaration = IsDeclarationUnitPath(normalizedPath),
            });
        }

        var materializedSha = unitInfos.Count switch
        {
            0 => PathUtil.Sha256Hex(Encoding.UTF8.GetBytes(string.Empty)),
            1 => unitInfos[0].Sha256,
            _ => PathUtil.Sha256Hex(string.Join(
                "\n",
                unitInfos.Select(static unit => $"{unit.RelativePath}\t{unit.Sha256}"))),
        };
        var firstUnit = unitInfos.FirstOrDefault();
        return new SourceMaterializationInfo
        {
            SourcePath = manifestSource,
            RawSha256 = container.RawSha256,
            MaterializedSha256 = materializedSha,
            OriginalLineCount = originalLineCount,
            MaterializedLineCount = materializedLineCount,
            UnitCount = container.Units.Count,
            UnitName = firstUnit?.Name,
            StrippedDirectiveLineCount = container.StrippedDirectiveLineCount,
            Units = unitInfos,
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
            if (OptionCatalog.ByName.TryGetValue(pair.Key, out var spec) && spec.IsCompilerOption)
            {
                varying[ToTsConfigName(pair.Key)] = pair.Value;
            }
        }

        var effective = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in configuration.Values)
        {
            if (OptionCatalog.ByName.TryGetValue(pair.Key, out var spec) && spec.IsCompilerOption)
            {
                effective[ToTsConfigName(pair.Key)] = pair.Value;
            }
        }

        var runnerDefaults = new List<string>();
        if (mode == "check")
        {
            effective["noEmit"] = "true";
            runnerDefaults.Add("noEmit=true (forced by manifest mode=check)");
        }

        if (!effective.ContainsKey("noErrorTruncation"))
        {
            effective["noErrorTruncation"] = "true";
            runnerDefaults.Add("noErrorTruncation=true (upstream harness default)");
        }

        if (!effective.ContainsKey("skipDefaultLibCheck"))
        {
            effective["skipDefaultLibCheck"] = "true";
            runnerDefaults.Add("skipDefaultLibCheck=true (upstream harness default)");
        }

        return new ConfigurationInfo
        {
            Name = configuration.Name.Length == 0 ? null : configuration.Name,
            VaryingValues = new Dictionary<string, string>(varying, StringComparer.Ordinal),
            EffectiveOptions = new Dictionary<string, string>(effective, StringComparer.Ordinal),
            RunnerDefaults = runnerDefaults,
        };
    }

    private static string ToTsConfigName(string directiveName) => OptionCatalog.ToTsConfigName(directiveName);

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

    private static List<ClusterCounts> BuildClusterCounts(IReadOnlyList<CaseResult> results)
    {
        var clusters = new SortedDictionary<string, ClusterCounts>(StringComparer.Ordinal);
        foreach (var result in results)
        {
            if (!clusters.TryGetValue(result.Cluster, out var counts))
            {
                counts = new ClusterCounts { Cluster = result.Cluster };
                clusters[result.Cluster] = counts;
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

        var list = clusters.Values.ToList();
        foreach (var counts in list)
        {
            var total = counts.Passed + counts.Failed + counts.Skipped;
            counts.Executed = counts.Passed + counts.Failed;
            counts.PassRateOfExecuted = counts.Executed == 0
                ? null
                : Math.Round((double)counts.Passed / counts.Executed, 6);
            counts.PassRateOfCluster = total == 0 ? 0 : Math.Round((double)counts.Passed / total, 6);
        }

        return list;
    }

    private static TriageInfo BuildTriageInfo(
        IReadOnlyList<string> failedChecks,
        IReadOnlyList<Difference> differences,
        IReadOnlyList<DiagnosticRecord> expectedDiagnostics,
        IReadOnlyList<DiagnosticRecord> oracleDiagnostics,
        IReadOnlyList<DiagnosticRecord> candidateDiagnostics)
    {
        var failed = new HashSet<string>(failedChecks, StringComparer.Ordinal);
        var oracleBaselineMismatch = failed.Contains("oracle-diagnostics-match-baseline") ||
                                     failed.Contains("oracle-emissions-match-baseline") ||
                                     failed.Contains("oracle-exit-code-consistent");
        var oracleDiagnosticsMismatch = failed.Contains("oracle-diagnostics-match-baseline");
        var oracleCompleted = !failed.Contains("oracle-process-completed");
        var candidateCompleted = !failed.Contains("candidate-process-completed");
        var oracleExitInconsistent = failed.Contains("oracle-exit-code-consistent");
        var candidateExitConsistent = !failed.Contains("candidate-exit-code-consistent");
        var candidateExitInconsistent = failed.Contains("candidate-exit-code-consistent");
        var candidateBaselineValid =
            !failed.Contains("candidate-diagnostics-match-baseline") &&
            !failed.Contains("candidate-emissions-match-baseline") &&
            candidateExitConsistent;
        var oracleExitDiscrepancy =
            oracleCompleted &&
            candidateCompleted &&
            oracleExitInconsistent &&
            candidateBaselineValid;
        var diagnosticsFailed = failed.Contains("candidate-diagnostics-match-oracle");
        var emissionsOracleFailed = failed.Contains("candidate-emissions-match-oracle");
        var exitCodeFailed = failed.Contains("candidate-exit-code-matches-oracle");
        var outputFailed = failed.Contains("candidate-output-matches-oracle");
        var oracleExpectedDiff = DiffDiagnosticSets(expectedDiagnostics, oracleDiagnostics);
        var candidateDiff = DiffDiagnosticSets(oracleDiagnostics, candidateDiagnostics);
        var emitSummary = differences
            .FirstOrDefault(static difference => difference.Check == "candidate-emissions-match-oracle")?.Summary ??
            differences.FirstOrDefault(static difference => difference.Check == "candidate-emissions-match-baseline")?.Summary;

        // When the oracle itself did not complete, candidate comparison results are
        // unavailable rather than candidate mismatches. Otherwise prioritize candidate gaps,
        // while treating an oracle exit-code violation as an oracle discrepancy when the
        // candidate still satisfies the baseline exit-status convention.
        string cluster;
        if (!oracleCompleted)
        {
            cluster = "oracle-timeout-or-start-failure";
        }
        else if (!candidateCompleted)
        {
            cluster = "candidate-timeout-or-start-failure";
        }
        else if (oracleExitDiscrepancy)
        {
            cluster = "oracle-baseline-discrepancy";
        }
        else if (outputFailed)
        {
            cluster = "candidate-output-mismatch";
        }
        else if (diagnosticsFailed && emissionsOracleFailed)
        {
            cluster = "candidate-diagnostics-and-emit";
        }
        else if (diagnosticsFailed)
        {
            cluster = (candidateDiff.MissingCount > 0, candidateDiff.UnexpectedCount > 0) switch
            {
                (true, false) => "diagnostics/missing-oracle-diagnostics",
                (false, true) => "diagnostics/extra-candidate-diagnostics",
                (true, true) => "diagnostics/mixed-diagnostics",
                _ => "diagnostics/other-mismatch",
            };
        }
        else if (emissionsOracleFailed)
        {
            cluster = "candidate-emit-mismatch";
        }
        else if (candidateExitInconsistent || (exitCodeFailed && !(oracleExitInconsistent && candidateExitConsistent)))
        {
            cluster = "candidate-exit-code-only";
        }
        else if (failed.Contains("expected-diagnostics-baseline-valid"))
        {
            cluster = "baseline-parse-error";
        }
        else if (oracleBaselineMismatch)
        {
            cluster = "oracle-baseline-discrepancy";
        }
        else
        {
            cluster = "candidate-other";
        }

        List<DiagnosticCodeCount> missingCodes;
        List<DiagnosticCodeCount> unexpectedCodes;
        int missingCount;
        int unexpectedCount;
        int matchedCount;
        if (!diagnosticsFailed && oracleBaselineMismatch && oracleDiagnosticsMismatch)
        {
            missingCodes = oracleExpectedDiff.MissingCodes;
            unexpectedCodes = oracleExpectedDiff.UnexpectedCodes;
            missingCount = oracleExpectedDiff.MissingCount;
            unexpectedCount = oracleExpectedDiff.UnexpectedCount;
            matchedCount = oracleExpectedDiff.MatchedCount;
        }
        else
        {
            missingCodes = candidateDiff.MissingCodes;
            unexpectedCodes = candidateDiff.UnexpectedCodes;
            missingCount = candidateDiff.MissingCount;
            unexpectedCount = candidateDiff.UnexpectedCount;
            matchedCount = candidateDiff.MatchedCount;
        }

        string? primaryCode;
        string? primaryDirection;
        if (cluster == "oracle-timeout-or-start-failure")
        {
            (primaryCode, primaryDirection) = ("oracle-timeout-or-start", null);
        }
        else if (cluster == "oracle-baseline-discrepancy")
        {
            (primaryCode, primaryDirection) = missingCodes.Count > 0
                ? (missingCodes[0].Code, "missing")
                : unexpectedCodes.Count > 0
                    ? (unexpectedCodes[0].Code, "unexpected")
                    : ("oracle-emit-or-exit", null);
        }
        else if (!candidateCompleted)
        {
            (primaryCode, primaryDirection) = ("timeout-or-start", null);
        }
        else if (cluster == "candidate-output-mismatch")
        {
            (primaryCode, primaryDirection) = ("non-diagnostic-output", null);
        }
        else if (cluster == "candidate-emit-mismatch" || cluster == "candidate-diagnostics-and-emit" && missingCodes.Count == 0 && unexpectedCodes.Count == 0)
        {
            (primaryCode, primaryDirection) = ("emit", null);
        }
        else if (cluster == "candidate-exit-code-only")
        {
            (primaryCode, primaryDirection) = ("exit-code", null);
        }
        else if (missingCodes.Count > 0)
        {
            (primaryCode, primaryDirection) = (missingCodes[0].Code, "missing");
        }
        else if (unexpectedCodes.Count > 0)
        {
            (primaryCode, primaryDirection) = (unexpectedCodes[0].Code, "unexpected");
        }
        else
        {
            (primaryCode, primaryDirection) = (failedChecks.Order(StringComparer.Ordinal).FirstOrDefault(), null);
        }

        return new TriageInfo
        {
            Cluster = cluster,
            PrimaryCode = primaryCode,
            PrimaryCodeDirection = primaryDirection,
            MissingDiagnosticCount = missingCount,
            UnexpectedDiagnosticCount = unexpectedCount,
            MatchedDiagnosticCount = matchedCount,
            MissingDiagnosticCodes = missingCodes,
            UnexpectedDiagnosticCodes = unexpectedCodes,
            EmitSummary = emitSummary,
        };
    }

    private static DiagnosticSetDiff DiffDiagnosticSets(
        IReadOnlyList<DiagnosticRecord> expected,
        IReadOnlyList<DiagnosticRecord> actual)
    {
        var expectedCounts = new Dictionary<DiagnosticRecord, int>();
        foreach (var diagnostic in expected)
        {
            expectedCounts[diagnostic] = expectedCounts.GetValueOrDefault(diagnostic) + 1;
        }

        var actualCounts = new Dictionary<DiagnosticRecord, int>();
        foreach (var diagnostic in actual)
        {
            actualCounts[diagnostic] = actualCounts.GetValueOrDefault(diagnostic) + 1;
        }

        var missing = new Dictionary<int, int>();
        var unexpected = new Dictionary<int, int>();
        var matched = 0;
        foreach (var pair in expectedCounts)
        {
            var common = Math.Min(pair.Value, actualCounts.GetValueOrDefault(pair.Key));
            matched += common;
            var missingCount = pair.Value - common;
            if (missingCount > 0)
            {
                missing[pair.Key.Code] = missing.GetValueOrDefault(pair.Key.Code) + missingCount;
            }
        }

        foreach (var pair in actualCounts)
        {
            var common = Math.Min(pair.Value, expectedCounts.GetValueOrDefault(pair.Key));
            var unexpectedCount = pair.Value - common;
            if (unexpectedCount > 0)
            {
                unexpected[pair.Key.Code] = unexpected.GetValueOrDefault(pair.Key.Code) + unexpectedCount;
            }
        }

        return new DiagnosticSetDiff(
            missing.Values.Sum(),
            unexpected.Values.Sum(),
            matched,
            FormatCodeCounts(missing),
            FormatCodeCounts(unexpected));
    }

    private static List<DiagnosticCodeCount> FormatCodeCounts(Dictionary<int, int> counts) =>
        counts
            .OrderByDescending(static pair => pair.Value)
            .ThenBy(static pair => pair.Key)
            .Select(static pair => new DiagnosticCodeCount
            {
                Code = $"TS{pair.Key.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
                Count = pair.Value,
            })
            .ToList();

    private static List<TriageGroup> BuildTriageGroups(IReadOnlyList<CaseResult> results)
    {
        var groups = results
            .Where(static result => result.Status == "fail" && result.Triage is not null)
            .GroupBy(static result => (
                result.Triage!.Cluster,
                result.Triage.PrimaryCode,
                result.Triage.PrimaryCodeDirection))
            .Select(group => new TriageGroup
            {
                Cluster = group.Key.Cluster,
                PrimaryCode = group.Key.PrimaryCode,
                PrimaryCodeDirection = group.Key.PrimaryCodeDirection,
                Count = group.Count(),
                CaseIds = group.Select(static result => result.Id).Order(StringComparer.Ordinal).ToList(),
                FailedChecks = group
                    .SelectMany(static result => result.Reasons)
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .ToList(),
            })
            .OrderByDescending(static group => group.Count)
            .ThenBy(static group => group.Cluster, StringComparer.Ordinal)
            .ThenBy(static group => group.PrimaryCode, StringComparer.Ordinal)
            .ThenBy(static group => group.PrimaryCodeDirection, StringComparer.Ordinal)
            .ToList();
        return groups;
    }

    private static List<OracleDiscrepancyInfo> BuildOracleDiscrepancies(IReadOnlyList<CaseResult> results)
    {
        var discrepancies = new List<OracleDiscrepancyInfo>();
        foreach (var result in results.OrderBy(static item => item.Id, StringComparer.Ordinal))
        {
            var oracleChecks = result.Checks
                .Where(static check => !check.Passed && check.Name.StartsWith("oracle-", StringComparison.Ordinal))
                .Select(static check => check.Name)
                .Order(StringComparer.Ordinal)
                .ToList();
            if (oracleChecks.Count == 0)
            {
                continue;
            }

            var expectedDiagnostics = result.Expected?.Diagnostics ?? [];
            var oracleDiagnostics = result.Oracle?.Diagnostics ?? [];
            var diff = DiffDiagnosticSets(expectedDiagnostics, oracleDiagnostics);
            var diagnosticsDifference = result.Differences
                .FirstOrDefault(static difference => difference.Check == "oracle-diagnostics-match-baseline");
            var emitSummary = result.Differences
                .FirstOrDefault(static difference => difference.Check == "oracle-emissions-match-baseline")?.Summary;
            discrepancies.Add(new OracleDiscrepancyInfo
            {
                Id = result.Id,
                FailedChecks = oracleChecks,
                ExpectedDiagnosticCount = expectedDiagnostics.Count,
                OracleDiagnosticCount = oracleDiagnostics.Count,
                MissingOracleDiagnosticCodes = diff.MissingCodes,
                UnexpectedOracleDiagnosticCodes = diff.UnexpectedCodes,
                DiagnosticsExpected = diagnosticsDifference?.Expected,
                DiagnosticsActual = diagnosticsDifference?.Actual,
                EmitSummary = emitSummary,
            });
        }

        return discrepancies;
    }

    private ComparisonReport BuildComparison(IReadOnlyList<CaseResult> results, string generatedAt)
    {
        var loadedBaseline = _comparisonBaseline!;
        var baseline = loadedBaseline.Document;
        var baselineById = baseline.Cases.ToDictionary(static item => item.Id, StringComparer.Ordinal);
        var currentById = results.ToDictionary(static item => item.Id, StringComparer.Ordinal);
        var commonResults = results.Where(result => baselineById.ContainsKey(result.Id)).ToList();
        var newResults = results.Where(result => !baselineById.ContainsKey(result.Id)).ToList();
        var filtered = _options.Filter is not null;

        var newlyFixed = new List<ComparisonChange>();
        var newlyPassingAfterSkip = new List<ComparisonChange>();
        var newlyExecuted = new List<ComparisonChange>();
        var regressions = new List<ComparisonChange>();
        var newlySkipped = new List<ComparisonChange>();
        var stillFailing = new List<string>();
        foreach (var current in commonResults)
        {
            var previous = baselineById[current.Id];
            if (previous.Status != "pass" && current.Status == "pass")
            {
                var change = ToComparisonChange(previous, current);
                if (previous.Status == "skip")
                {
                    newlyPassingAfterSkip.Add(change);
                }
                else
                {
                    newlyFixed.Add(change);
                }
            }

            if (previous.Status == "skip" && current.Status is "pass" or "fail")
            {
                newlyExecuted.Add(ToComparisonChange(previous, current));
            }

            if (previous.Status == "pass" && current.Status != "pass")
            {
                regressions.Add(ToComparisonChange(previous, current));
            }

            if (previous.Status != "skip" && current.Status == "skip")
            {
                newlySkipped.Add(ToComparisonChange(previous, current));
            }

            if (previous.Status == "fail" && current.Status == "fail")
            {
                stillFailing.Add(current.Id);
            }
        }

        newlyFixed.Sort(static (left, right) => string.Compare(left.Id, right.Id, StringComparison.Ordinal));
        newlyPassingAfterSkip.Sort(static (left, right) => string.Compare(left.Id, right.Id, StringComparison.Ordinal));
        newlyExecuted.Sort(static (left, right) => string.Compare(left.Id, right.Id, StringComparison.Ordinal));
        regressions.Sort(static (left, right) => string.Compare(left.Id, right.Id, StringComparison.Ordinal));
        newlySkipped.Sort(static (left, right) => string.Compare(left.Id, right.Id, StringComparison.Ordinal));
        stillFailing.Sort(StringComparer.Ordinal);

        var baselineCohort = BuildComparisonCohort(baseline.Cases.Select(static item => item.Status));
        var currentCohort = BuildComparisonCohort(results.Select(static item => item.Status));
        var matchedBaselineIds = commonResults.Select(static item => item.Id).ToHashSet(StringComparer.Ordinal);
        var matchedBaselineCohort = BuildComparisonCohort(
            baseline.Cases.Where(item => matchedBaselineIds.Contains(item.Id)).Select(static item => item.Status));
        var baselineCohortInCurrent = BuildComparisonCohort(commonResults.Select(static item => item.Status));
        var newCohortInCurrent = BuildComparisonCohort(newResults.Select(static item => item.Status));
        var removedIds = baseline.Cases
            .Where(item => !currentById.ContainsKey(item.Id))
            .Select(static item => item.Id)
            .Order(StringComparer.Ordinal)
            .ToList();
        return new ComparisonReport
        {
            GeneratedAtUtc = generatedAt,
            BaselineName = baseline.Name,
            BaselinePath = PathUtil.ToSlash(loadedBaseline.FullPath),
            BaselineSha256 = loadedBaseline.Sha256,
            Filtered = filtered,
            Baseline = baselineCohort,
            Current = currentCohort,
            MatchedBaseline = matchedBaselineCohort,
            BaselineCohortInCurrent = baselineCohortInCurrent,
            NewCohortInCurrent = newCohortInCurrent,
            AddedConfigurationCount = newResults.Count,
            RemovedConfigurationCount = filtered ? null : removedIds.Count,
            RemovedConfigurationIds = filtered ? [] : removedIds,
            NewlyFixed = newlyFixed,
            NewlyPassingAfterSkip = newlyPassingAfterSkip,
            NewlyExecuted = newlyExecuted,
            Regressions = regressions,
            NewlySkipped = newlySkipped,
            StillFailing = stillFailing,
        };
    }

    private static ComparisonChange ToComparisonChange(BaselineCaseRecord previous, CaseResult current) => new()
    {
        Id = current.Id,
        ManifestId = current.ManifestId,
        ManifestCluster = current.Cluster,
        BaselineStatus = previous.Status,
        BaselineSkipCode = previous.SkipCode,
        CurrentStatus = current.Status,
        CurrentSkipCode = current.Skip?.Code,
        CurrentFailedChecks = current.Reasons.ToList(),
        BaselineFailedChecks = (previous.FailedChecks ?? []).ToList(),
        TriageCluster = current.Triage?.Cluster,
    };

    private static ComparisonCohort BuildComparisonCohort(IEnumerable<string> statuses)
    {
        var passed = 0;
        var failed = 0;
        var skipped = 0;
        foreach (var status in statuses)
        {
            switch (status)
            {
                case "pass":
                    passed++;
                    break;
                case "fail":
                    failed++;
                    break;
                default:
                    skipped++;
                    break;
            }
        }

        var executed = passed + failed;
        var configurations = executed + skipped;
        return new ComparisonCohort
        {
            Configurations = configurations,
            Executed = executed,
            Passed = passed,
            Failed = failed,
            Skipped = skipped,
            PassRateOfExecuted = executed == 0 ? null : Math.Round((double)passed / executed, 6),
            PassRateOfSelectedConfigurations = configurations == 0 ? 0 : Math.Round((double)passed / configurations, 6),
        };
    }

    private static List<ComparisonClusterCounts> BuildChangeClusters(
        IEnumerable<ComparisonChange> changes,
        Func<ComparisonChange, string?> clusterSelector) =>
        changes
            .GroupBy(change => clusterSelector(change) ?? "unclassified", StringComparer.Ordinal)
            .Select(group => new ComparisonClusterCounts
            {
                Cluster = group.Key,
                Count = group.Count(),
                CaseIds = group.Select(static change => change.Id).Order(StringComparer.Ordinal).ToList(),
            })
            .OrderByDescending(static group => group.Count)
            .ThenBy(static group => group.Cluster, StringComparer.Ordinal)
            .ToList();

    private static double? DeltaPoints(double? current, double? baseline) =>
        current is null || baseline is null
            ? null
            : Math.Round((current.Value - baseline.Value) * 100, 2);

    private sealed record DiagnosticSetDiff(
        int MissingCount,
        int UnexpectedCount,
        int MatchedCount,
        List<DiagnosticCodeCount> MissingCodes,
        List<DiagnosticCodeCount> UnexpectedCodes);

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
                using var job = ProcessTreeJob.TryAttach(process);
                try
                {
                    var outputTask = process.StandardOutput.ReadToEndAsync();
                    var errorTask = process.StandardError.ReadToEndAsync();
                    if (process.WaitForExit(5000))
                    {
                        var output = outputTask.GetAwaiter().GetResult();
                        _ = errorTask.GetAwaiter().GetResult();
                        version = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
                    }
                    else
                    {
                        process.Kill(entireProcessTree: true);
                        try
                        {
                            Task.WhenAll(outputTask, errorTask).Wait(TimeSpan.FromSeconds(1));
                        }
                        catch (AggregateException)
                        {
                        }
                    }
                }
                finally
                {
                    ProcessTreeJob.KillIfRunning(process);
                }
            }
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            version = null;
        }

        var payload = BuildToolPayload(fullPath);
        return new ToolInfo
        {
            Path = PathUtil.ToSlash(fullPath),
            SizeBytes = new FileInfo(fullPath).Length,
            Sha256 = PathUtil.FileSha256(fullPath),
            Version = version,
            PayloadDigest = payload.Digest,
            Payload = payload.Entries,
        };
    }

    private static (List<ToolPayloadEntry> Entries, string Digest) BuildToolPayload(string executablePath)
    {
        var directory = Path.GetDirectoryName(executablePath)!;
        var fileName = Path.GetFileName(executablePath);
        var isManagedTscs = fileName.Equals("tscs.exe", StringComparison.OrdinalIgnoreCase) ||
                            fileName.Equals("tscs.dll", StringComparison.OrdinalIgnoreCase);
        var candidates = isManagedTscs
            ? new[]
            {
                "tscs.exe",
                "tscs.dll",
                "TypeScriptCS.Core.dll",
                "tscs.deps.json",
                "tscs.runtimeconfig.json",
            }
            : new[] { fileName };
        var entries = candidates
            .Select(name => (Name: name, FullPath: Path.Combine(directory, name)))
            .Where(static candidate => File.Exists(candidate.FullPath))
            .OrderBy(static candidate => candidate.Name, StringComparer.Ordinal)
            .Select(static candidate => new ToolPayloadEntry
            {
                Name = candidate.Name,
                SizeBytes = new FileInfo(candidate.FullPath).Length,
                Sha256 = PathUtil.FileSha256(candidate.FullPath),
            })
            .ToList();
        var builder = new StringBuilder();
        foreach (var entry in entries)
        {
            builder.Append(entry.Name)
                .Append('\0')
                .Append(entry.SizeBytes.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Append('\0')
                .Append(entry.Sha256)
                .Append('\n');
        }

        return (entries, PathUtil.Sha256Hex(builder.ToString()));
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
