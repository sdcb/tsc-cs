namespace TypeScriptCS.Conformance;

internal sealed class SkipReason
{
    public required string Code { get; init; }
    public required string Detail { get; init; }
}

internal sealed class SourceMaterializationInfo
{
    public required string SourcePath { get; init; }
    public required string RawSha256 { get; init; }
    public required string MaterializedSha256 { get; init; }
    public required int OriginalLineCount { get; init; }
    public required int MaterializedLineCount { get; init; }
    public required int UnitCount { get; init; }
    public string? UnitName { get; init; }
    public required int StrippedDirectiveLineCount { get; init; }
    public List<SourceUnitInfo> Units { get; init; } = [];
}

internal sealed class SourceUnitInfo
{
    public required string Name { get; init; }
    public required string RelativePath { get; init; }
    public required string Sha256 { get; init; }
    public required int LineCount { get; init; }
    public required bool IsDeclaration { get; init; }
}

internal sealed class ConfigurationInfo
{
    public string? Name { get; init; }
    public required IReadOnlyDictionary<string, string> VaryingValues { get; init; }
    public required IReadOnlyDictionary<string, string> EffectiveOptions { get; init; }
    public required IReadOnlyList<string> RunnerDefaults { get; init; }
}

internal sealed class ExpectedArtifactInfo
{
    public required string FileName { get; init; }
    public required string Sha256 { get; init; }
    public required string Text { get; init; }
    public string Kind { get; init; } = "emit";
}

internal sealed class ExpectedInfo
{
    public required bool DiagnosticsBaselinePresent { get; init; }
    public string? DiagnosticsBaselinePath { get; init; }
    public string? DiagnosticsBaselineSha256 { get; init; }
    public required List<DiagnosticRecord> Diagnostics { get; init; }
    public required bool EmitBaselinePresent { get; init; }
    public string? EmitBaselinePath { get; init; }
    public string? EmitBaselineSha256 { get; init; }
    public bool MapBaselinePresent { get; init; }
    public string? MapBaselinePath { get; init; }
    public string? MapBaselineSha256 { get; init; }
    public required List<ExpectedArtifactInfo> Artifacts { get; init; }
}

internal sealed class ArtifactInfo
{
    public required string RelativePath { get; init; }
    public required long SizeBytes { get; init; }
    public required string Sha256 { get; init; }
    public string? Text { get; init; }
}

internal sealed class ProcessInfo
{
    public int? ExitCode { get; init; }
    public required bool TimedOut { get; init; }
    public required double DurationMs { get; init; }
    public string? StartError { get; init; }
    public required string StandardOutput { get; init; }
    public required string StandardError { get; init; }
    public required string StandardOutputSha256 { get; init; }
    public required string StandardErrorSha256 { get; init; }
    public required List<DiagnosticRecord> Diagnostics { get; init; }
    public required List<string> UnparsedOutput { get; init; }
    public required List<ArtifactInfo> Artifacts { get; init; }
}

internal sealed class CheckResult
{
    public required string Name { get; init; }
    public required bool Passed { get; init; }
    public string? Detail { get; init; }
}

internal sealed class Difference
{
    public required string Check { get; init; }
    public required string Summary { get; init; }
    public string? Expected { get; init; }
    public string? Actual { get; init; }
}

internal sealed class DiagnosticCodeCount
{
    public required string Code { get; init; }
    public required int Count { get; init; }
}

internal sealed class TriageInfo
{
    public required string Cluster { get; init; }
    public string? PrimaryCode { get; init; }
    public string? PrimaryCodeDirection { get; init; }
    public required int MissingDiagnosticCount { get; init; }
    public required int UnexpectedDiagnosticCount { get; init; }
    public required int MatchedDiagnosticCount { get; init; }
    public required List<DiagnosticCodeCount> MissingDiagnosticCodes { get; init; }
    public required List<DiagnosticCodeCount> UnexpectedDiagnosticCodes { get; init; }
    public string? EmitSummary { get; init; }
}

internal sealed class TriageGroup
{
    public required string Cluster { get; init; }
    public string? PrimaryCode { get; init; }
    public string? PrimaryCodeDirection { get; init; }
    public required int Count { get; init; }
    public required List<string> CaseIds { get; init; }
    public required List<string> FailedChecks { get; init; }
}

