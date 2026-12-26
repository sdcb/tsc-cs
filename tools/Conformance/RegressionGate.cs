using System.Text.Json;

namespace TypeScriptCS.Conformance;

internal sealed class NormalizedCaseOutcome
{
    public required string Id { get; init; }
    public string? ManifestId { get; init; }
    public required string Status { get; init; }
    public string? SkipCode { get; init; }
    public required string CandidateStatus { get; init; }
    public required List<string> CandidateFailedChecks { get; init; }
    public required List<string> OracleDiscrepancyChecks { get; init; }
    public required List<string> RunnerFailedChecks { get; init; }
    public required List<string> FailedChecks { get; init; }
}

internal static class OutcomeNormalizer
{
    private const string CandidateEmissionsBaselineCheck = "candidate-emissions-match-baseline";
    private const string CandidateEmissionsOracleCheck = "candidate-emissions-match-oracle";
    private const string OracleEmissionsBaselineCheck = "oracle-emissions-match-baseline";
    private static readonly string[] CrossProcessOracleComparisonChecks =
    [
        "candidate-diagnostics-match-oracle",
        "candidate-exit-code-matches-oracle",
        "candidate-emissions-match-oracle",
        "candidate-output-matches-oracle",
    ];

    internal static NormalizedCaseOutcome Normalize(
        string id,
        string? manifestId,
        string status,
        string? skipCode,
        IEnumerable<string> failedChecks)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new InvalidOperationException("Case id must not be empty.");
        }

        var normalizedStatus = status.Trim().ToLowerInvariant();
        if (normalizedStatus is not ("pass" or "fail" or "skip"))
        {
            throw new InvalidOperationException($"Case '{id}' has invalid status '{status}'.");
        }

        var failed = failedChecks
            .Where(static check => !string.IsNullOrWhiteSpace(check))
            .Select(static check => check.Trim())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        var normalizedManifestId = string.IsNullOrWhiteSpace(manifestId) ? null : manifestId.Trim();

        if (normalizedStatus == "skip")
        {
            if (failed.Count > 0)
            {
                throw new InvalidOperationException($"Skipped case '{id}' must not list failed checks.");
            }

            return new NormalizedCaseOutcome
            {
                Id = id,
                ManifestId = normalizedManifestId,
                Status = "skip",
                SkipCode = string.IsNullOrWhiteSpace(skipCode) ? null : skipCode.Trim(),
                CandidateStatus = "skip",
                CandidateFailedChecks = [],
                OracleDiscrepancyChecks = [],
                RunnerFailedChecks = [],
                FailedChecks = [],
            };
        }

        if (!string.IsNullOrWhiteSpace(skipCode))
        {
            throw new InvalidOperationException($"Executed case '{id}' with status '{normalizedStatus}' must not have a skip code.");
        }

        if (normalizedStatus == "pass" && failed.Count > 0)
        {
            throw new InvalidOperationException($"Passing case '{id}' must not list failed checks.");
        }

        if (normalizedStatus == "fail" && failed.Count == 0)
        {
            throw new InvalidOperationException($"Failing case '{id}' must list at least one failed check.");
        }

        var failedSet = failed.ToHashSet(StringComparer.Ordinal);
        var candidateFailures = new List<string>();
        var oracleDiscrepancies = new List<string>();
        var runnerFailures = new List<string>();
        foreach (var check in failed)
        {
            if (check.StartsWith("oracle-", StringComparison.Ordinal))
            {
                oracleDiscrepancies.Add(check);
            }
            else if (check.StartsWith("candidate-", StringComparison.Ordinal))
            {
                candidateFailures.Add(check);
            }
            else
            {
                // Unknown checks and runner-owned checks fail closed as integrity failures.
                runnerFailures.Add(check);
            }
        }

        // Oracle non-completion makes cross-process comparisons unavailable. Keep those
        // failures out of candidate regressions when the candidate itself completed; fail
        // closed as runner-integrity failures instead.
        if (failedSet.Contains("oracle-process-completed") &&
            !failedSet.Contains("candidate-process-completed"))
        {
            foreach (var check in CrossProcessOracleComparisonChecks)
            {
                if (candidateFailures.Remove(check))
                {
                    runnerFailures.Add(check);
                }
            }
        }

        // An oracle exit code that violates the baseline contract makes every cross-process
        // comparison unavailable or suspect. When the candidate still satisfies the baseline,
        // charge those comparisons to the oracle instead of reporting candidate regressions.
        if (failedSet.Contains("oracle-exit-code-consistent") &&
            !failedSet.Contains("candidate-exit-code-consistent"))
        {
            foreach (var check in CrossProcessOracleComparisonChecks)
            {
                if (candidateFailures.Remove(check))
                {
                    oracleDiscrepancies.Add(check);
                }
            }
        }

        // When the candidate emits exactly what the oracle emits, but the oracle differs from
        // the official emit baseline, candidate-emissions-match-baseline is a shared baseline
        // discrepancy rather than a candidate regression.
        if (failedSet.Contains(CandidateEmissionsBaselineCheck) &&
            failedSet.Contains(OracleEmissionsBaselineCheck) &&
            !failedSet.Contains(CandidateEmissionsOracleCheck))
        {
            candidateFailures.Remove(CandidateEmissionsBaselineCheck);
            oracleDiscrepancies.Add(CandidateEmissionsBaselineCheck);
        }

        candidateFailures.Sort(StringComparer.Ordinal);
        oracleDiscrepancies.Sort(StringComparer.Ordinal);
        runnerFailures.Sort(StringComparer.Ordinal);
        return new NormalizedCaseOutcome
        {
            Id = id,
            ManifestId = normalizedManifestId,
            Status = normalizedStatus,
            SkipCode = null,
            CandidateStatus = candidateFailures.Count == 0 ? "pass" : "fail",
            CandidateFailedChecks = candidateFailures,
            OracleDiscrepancyChecks = oracleDiscrepancies,
            RunnerFailedChecks = runnerFailures,
            FailedChecks = failed,
        };
    }
}