internal sealed class OracleDiscrepancyInfo
{
    public required string Id { get; init; }
    public required List<string> FailedChecks { get; init; }
    public required int ExpectedDiagnosticCount { get; init; }
    public required int OracleDiagnosticCount { get; init; }
    public required List<DiagnosticCodeCount> MissingOracleDiagnosticCodes { get; init; }
    public required List<DiagnosticCodeCount> UnexpectedOracleDiagnosticCodes { get; init; }
    public string? DiagnosticsExpected { get; init; }
    public string? DiagnosticsActual { get; init; }
    public string? EmitSummary { get; init; }
}

internal sealed class CaseResult
{
    public required string Id { get; init; }
    public required string ManifestId { get; init; }
    public required string Source { get; init; }
    public required string Suite { get; init; }
    public required string Mode { get; init; }
    public required string Cluster { get; init; }
    public required List<string> Tags { get; init; }
    public required string Status { get; init; }
    public required List<string> Reasons { get; init; }
    public SkipReason? Skip { get; init; }
    public required List<RawDirective> Directives { get; init; }
    public required List<string> UnsupportedDirectives { get; init; }
    public ConfigurationInfo? Configuration { get; init; }
    public SourceMaterializationInfo? SourceMaterialization { get; init; }
    public ExpectedInfo? Expected { get; init; }
    public ProcessInfo? Oracle { get; init; }
    public ProcessInfo? Candidate { get; init; }
    public TriageInfo? Triage { get; init; }
    public required List<CheckResult> Checks { get; init; }
    public required List<Difference> Differences { get; init; }
    public string? WorkDirectory { get; init; }
}

internal sealed class ToolInfo
{
    public required string Path { get; init; }
    public required long SizeBytes { get; init; }
    public required string Sha256 { get; init; }
    public string? Version { get; init; }
    public string? PayloadDigest { get; init; }
    public List<ToolPayloadEntry> Payload { get; init; } = [];
}

internal sealed class ToolPayloadEntry
{
    public required string Name { get; init; }
    public required long SizeBytes { get; init; }
    public required string Sha256 { get; init; }
}

internal sealed class ScopeInfo
{
    public required int OfficialCaseCount { get; init; }
    public required IReadOnlyDictionary<string, int> OfficialCasesBySuite { get; init; }
    public required int ManifestCaseCount { get; init; }
    public required int SelectedManifestCaseCount { get; init; }
    public required int ExpandedConfigurationCount { get; init; }
    public required int ExecutedCount { get; init; }
    public required int PassedCount { get; init; }
    public required int FailedCount { get; init; }
    public required int SkippedCount { get; init; }
    public double? PassRateOfExecuted { get; init; }
    public required double PassRateOfSelectedConfigurations { get; init; }
    public required string Denominator { get; init; }
}

internal sealed class ModeCounts
{
    public int Passed { get; set; }
    public int Failed { get; set; }
    public int Skipped { get; set; }
}

internal sealed class TagCounts
{
    public required string Tag { get; init; }
    public int Passed { get; set; }
    public int Failed { get; set; }
    public int Skipped { get; set; }
}

internal sealed class ClusterCounts
{
    public required string Cluster { get; init; }
    public int Passed { get; set; }
    public int Failed { get; set; }
    public int Skipped { get; set; }
    public int Executed { get; set; }
    public double? PassRateOfExecuted { get; set; }
    public double PassRateOfCluster { get; set; }
}

internal sealed class ReportPaths
{
    public required string Summary { get; init; }
    public required string Inventory { get; init; }
    public required string Results { get; init; }
    public required string WorkDirectory { get; init; }
    public string? Comparison { get; init; }
    public string? Gate { get; init; }
}

internal sealed class SummaryReport
{
    public int SchemaVersion { get; init; } = 1;
    public string Kind { get; init; } = "typescriptcs-conformance-summary";
    public required string GeneratedAtUtc { get; init; }
    public required string Outcome { get; init; }
    public required string ManifestName { get; init; }
    public required string ManifestPath { get; init; }
    public required string ManifestSha256 { get; init; }
    public string? Filter { get; init; }
    public required int TimeoutMs { get; init; }
    public required ProvenanceInfo Upstream { get; init; }
    public required ToolInfo Oracle { get; init; }
    public required ToolInfo Candidate { get; init; }
    public required ScopeInfo Scope { get; init; }
    public required Dictionary<string, int> SkipReasons { get; init; }
    public required Dictionary<string, int> FailedChecks { get; init; }
    public required Dictionary<string, ModeCounts> ByMode { get; init; }
    public required List<TagCounts> ByTag { get; init; }
    public required List<ClusterCounts> ByCluster { get; init; }
    public required List<TriageGroup> TriageGroups { get; init; }
    public required List<OracleDiscrepancyInfo> OracleDiscrepancies { get; init; }
    public ComparisonSummary? Comparison { get; init; }
    public GateSummary? Gate { get; init; }
    public required ReportPaths Reports { get; init; }
}

internal sealed class ResultsReport
{
    public int SchemaVersion { get; init; } = 1;
    public string Kind { get; init; } = "typescriptcs-conformance-results";
    public required string GeneratedAtUtc { get; init; }
    public required string ManifestPath { get; init; }
    public required string ManifestSha256 { get; init; }
    public string? Filter { get; init; }
    public required int TimeoutMs { get; init; }
    public required List<CaseResult> Cases { get; init; }
}

internal sealed class BaselineCaseRecord
{
    public required string Id { get; init; }
    public string? ManifestId { get; init; }
    public required string Status { get; init; }
    public string? SkipCode { get; init; }
    public List<string> FailedChecks { get; init; } = [];
    public string? CandidateStatus { get; init; }
    public List<string>? CandidateFailedChecks { get; init; }
    public List<string>? OracleDiscrepancyChecks { get; init; }
    public List<string>? RunnerFailedChecks { get; init; }
}

internal sealed class ConformanceBaseline
{
    public int SchemaVersion { get; init; } = 1;
    public string Kind { get; init; } = "typescriptcs-conformance-baseline";
    public string Name { get; init; } = string.Empty;
    public string? GeneratedAtUtc { get; init; }
    public string? ManifestName { get; init; }
    public string? ManifestSha256 { get; init; }
    public string? SourceReport { get; init; }
    public List<BaselineCaseRecord> Cases { get; init; } = [];
}

internal sealed class ComparisonCohort
{
    public required int Configurations { get; init; }
    public required int Executed { get; init; }
    public required int Passed { get; init; }
    public required int Failed { get; init; }
    public required int Skipped { get; init; }
    public double? PassRateOfExecuted { get; init; }
    public required double PassRateOfSelectedConfigurations { get; init; }
}

internal sealed class ComparisonChange
{
    public required string Id { get; init; }
    public string? ManifestId { get; init; }
    public string? ManifestCluster { get; init; }
    public required string BaselineStatus { get; init; }
    public string? BaselineSkipCode { get; init; }
    public required string CurrentStatus { get; init; }
    public string? CurrentSkipCode { get; init; }
    public required List<string> CurrentFailedChecks { get; init; }
    public required List<string> BaselineFailedChecks { get; init; }
    public string? TriageCluster { get; init; }
}

internal sealed class ComparisonClusterCounts
{
    public required string Cluster { get; init; }
    public required int Count { get; init; }
    public required List<string> CaseIds { get; init; }
}

internal sealed class ComparisonReport
{
    public int SchemaVersion { get; init; } = 1;
    public string Kind { get; init; } = "typescriptcs-conformance-comparison";
    public required string GeneratedAtUtc { get; init; }
    public required string BaselineName { get; init; }
    public required string BaselinePath { get; init; }
    public required string BaselineSha256 { get; init; }
    public required bool Filtered { get; init; }
    public required ComparisonCohort Baseline { get; init; }
    public required ComparisonCohort Current { get; init; }
    public required ComparisonCohort MatchedBaseline { get; init; }
    public required ComparisonCohort BaselineCohortInCurrent { get; init; }
    public required ComparisonCohort NewCohortInCurrent { get; init; }
    public required int AddedConfigurationCount { get; init; }
    public int? RemovedConfigurationCount { get; init; }
    public required List<string> RemovedConfigurationIds { get; init; }
    public required List<ComparisonChange> NewlyFixed { get; init; }
    public required List<ComparisonChange> NewlyPassingAfterSkip { get; init; }
    public required List<ComparisonChange> NewlyExecuted { get; init; }
    public required List<ComparisonChange> Regressions { get; init; }
    public required List<ComparisonChange> NewlySkipped { get; init; }
    public required List<string> StillFailing { get; init; }
}