internal sealed class LoadedConformanceBaseline
{
    public required string FullPath { get; init; }
    public required string Sha256 { get; init; }
    public required ConformanceBaseline Document { get; init; }
    public required int SchemaVersion { get; init; }
    public required IReadOnlyDictionary<string, NormalizedCaseOutcome> Outcomes { get; init; }
}

internal static class BaselineLoader
{
    internal static LoadedConformanceBaseline Load(string baselinePath)
    {
        var fullPath = Path.GetFullPath(baselinePath);
        if (!File.Exists(fullPath))
        {
            throw new InvalidOperationException($"Conformance baseline not found: {fullPath}");
        }

        ConformanceBaseline? baseline;
        try
        {
            baseline = JsonSerializer.Deserialize<ConformanceBaseline>(
                File.ReadAllText(fullPath),
                JsonIo.CaseInsensitiveRead);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"Failed to parse conformance baseline {fullPath}: {exception.Message}", exception);
        }

        if (baseline is null)
        {
            throw new InvalidOperationException($"Conformance baseline is empty: {fullPath}");
        }

        var outcomes = ValidateAndNormalize(baseline, fullPath);
        return new LoadedConformanceBaseline
        {
            FullPath = fullPath,
            Sha256 = PathUtil.FileSha256(fullPath),
            Document = baseline,
            SchemaVersion = baseline.SchemaVersion,
            Outcomes = outcomes,
        };
    }

    internal static Dictionary<string, NormalizedCaseOutcome> ValidateAndNormalize(
        ConformanceBaseline baseline,
        string label)
    {
        if (baseline.SchemaVersion is not (1 or 2))
        {
            throw new InvalidOperationException(
                $"Conformance baseline {label} has unsupported schemaVersion {baseline.SchemaVersion}; expected 1 or 2.");
        }

        if (!string.IsNullOrWhiteSpace(baseline.Kind) &&
            !string.Equals(baseline.Kind, "typescriptcs-conformance-baseline", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Conformance baseline {label} has invalid kind '{baseline.Kind}'.");
        }

        if (baseline.Cases is null || baseline.Cases.Count == 0)
        {
            throw new InvalidOperationException($"Conformance baseline {label} contains no cases.");
        }

        var outcomes = new Dictionary<string, NormalizedCaseOutcome>(StringComparer.Ordinal);
        foreach (var record in baseline.Cases)
        {
            if (string.IsNullOrWhiteSpace(record.Id))
            {
                throw new InvalidOperationException($"Conformance baseline {label} contains a case with an empty id.");
            }

            if (outcomes.ContainsKey(record.Id))
            {
                throw new InvalidOperationException(
                    $"Conformance baseline {label} contains duplicate configuration ids: {record.Id}");
            }

            var normalized = OutcomeNormalizer.Normalize(
                record.Id,
                record.ManifestId,
                record.Status,
                record.SkipCode,
                record.FailedChecks ?? []);

            var hasNormalizedFields = record.CandidateStatus is not null ||
                                      record.CandidateFailedChecks is not null ||
                                      record.OracleDiscrepancyChecks is not null ||
                                      record.RunnerFailedChecks is not null;
            if (baseline.SchemaVersion == 2 || hasNormalizedFields)
            {
                if (string.IsNullOrWhiteSpace(record.ManifestId))
                {
                    throw new InvalidOperationException(
                        $"Baseline {label} case '{record.Id}' is missing manifestId required for normalized outcomes.");
                }

                if (record.CandidateStatus is null)
                {
                    throw new InvalidOperationException(
                        $"Baseline {label} case '{record.Id}' is missing candidateStatus.");
                }

                if (record.CandidateFailedChecks is null ||
                    record.OracleDiscrepancyChecks is null ||
                    record.RunnerFailedChecks is null)
                {
                    throw new InvalidOperationException(
                        $"Baseline {label} case '{record.Id}' is missing normalized failed-check lists.");
                }

                if (!string.Equals(record.CandidateStatus.Trim(), normalized.CandidateStatus, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"Baseline {label} case '{record.Id}' candidateStatus '{record.CandidateStatus}' " +
                        $"does not match its normalized failed checks ('{normalized.CandidateStatus}').");
                }

                ValidateCheckList(label, record.Id, "candidateFailedChecks", record.CandidateFailedChecks, normalized.CandidateFailedChecks);
                ValidateCheckList(label, record.Id, "oracleDiscrepancyChecks", record.OracleDiscrepancyChecks, normalized.OracleDiscrepancyChecks);
                ValidateCheckList(label, record.Id, "runnerFailedChecks", record.RunnerFailedChecks, normalized.RunnerFailedChecks);
            }

            if (baseline.SchemaVersion == 2 && normalized.Status == "skip" && string.IsNullOrWhiteSpace(normalized.SkipCode))
            {
                throw new InvalidOperationException(
                    $"Baseline {label} skipped case '{record.Id}' is missing skipCode.");
            }

            outcomes.Add(record.Id, normalized);
        }

        return outcomes;
    }

    private static void ValidateCheckList(
        string label,
        string id,
        string field,
        IEnumerable<string> actual,
        IReadOnlyCollection<string> expected)
    {
        var normalizedActual = actual
            .Where(static check => !string.IsNullOrWhiteSpace(check))
            .Select(static check => check.Trim())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        if (!normalizedActual.SequenceEqual(expected, StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                $"Baseline {label} case '{id}' {field} does not match its failedChecks-derived normalization.");
        }
    }
}

internal static class BaselineBuilder
{
    internal static ConformanceBaseline BuildFromResults(
        ResultsReport results,
        string manifestName,
        string name,
        string? manifestSha256,
        string? sourceReport)
    {
        if (!string.IsNullOrWhiteSpace(results.Filter))
        {
            throw new InvalidOperationException(
                "Refusing to build a pinned baseline from a filtered results report.");
        }

        if (results.Cases is null || results.Cases.Count == 0)
        {
            throw new InvalidOperationException("Results report contains no cases.");
        }

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var records = new List<BaselineCaseRecord>(results.Cases.Count);
        foreach (var result in results.Cases.OrderBy(static item => item.Id, StringComparer.Ordinal))
        {
            if (!seenIds.Add(result.Id))
            {
                throw new InvalidOperationException($"Results report contains duplicate case id '{result.Id}'.");
            }

            var failedChecks = result.Checks
                .Where(static check => !check.Passed)
                .Select(static check => check.Name);
            var normalized = OutcomeNormalizer.Normalize(
                result.Id,
                result.ManifestId,
                result.Status,
                result.Skip?.Code,
                failedChecks);
            records.Add(ToRecord(normalized));
        }

        return new ConformanceBaseline
        {
            SchemaVersion = 2,
            Kind = "typescriptcs-conformance-baseline",
            Name = name,
            GeneratedAtUtc = results.GeneratedAtUtc,
            ManifestName = manifestName,
            ManifestSha256 = manifestSha256 ?? results.ManifestSha256,
            SourceReport = sourceReport,
            Cases = records,
        };
    }