internal sealed class ComparisonSummary
{
    public required string BaselineName { get; init; }
    public required string BaselinePath { get; init; }
    public required bool Filtered { get; init; }
    public required ComparisonCohort Baseline { get; init; }
    public required ComparisonCohort Current { get; init; }
    public required ComparisonCohort MatchedBaseline { get; init; }
    public required ComparisonCohort BaselineCohortInCurrent { get; init; }
    public required ComparisonCohort NewCohortInCurrent { get; init; }
    public required int AddedConfigurationCount { get; init; }
    public int? RemovedConfigurationCount { get; init; }
    public required double? BaselineExecutedPassRate { get; init; }
    public required double? CurrentExecutedPassRate { get; init; }
    public required double? BaselineCohortExecutedPassRate { get; init; }
    public required double? NewCohortExecutedPassRate { get; init; }
    public required double? MatchedBaselineExecutedPassRate { get; init; }
    public required double? ExecutedPassRateDeltaPoints { get; init; }
    public required double? CohortExecutedPassRateDeltaPoints { get; init; }
    public required int NewlyFixedCount { get; init; }
    public required int NewlyPassingAfterSkipCount { get; init; }
    public required int NewlyExecutedCount { get; init; }
    public required int RegressionCount { get; init; }
    public required int NewlySkippedCount { get; init; }
    public required List<string> NewlyFixedIds { get; init; }
    public required List<string> NewlyPassingAfterSkipIds { get; init; }
    public required List<string> NewlyExecutedIds { get; init; }
    public required List<string> RegressionIds { get; init; }
    public required List<string> NewlySkippedIds { get; init; }
    public required List<ComparisonClusterCounts> NewlyPassedClusters { get; init; }
    public required List<ComparisonClusterCounts> NewlyExecutedClusters { get; init; }
    public required List<ComparisonClusterCounts> RegressionClusters { get; init; }
    public required List<ComparisonClusterCounts> RegressionTriageClusters { get; init; }
    public required string ReportPath { get; init; }
}

internal sealed class GateViolation
{
    public required string Kind { get; init; }
    public required string Id { get; init; }
    public string? ManifestId { get; init; }
    public string? ManifestCluster { get; init; }
    public string? TriageCluster { get; init; }
    public string? BaselineStatus { get; init; }
    public string? BaselineCandidateStatus { get; init; }
    public string? CurrentStatus { get; init; }
    public string? CurrentCandidateStatus { get; init; }
    public string? BaselineSkipCode { get; init; }
    public string? CurrentSkipCode { get; init; }
    public required List<string> BaselineCandidateFailedChecks { get; init; }
    public required List<string> CurrentCandidateFailedChecks { get; init; }
    public required List<string> NewFailedChecks { get; init; }
    public required List<string> FixedFailedChecks { get; init; }
    public required List<string> OracleDiscrepancyChecks { get; init; }
    public required List<string> RunnerFailedChecks { get; init; }
}

internal sealed class GateFixedCase
{
    public required string Id { get; init; }
    public string? ManifestId { get; init; }
    public string? ManifestCluster { get; init; }
    public string? TriageCluster { get; init; }
    public required string BaselineStatus { get; init; }
    public required string CurrentStatus { get; init; }
    public required string BaselineCandidateStatus { get; init; }
    public required string CurrentCandidateStatus { get; init; }
    public required List<string> FixedCandidateChecks { get; init; }
    public required List<string> RemainingCandidateFailedChecks { get; init; }
    public required List<string> OracleDiscrepancyChecks { get; init; }
}

internal sealed class GatePartialImprovement
{
    public required string Id { get; init; }
    public string? ManifestId { get; init; }
    public string? ManifestCluster { get; init; }
    public string? TriageCluster { get; init; }
    public required List<string> BaselineCandidateFailedChecks { get; init; }
    public required List<string> CurrentCandidateFailedChecks { get; init; }
    public required List<string> FixedCandidateChecks { get; init; }
    public required List<string> OracleDiscrepancyChecks { get; init; }
}

internal sealed class GateNewlyExecutedCase
{
    public required string Id { get; init; }
    public string? ManifestId { get; init; }
    public string? ManifestCluster { get; init; }
    public string? BaselineSkipCode { get; init; }
    public required string CurrentStatus { get; init; }
    public required string CurrentCandidateStatus { get; init; }
    public required List<string> CurrentCandidateFailedChecks { get; init; }
    public required List<string> OracleDiscrepancyChecks { get; init; }
}

internal sealed class GateSkipChange
{
    public required string Id { get; init; }
    public string? ManifestId { get; init; }
    public string? BaselineSkipCode { get; init; }
    public string? CurrentSkipCode { get; init; }
}

internal sealed class GateAddedCase
{
    public required string Id { get; init; }
    public string? ManifestId { get; init; }
    public required string Status { get; init; }
    public required string CandidateStatus { get; init; }
    public string? SkipCode { get; init; }
    public required List<string> CandidateFailedChecks { get; init; }
    public required List<string> OracleDiscrepancyChecks { get; init; }
}