    internal static BaselineCaseRecord ToRecord(NormalizedCaseOutcome outcome) => new()
    {
        Id = outcome.Id,
        ManifestId = outcome.ManifestId,
        Status = outcome.Status,
        SkipCode = outcome.SkipCode,
        FailedChecks = outcome.FailedChecks.ToList(),
        CandidateStatus = outcome.CandidateStatus,
        CandidateFailedChecks = outcome.CandidateFailedChecks.ToList(),
        OracleDiscrepancyChecks = outcome.OracleDiscrepancyChecks.ToList(),
        RunnerFailedChecks = outcome.RunnerFailedChecks.ToList(),
    };
}

internal sealed record GateCurrentCase(
    NormalizedCaseOutcome Outcome,
    string? ManifestCluster,
    string? TriageCluster);

internal static class RegressionGateEvaluator
{
    internal static RegressionGateReport Evaluate(
        LoadedConformanceBaseline baseline,
        IReadOnlyList<GateCurrentCase> currentCases,
        bool filtered,
        string? filterPattern,
        IReadOnlySet<string> selectedManifestIds,
        string manifestName,
        string manifestSha256,
        string generatedAtUtc)
    {
        var currentById = new Dictionary<string, GateCurrentCase>(StringComparer.Ordinal);
        foreach (var currentCase in currentCases)
        {
            if (!currentById.TryAdd(currentCase.Outcome.Id, currentCase))
            {
                throw new InvalidOperationException($"Current results contain duplicate case id '{currentCase.Outcome.Id}'.");
            }
        }

        var baselineById = baseline.Outcomes;
        var currentIds = currentById.Keys.ToHashSet(StringComparer.Ordinal);
        var baselineInScopeIds = new List<string>();
        var baselineOutOfScopeIds = new List<string>();
        foreach (var baselineCase in baselineById.Values.OrderBy(static item => item.Id, StringComparer.Ordinal))
        {
            if (!filtered || IsBaselineCaseInFilterScope(baselineCase, selectedManifestIds, currentIds))
            {
                baselineInScopeIds.Add(baselineCase.Id);
            }
            else
            {
                baselineOutOfScopeIds.Add(baselineCase.Id);
            }
        }

        var candidateRegressions = new List<GateViolation>();
        var newSkips = new List<GateViolation>();
        var missingExpectedCases = new List<GateViolation>();
        var runnerIntegrityFailures = new List<GateViolation>();
        var fixedCases = new List<GateFixedCase>();
        var partialImprovements = new List<GatePartialImprovement>();
        var newlyExecuted = new List<GateNewlyExecutedCase>();
        var skipReasonChanges = new List<GateSkipChange>();

        var oracleNewlyObserved = new List<GateOracleDiscrepancyChange>();
        var oracleResolved = new List<GateOracleDiscrepancyChange>();
        var oracleChanged = new List<GateOracleDiscrepancyChange>();
        var oracleUnchangedIds = new List<string>();
        var comparedCount = 0;
        var unchangedCount = 0;

        foreach (var baselineId in baselineInScopeIds)
        {
            var baselineCase = baselineById[baselineId];
            if (!currentById.TryGetValue(baselineId, out var currentCase))
            {
                missingExpectedCases.Add(CreateViolation(
                    "missing-expected-case",
                    baselineCase,
                    currentCase: null,
                    newFailedChecks: [],
                    fixedFailedChecks: []));
                continue;
            }

            comparedCount++;
            var currentOutcome = currentCase.Outcome;
            if (currentOutcome.RunnerFailedChecks.Count > 0)
            {
                var newRunnerChecks = currentOutcome.RunnerFailedChecks
                    .Except(baselineCase.RunnerFailedChecks, StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .ToList();
                runnerIntegrityFailures.Add(CreateViolation(
                    "runner-integrity-failure",
                    baselineCase,
                    currentCase,
                    newRunnerChecks.Count > 0 ? newRunnerChecks : currentOutcome.RunnerFailedChecks,
                    fixedFailedChecks: []));
            }

            var baselineSkipped = baselineCase.Status == "skip";
            var currentSkipped = currentOutcome.Status == "skip";
            if (!baselineSkipped && currentSkipped)
            {
                newSkips.Add(CreateViolation(
                    "new-skip",
                    baselineCase,
                    currentCase,
                    newFailedChecks: [],
                    fixedFailedChecks: []));
                continue;
            }

            if (baselineSkipped && currentSkipped)
            {
                if (!string.Equals(baselineCase.SkipCode, currentOutcome.SkipCode, StringComparison.Ordinal))
                {
                    skipReasonChanges.Add(new GateSkipChange
                    {
                        Id = currentOutcome.Id,
                        ManifestId = currentOutcome.ManifestId ?? baselineCase.ManifestId,
                        BaselineSkipCode = baselineCase.SkipCode,
                        CurrentSkipCode = currentOutcome.SkipCode,
                    });
                }
                else
                {
                    unchangedCount++;
                }

                continue;
            }

            if (baselineSkipped && !currentSkipped)
            {
                newlyExecuted.Add(new GateNewlyExecutedCase
                {
                    Id = currentOutcome.Id,
                    ManifestId = currentOutcome.ManifestId ?? baselineCase.ManifestId,
                    ManifestCluster = currentCase.ManifestCluster,
                    BaselineSkipCode = baselineCase.SkipCode,
                    CurrentStatus = currentOutcome.Status,
                    CurrentCandidateStatus = currentOutcome.CandidateStatus,
                    CurrentCandidateFailedChecks = currentOutcome.CandidateFailedChecks.ToList(),
                    OracleDiscrepancyChecks = currentOutcome.OracleDiscrepancyChecks.ToList(),
                });
                if (currentOutcome.OracleDiscrepancyChecks.Count > 0)
                {
                    oracleNewlyObserved.Add(CreateOracleChange(baselineCase, currentOutcome, baselineStatus: "skip"));
                }

                continue;
            }

            var baselineFailed = baselineCase.CandidateFailedChecks.ToHashSet(StringComparer.Ordinal);
            var currentFailed = currentOutcome.CandidateFailedChecks.ToHashSet(StringComparer.Ordinal);
            var newFailed = currentFailed.Except(baselineFailed, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var fixedFailed = baselineFailed.Except(currentFailed, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var candidateRegressed = newFailed.Count > 0 ||
                                     (baselineCase.CandidateStatus == "pass" && currentOutcome.CandidateStatus == "fail");
            if (candidateRegressed)
            {
                candidateRegressions.Add(CreateViolation(
                    "candidate-regression",
                    baselineCase,
                    currentCase,
                    newFailed,
                    fixedFailed));
            }
            else if (baselineCase.CandidateStatus != "pass" && currentOutcome.CandidateStatus == "pass")
            {
                fixedCases.Add(new GateFixedCase
                {
                    Id = currentOutcome.Id,
                    ManifestId = currentOutcome.ManifestId ?? baselineCase.ManifestId,
                    ManifestCluster = currentCase.ManifestCluster,
                    TriageCluster = currentCase.TriageCluster,
                    BaselineStatus = baselineCase.Status,
                    CurrentStatus = currentOutcome.Status,
                    BaselineCandidateStatus = baselineCase.CandidateStatus,
                    CurrentCandidateStatus = currentOutcome.CandidateStatus,
                    FixedCandidateChecks = fixedFailed,
                    RemainingCandidateFailedChecks = currentOutcome.CandidateFailedChecks.ToList(),
                    OracleDiscrepancyChecks = currentOutcome.OracleDiscrepancyChecks.ToList(),
                });
            }
            else if (baselineCase.CandidateStatus == "fail" &&
                     currentOutcome.CandidateStatus == "fail" &&
                     fixedFailed.Count > 0)
            {
                partialImprovements.Add(new GatePartialImprovement
                {
                    Id = currentOutcome.Id,
                    ManifestId = currentOutcome.ManifestId ?? baselineCase.ManifestId,
                    ManifestCluster = currentCase.ManifestCluster,
                    TriageCluster = currentCase.TriageCluster,
                    BaselineCandidateFailedChecks = baselineCase.CandidateFailedChecks.ToList(),
                    CurrentCandidateFailedChecks = currentOutcome.CandidateFailedChecks.ToList(),
                    FixedCandidateChecks = fixedFailed,
                    OracleDiscrepancyChecks = currentOutcome.OracleDiscrepancyChecks.ToList(),
                });
            }
            else
            {
                unchangedCount++;
            }

            CompareOracleDiscrepancies(
                baselineCase,
                currentOutcome,
                oracleNewlyObserved,
                oracleResolved,
                oracleChanged,
                oracleUnchangedIds);
        }

        var addedCases = new List<GateAddedCase>();
        foreach (var currentCase in currentById.Values
                     .Where(item => !baselineById.ContainsKey(item.Outcome.Id))
                     .OrderBy(static item => item.Outcome.Id, StringComparer.Ordinal))
        {
            var outcome = currentCase.Outcome;
            addedCases.Add(new GateAddedCase
            {
                Id = outcome.Id,
                ManifestId = outcome.ManifestId,
                Status = outcome.Status,
                CandidateStatus = outcome.CandidateStatus,
                SkipCode = outcome.SkipCode,
                CandidateFailedChecks = outcome.CandidateFailedChecks.ToList(),
                OracleDiscrepancyChecks = outcome.OracleDiscrepancyChecks.ToList(),
            });
            if (outcome.RunnerFailedChecks.Count > 0)
            {
                runnerIntegrityFailures.Add(new GateViolation
                {
                    Kind = "runner-integrity-failure",
                    Id = outcome.Id,
                    ManifestId = outcome.ManifestId,
                    ManifestCluster = currentCase.ManifestCluster,
                    TriageCluster = currentCase.TriageCluster,
                    BaselineStatus = null,
                    BaselineCandidateStatus = null,
                    CurrentStatus = outcome.Status,
                    CurrentCandidateStatus = outcome.CandidateStatus,
                    BaselineSkipCode = null,
                    CurrentSkipCode = outcome.SkipCode,
                    BaselineCandidateFailedChecks = [],
                    CurrentCandidateFailedChecks = outcome.CandidateFailedChecks.ToList(),
                    NewFailedChecks = outcome.RunnerFailedChecks.ToList(),
                    FixedFailedChecks = [],
                    OracleDiscrepancyChecks = outcome.OracleDiscrepancyChecks.ToList(),
                    RunnerFailedChecks = outcome.RunnerFailedChecks.ToList(),
                });
            }

            if (outcome.Status != "skip" && outcome.OracleDiscrepancyChecks.Count > 0)
            {
                oracleNewlyObserved.Add(new GateOracleDiscrepancyChange
                {
                    Id = outcome.Id,
                    ManifestId = outcome.ManifestId,
                    BaselineStatus = null,
                    CurrentStatus = outcome.Status,
                    BaselineOracleDiscrepancyChecks = [],
                    CurrentOracleDiscrepancyChecks = outcome.OracleDiscrepancyChecks.ToList(),
                    BaselineCandidateFailedChecks = [],
                    CurrentCandidateFailedChecks = outcome.CandidateFailedChecks.ToList(),
                });
            }
        }

        var violationKinds = new List<string>();
        if (candidateRegressions.Count > 0) violationKinds.Add("candidate-regression");
        if (newSkips.Count > 0) violationKinds.Add("new-skip");
        if (missingExpectedCases.Count > 0) violationKinds.Add("missing-expected-case");
        if (runnerIntegrityFailures.Count > 0) violationKinds.Add("runner-integrity-failure");
        var passed = violationKinds.Count == 0;

        var warnings = new List<string>();
        if (filtered && baselineInScopeIds.Count == 0)
        {
            warnings.Add("no-baseline-cases-in-filter-scope");
        }

        if (baseline.SchemaVersion == 1)
        {
            warnings.Add("legacy-schema-1-baseline-normalized-on-load");
        }

        bool? manifestMatchesBaseline = string.IsNullOrWhiteSpace(baseline.Document.ManifestSha256)
            ? null
            : string.Equals(baseline.Document.ManifestSha256, manifestSha256, StringComparison.OrdinalIgnoreCase);
        if (manifestMatchesBaseline == false)
        {
            warnings.Add("manifest-sha256-differs-from-baseline");
        }

        var oracleBaselineIds = baselineInScopeIds
            .Where(id => baselineById[id].OracleDiscrepancyChecks.Count > 0)
            .Order(StringComparer.Ordinal)
            .ToList();
        var oracleCurrentIds = currentById.Values
            .Where(static item => item.Outcome.Status != "skip" && item.Outcome.OracleDiscrepancyChecks.Count > 0)
            .Select(static item => item.Outcome.Id)
            .Order(StringComparer.Ordinal)
            .ToList();

        return new RegressionGateReport
        {
            GeneratedAtUtc = generatedAtUtc,
            BaselineName = baseline.Document.Name,
            BaselinePath = PathUtil.ToSlash(baseline.FullPath),
            BaselineSha256 = baseline.Sha256,
            BaselineSchemaVersion = baseline.SchemaVersion,
            Filtered = filtered,
            Filter = filterPattern,
            ManifestName = manifestName,
            ManifestSha256 = manifestSha256,
            ManifestMatchesBaseline = manifestMatchesBaseline,
            Passed = passed,
            Verdict = passed ? "pass" : "fail",
            ViolationKinds = violationKinds,
            Warnings = warnings,
            BaselineCaseCount = baselineById.Count,
            BaselineCasesInScope = baselineInScopeIds.Count,
            BaselineCasesOutOfScope = baselineOutOfScopeIds.Count,
            BaselineOutOfScopeIds = baselineOutOfScopeIds,
            ComparedCaseCount = comparedCount,
            UnchangedCaseCount = unchangedCount,
            AddedCaseCount = addedCases.Count,
            AddedCases = addedCases,
            CandidateRegressionCount = candidateRegressions.Count,
            CandidateRegressions = candidateRegressions,
            NewSkipCount = newSkips.Count,
            NewSkips = newSkips,
            MissingExpectedCaseCount = missingExpectedCases.Count,
            MissingExpectedCases = missingExpectedCases,
            RunnerIntegrityFailureCount = runnerIntegrityFailures.Count,
            RunnerIntegrityFailures = runnerIntegrityFailures,
            FixedCaseCount = fixedCases.Count,
            FixedCases = fixedCases,
            PartialImprovementCount = partialImprovements.Count,
            PartialImprovements = partialImprovements,
            NewlyExecutedCount = newlyExecuted.Count,
            NewlyExecuted = newlyExecuted,
            SkipReasonChanges = skipReasonChanges,
            OracleDiscrepancies = new GateOracleDiscrepancyReport
            {
                BaselineCount = oracleBaselineIds.Count,
                CurrentCount = oracleCurrentIds.Count,
                BaselineIds = oracleBaselineIds,
                CurrentIds = oracleCurrentIds,
                NewlyObserved = oracleNewlyObserved.OrderBy(static item => item.Id, StringComparer.Ordinal).ToList(),
                Resolved = oracleResolved.OrderBy(static item => item.Id, StringComparer.Ordinal).ToList(),
                Changed = oracleChanged.OrderBy(static item => item.Id, StringComparer.Ordinal).ToList(),
                UnchangedIds = oracleUnchangedIds.Order(StringComparer.Ordinal).ToList(),
            },
        };
    }

    internal static GateSummary ToSummary(RegressionGateReport report, string reportPath) => new()
    {
        Passed = report.Passed,
        Verdict = report.Verdict,
        BaselineName = report.BaselineName,
        BaselinePath = report.BaselinePath,
        BaselineSha256 = report.BaselineSha256,
        BaselineSchemaVersion = report.BaselineSchemaVersion,
        Filtered = report.Filtered,
        BaselineCasesInScope = report.BaselineCasesInScope,
        BaselineCasesOutOfScope = report.BaselineCasesOutOfScope,
        CandidateRegressionCount = report.CandidateRegressionCount,
        NewSkipCount = report.NewSkipCount,
        MissingExpectedCaseCount = report.MissingExpectedCaseCount,
        RunnerIntegrityFailureCount = report.RunnerIntegrityFailureCount,
        FixedCaseCount = report.FixedCaseCount,
        PartialImprovementCount = report.PartialImprovementCount,
        NewlyExecutedCount = report.NewlyExecutedCount,
        AddedCaseCount = report.AddedCaseCount,
        OracleDiscrepancyCount = report.OracleDiscrepancies.CurrentCount,
        OracleDiscrepancyBaselineCount = report.OracleDiscrepancies.BaselineCount,
        OracleDiscrepanciesNewlyObservedCount = report.OracleDiscrepancies.NewlyObserved.Count,
        OracleDiscrepanciesResolvedCount = report.OracleDiscrepancies.Resolved.Count,
        ViolationKinds = report.ViolationKinds.ToList(),
        CandidateRegressionIds = report.CandidateRegressions.Select(static item => item.Id).ToList(),
        NewSkipIds = report.NewSkips.Select(static item => item.Id).ToList(),
        MissingExpectedCaseIds = report.MissingExpectedCases.Select(static item => item.Id).ToList(),
        RunnerIntegrityFailureIds = report.RunnerIntegrityFailures.Select(static item => item.Id).ToList(),
        ReportPath = PathUtil.ToSlash(reportPath),
    };

    private static bool IsBaselineCaseInFilterScope(
        NormalizedCaseOutcome baselineCase,
        IReadOnlySet<string> selectedManifestIds,
        IReadOnlySet<string> currentIds)
    {
        if (currentIds.Contains(baselineCase.Id))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(baselineCase.ManifestId) && selectedManifestIds.Contains(baselineCase.ManifestId))
        {
            return true;
        }

        foreach (var manifestId in selectedManifestIds)
        {
            if (baselineCase.Id == manifestId ||
                baselineCase.Id.StartsWith(manifestId + "(", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static GateViolation CreateViolation(
        string kind,
        NormalizedCaseOutcome baselineCase,
        GateCurrentCase? currentCase,
        IReadOnlyList<string> newFailedChecks,
        IReadOnlyList<string> fixedFailedChecks) => new()
    {
        Kind = kind,
        Id = baselineCase.Id,
        ManifestId = currentCase?.Outcome.ManifestId ?? baselineCase.ManifestId,
        ManifestCluster = currentCase?.ManifestCluster,
        TriageCluster = currentCase?.TriageCluster,
        BaselineStatus = baselineCase.Status,
        BaselineCandidateStatus = baselineCase.CandidateStatus,
        CurrentStatus = currentCase?.Outcome.Status,
        CurrentCandidateStatus = currentCase?.Outcome.CandidateStatus,
        BaselineSkipCode = baselineCase.SkipCode,
        CurrentSkipCode = currentCase?.Outcome.SkipCode,
        BaselineCandidateFailedChecks = baselineCase.CandidateFailedChecks.ToList(),
        CurrentCandidateFailedChecks = currentCase?.Outcome.CandidateFailedChecks.ToList() ?? [],
        NewFailedChecks = newFailedChecks.ToList(),
        FixedFailedChecks = fixedFailedChecks.ToList(),
        OracleDiscrepancyChecks = currentCase?.Outcome.OracleDiscrepancyChecks.ToList() ?? baselineCase.OracleDiscrepancyChecks.ToList(),
        RunnerFailedChecks = currentCase?.Outcome.RunnerFailedChecks.ToList() ?? [],
    };

    private static void CompareOracleDiscrepancies(
        NormalizedCaseOutcome baselineCase,
        NormalizedCaseOutcome currentCase,
        List<GateOracleDiscrepancyChange> newlyObserved,
        List<GateOracleDiscrepancyChange> resolved,
        List<GateOracleDiscrepancyChange> changed,
        List<string> unchangedIds)
    {
        var baselineChecks = baselineCase.OracleDiscrepancyChecks;
        var currentChecks = currentCase.OracleDiscrepancyChecks;
        if (baselineChecks.Count == 0 && currentChecks.Count == 0)
        {
            return;
        }

        if (baselineChecks.Count == 0)
        {
            newlyObserved.Add(CreateOracleChange(baselineCase, currentCase, baselineCase.Status));
        }
        else if (currentChecks.Count == 0)
        {
            resolved.Add(CreateOracleChange(baselineCase, currentCase, baselineCase.Status));
        }
        else if (!baselineChecks.ToHashSet(StringComparer.Ordinal).SetEquals(currentChecks))
        {
            changed.Add(CreateOracleChange(baselineCase, currentCase, baselineCase.Status));
        }
        else
        {
            unchangedIds.Add(baselineCase.Id);
        }
    }

    private static GateOracleDiscrepancyChange CreateOracleChange(
        NormalizedCaseOutcome baselineCase,
        NormalizedCaseOutcome currentCase,
        string? baselineStatus) => new()
    {
        Id = currentCase.Id,
        ManifestId = currentCase.ManifestId ?? baselineCase.ManifestId,
        BaselineStatus = baselineStatus,
        CurrentStatus = currentCase.Status,
        BaselineOracleDiscrepancyChecks = baselineCase.OracleDiscrepancyChecks.ToList(),
        CurrentOracleDiscrepancyChecks = currentCase.OracleDiscrepancyChecks.ToList(),
        BaselineCandidateFailedChecks = baselineCase.CandidateFailedChecks.ToList(),
        CurrentCandidateFailedChecks = currentCase.CandidateFailedChecks.ToList(),
    };
}