internal sealed class GateOracleDiscrepancyChange
{
    public required string Id { get; init; }
    public string? ManifestId { get; init; }
    public string? BaselineStatus { get; init; }
    public required string CurrentStatus { get; init; }
    public required List<string> BaselineOracleDiscrepancyChecks { get; init; }
    public required List<string> CurrentOracleDiscrepancyChecks { get; init; }
    public required List<string> BaselineCandidateFailedChecks { get; init; }
    public required List<string> CurrentCandidateFailedChecks { get; init; }
}

internal sealed class GateOracleDiscrepancyReport
{
    public required int BaselineCount { get; init; }
    public required int CurrentCount { get; init; }
    public required List<string> BaselineIds { get; init; }
    public required List<string> CurrentIds { get; init; }
    public required List<GateOracleDiscrepancyChange> NewlyObserved { get; init; }
    public required List<GateOracleDiscrepancyChange> Resolved { get; init; }
    public required List<GateOracleDiscrepancyChange> Changed { get; init; }
    public required List<string> UnchangedIds { get; init; }
}

internal sealed class RegressionGateReport
{
    public int SchemaVersion { get; init; } = 1;
    public string Kind { get; init; } = "typescriptcs-conformance-gate";
    public required string GeneratedAtUtc { get; init; }
    public required string BaselineName { get; init; }
    public required string BaselinePath { get; init; }
    public required string BaselineSha256 { get; init; }
    public required int BaselineSchemaVersion { get; init; }
    public required bool Filtered { get; init; }
    public string? Filter { get; init; }
    public required string ManifestName { get; init; }
    public required string ManifestSha256 { get; init; }
    public bool? ManifestMatchesBaseline { get; init; }
    public required bool Passed { get; init; }
    public required string Verdict { get; init; }
    public required List<string> ViolationKinds { get; init; }
    public required List<string> Warnings { get; init; }
    public required int BaselineCaseCount { get; init; }
    public required int BaselineCasesInScope { get; init; }
    public required int BaselineCasesOutOfScope { get; init; }
    public required List<string> BaselineOutOfScopeIds { get; init; }
    public required int ComparedCaseCount { get; init; }
    public required int UnchangedCaseCount { get; init; }
    public required int AddedCaseCount { get; init; }
    public required List<GateAddedCase> AddedCases { get; init; }
    public required int CandidateRegressionCount { get; init; }
    public required List<GateViolation> CandidateRegressions { get; init; }
    public required int NewSkipCount { get; init; }
    public required List<GateViolation> NewSkips { get; init; }
    public required int MissingExpectedCaseCount { get; init; }
    public required List<GateViolation> MissingExpectedCases { get; init; }
    public required int RunnerIntegrityFailureCount { get; init; }
    public required List<GateViolation> RunnerIntegrityFailures { get; init; }
    public required int FixedCaseCount { get; init; }
    public required List<GateFixedCase> FixedCases { get; init; }
    public required int PartialImprovementCount { get; init; }
    public required List<GatePartialImprovement> PartialImprovements { get; init; }
    public required int NewlyExecutedCount { get; init; }
    public required List<GateNewlyExecutedCase> NewlyExecuted { get; init; }
    public required List<GateSkipChange> SkipReasonChanges { get; init; }
    public required GateOracleDiscrepancyReport OracleDiscrepancies { get; init; }
}

internal sealed class GateSummary
{
    public required bool Passed { get; init; }
    public required string Verdict { get; init; }
    public required string BaselineName { get; init; }
    public required string BaselinePath { get; init; }
    public required string BaselineSha256 { get; init; }
    public required int BaselineSchemaVersion { get; init; }
    public required bool Filtered { get; init; }
    public required int BaselineCasesInScope { get; init; }
    public required int BaselineCasesOutOfScope { get; init; }
    public required int CandidateRegressionCount { get; init; }
    public required int NewSkipCount { get; init; }
    public required int MissingExpectedCaseCount { get; init; }
    public required int RunnerIntegrityFailureCount { get; init; }
    public required int FixedCaseCount { get; init; }
    public required int PartialImprovementCount { get; init; }
    public required int NewlyExecutedCount { get; init; }
    public required int AddedCaseCount { get; init; }
    public required int OracleDiscrepancyCount { get; init; }
    public required int OracleDiscrepancyBaselineCount { get; init; }
    public required int OracleDiscrepanciesNewlyObservedCount { get; init; }
    public required int OracleDiscrepanciesResolvedCount { get; init; }
    public required List<string> ViolationKinds { get; init; }
    public required List<string> CandidateRegressionIds { get; init; }
    public required List<string> NewSkipIds { get; init; }
    public required List<string> MissingExpectedCaseIds { get; init; }
    public required List<string> RunnerIntegrityFailureIds { get; init; }
    public required string ReportPath { get; init; }
}
