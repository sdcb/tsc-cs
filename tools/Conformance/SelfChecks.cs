using System.Text.Json;

namespace TypeScriptCS.Conformance;

internal static class SelfCheckRunner
{
    internal static int Run()
    {
        var checks = new (string Name, Action Test)[]
        {
            ("normalizer-classifies-candidate-and-oracle-checks", NormalizerClassifiesCandidateAndOracleChecks),
            ("normalizer-retains-oracle-only-discrepancy-outside-candidate-failures", NormalizerRetainsOracleOnlyDiscrepancy),
            ("normalizer-attributes-shared-emission-baseline-mismatch-to-oracle", NormalizerAttributesSharedEmissionMismatch),
            ("normalizer-routes-runner-and-unknown-checks-to-integrity", NormalizerRoutesRunnerAndUnknownChecks),
            ("legacy-schema-1-baseline-derives-normalized-outcomes", LegacySchemaOneBaselineNormalizes),
            ("baseline-validation-rejects-duplicates-and-inconsistent-records", BaselineValidationRejectsBadRecords),
            ("gate-passes-with-no-regressions-despite-known-failures", GatePassesWithKnownFailures),
            ("gate-allows-fixed-partially-fixed-and-newly-executed-cases", GateAllowsFixedAndImprovedCases),
            ("gate-fails-on-candidate-regression", GateFailsOnCandidateRegression),
            ("gate-fails-on-new-candidate-check-for-prior-failure", GateFailsOnNewCandidateCheck),
            ("gate-fails-on-new-skips", GateFailsOnNewSkips),
            ("gate-reports-skip-reason-change-without-failing", GateReportsSkipReasonChange),
            ("gate-reports-newly-executed-failure-without-failing", GateReportsNewlyExecutedFailure),
            ("gate-fails-on-missing-expected-case-in-full-run", GateFailsOnMissingExpectedCase),
            ("gate-allows-added-cases", GateAllowsAddedCases),
            ("filtered-gate-excludes-out-of-scope-baseline-cases", FilteredGateExcludesOutOfScopeCases),
            ("filtered-gate-fails-on-missing-or-regressed-in-scope-case", FilteredGateFailsOnInScopeProblems),
            ("filtered-gate-with-no-baseline-scope-passes-with-warning", FilteredGateNoBaselineScopePasses),
            ("gate-retains-oracle-discrepancies-separately", GateRetainsOracleDiscrepanciesSeparately),
            ("gate-fails-on-runner-integrity-failure", GateFailsOnRunnerIntegrityFailure),
            ("baseline-builder-and-json-roundtrip-are-stable", BaselineRoundtripAndBuilder),
            ("run-exit-code-mapping-is-explicit", ExitCodeMapping),
        };

        var failed = 0;
        foreach (var (name, test) in checks)
        {
            try
            {
                test();
                Console.WriteLine($"[PASS] {name}");
            }
            catch (Exception exception)
            {
                failed++;
                Console.WriteLine($"[FAIL] {name}: {exception.Message}");
            }
        }

        Console.WriteLine($"Self-checks: {checks.Length - failed} passed, {failed} failed, {checks.Length} total");
        return failed == 0 ? 0 : 1;
    }

    private static void NormalizerClassifiesCandidateAndOracleChecks()
    {
        var mixed = OutcomeNormalizer.Normalize(
            "case/mixed",
            "case/mixed",
            "fail",
            skipCode: null,
            ["oracle-diagnostics-match-baseline", "candidate-diagnostics-match-oracle", "candidate-exit-code-matches-oracle"]);
        AssertEqual("fail", mixed.Status, "status");
        AssertEqual("fail", mixed.CandidateStatus, "candidateStatus");
        AssertSequence(["candidate-diagnostics-match-oracle", "candidate-exit-code-matches-oracle"], mixed.CandidateFailedChecks, "candidate failed checks");
        AssertSequence(["oracle-diagnostics-match-baseline"], mixed.OracleDiscrepancyChecks, "oracle discrepancy checks");
        AssertSequence([], mixed.RunnerFailedChecks, "runner failed checks");

        var pass = OutcomeNormalizer.Normalize("case/pass", "case/pass", "pass", skipCode: null, []);
        AssertEqual("pass", pass.Status, "pass status");
        AssertEqual("pass", pass.CandidateStatus, "pass candidateStatus");
        AssertSequence([], pass.FailedChecks, "pass failed checks");
    }

    private static void NormalizerRetainsOracleOnlyDiscrepancy()
    {
        var outcome = OutcomeNormalizer.Normalize(
            "case/oracle-only",
            "case/oracle-only",
            "fail",
            skipCode: null,
            ["oracle-diagnostics-match-baseline"]);
        AssertEqual("fail", outcome.Status, "overall status");
        AssertEqual("pass", outcome.CandidateStatus, "candidateStatus");
        AssertSequence([], outcome.CandidateFailedChecks, "candidate failures");
        AssertSequence(["oracle-diagnostics-match-baseline"], outcome.OracleDiscrepancyChecks, "oracle discrepancies");
    }

    private static void NormalizerAttributesSharedEmissionMismatch()
    {
        var shared = OutcomeNormalizer.Normalize(
            "case/shared-emit",
            "case/shared-emit",
            "fail",
            skipCode: null,
            ["candidate-emissions-match-baseline", "oracle-emissions-match-baseline"]);
        AssertEqual("pass", shared.CandidateStatus, "shared candidate status");
        AssertSequence([], shared.CandidateFailedChecks, "shared candidate failures");
        AssertSequence(
            ["candidate-emissions-match-baseline", "oracle-emissions-match-baseline"],
            shared.OracleDiscrepancyChecks,
            "shared oracle discrepancies");

        var differsFromOracle = OutcomeNormalizer.Normalize(
            "case/candidate-emit",
            "case/candidate-emit",
            "fail",
            skipCode: null,
            ["candidate-emissions-match-baseline", "oracle-emissions-match-baseline", "candidate-emissions-match-oracle"]);
        AssertEqual("fail", differsFromOracle.CandidateStatus, "candidate emit status");
        AssertSequence(
            ["candidate-emissions-match-baseline", "candidate-emissions-match-oracle"],
            differsFromOracle.CandidateFailedChecks,
            "candidate emit failures");
        AssertSequence(["oracle-emissions-match-baseline"], differsFromOracle.OracleDiscrepancyChecks, "candidate emit oracle discrepancies");
    }

    private static void NormalizerRoutesRunnerAndUnknownChecks()
    {
        var outcome = OutcomeNormalizer.Normalize(
            "case/integrity",
            "case/integrity",
            "fail",
            skipCode: null,
            ["expected-diagnostics-baseline-valid", "future-check"]);
        AssertEqual("pass", outcome.CandidateStatus, "runner-only candidate status");
        AssertSequence([], outcome.CandidateFailedChecks, "runner-only candidate failures");
        AssertSequence(["expected-diagnostics-baseline-valid", "future-check"], outcome.RunnerFailedChecks, "runner failures");
    }

    private static void LegacySchemaOneBaselineNormalizes()
    {
        var legacy = new ConformanceBaseline
        {
            SchemaVersion = 1,
            Kind = "typescriptcs-conformance-baseline",
            Name = "legacy",
            Cases =
            [
                new BaselineCaseRecord { Id = "case/pass", ManifestId = "case/pass", Status = "pass" },
                new BaselineCaseRecord { Id = "case/skip", ManifestId = "case/skip", Status = "skip", SkipCode = "legacy-skip" },
                new BaselineCaseRecord
                {
                    Id = "case/fail",
                    ManifestId = "case/fail",
                    Status = "fail",
                    FailedChecks = ["oracle-diagnostics-match-baseline", "candidate-diagnostics-match-oracle"],
                },
            ],
        };

        var outcomes = BaselineLoader.ValidateAndNormalize(legacy, "legacy-selfcheck");
        AssertEqual(3, outcomes.Count, "legacy count");
        AssertEqual("pass", outcomes["case/pass"].CandidateStatus, "legacy pass candidate");
        AssertEqual("skip", outcomes["case/skip"].CandidateStatus, "legacy skip candidate");
        AssertEqual("legacy-skip", outcomes["case/skip"].SkipCode, "legacy skip code");
        AssertEqual("fail", outcomes["case/fail"].CandidateStatus, "legacy fail candidate");
        AssertSequence(["candidate-diagnostics-match-oracle"], outcomes["case/fail"].CandidateFailedChecks, "legacy candidate checks");
        AssertSequence(["oracle-diagnostics-match-baseline"], outcomes["case/fail"].OracleDiscrepancyChecks, "legacy oracle checks");
    }

    private static void BaselineValidationRejectsBadRecords()
    {
        AssertThrows<InvalidOperationException>(
            () => BaselineLoader.ValidateAndNormalize(
                MakeDocument(
                    new BaselineCaseRecord { Id = "dup", ManifestId = "dup", Status = "pass", CandidateStatus = "pass", CandidateFailedChecks = [], OracleDiscrepancyChecks = [], RunnerFailedChecks = [] },
                    new BaselineCaseRecord { Id = "dup", ManifestId = "dup", Status = "pass", CandidateStatus = "pass", CandidateFailedChecks = [], OracleDiscrepancyChecks = [], RunnerFailedChecks = [] }),
                "duplicate"),
            "duplicate baseline ids should be rejected");

        AssertThrows<InvalidOperationException>(
            () => BaselineLoader.ValidateAndNormalize(
                MakeDocument(new BaselineCaseRecord { Id = "missing", ManifestId = "missing", Status = "pass" }),
                "missing-normalized"),
            "schema 2 record without normalized fields should be rejected");

        AssertThrows<InvalidOperationException>(
            () => BaselineLoader.ValidateAndNormalize(
                MakeDocument(new BaselineCaseRecord
                {
                    Id = "bad-pass",
                    ManifestId = "bad-pass",
                    Status = "pass",
                    CandidateStatus = "pass",
                    CandidateFailedChecks = [],
                    OracleDiscrepancyChecks = [],
                    RunnerFailedChecks = [],
                    FailedChecks = ["candidate-diagnostics-match-oracle"],
                }),
                "pass-with-failures"),
            "passing record with failed checks should be rejected");

        AssertThrows<InvalidOperationException>(
            () => BaselineLoader.ValidateAndNormalize(
                MakeDocument(new BaselineCaseRecord
                {
                    Id = "tampered",
                    ManifestId = "tampered",
                    Status = "fail",
                    FailedChecks = ["candidate-diagnostics-match-oracle"],
                    CandidateStatus = "pass",
                    CandidateFailedChecks = [],
                    OracleDiscrepancyChecks = [],
                    RunnerFailedChecks = [],
                }),
                "tampered-normalized"),
            "tampered normalized fields should be rejected");

        AssertThrows<InvalidOperationException>(
            () => BaselineLoader.ValidateAndNormalize(
                new ConformanceBaseline
                {
                    SchemaVersion = 3,
                    Name = "bad-schema",
                    Cases = [new BaselineCaseRecord { Id = "x", Status = "pass" }],
                },
                "schema"),
            "unsupported schema should be rejected");

        AssertThrows<InvalidOperationException>(
            () => OutcomeNormalizer.Normalize("x", "x", "fail", skipCode: null, []),
            "failing case with no failed checks should be rejected");
        AssertThrows<InvalidOperationException>(
            () => OutcomeNormalizer.Normalize("x", "x", "skip", "skip-code", ["candidate-diagnostics-match-oracle"]),
            "skipped case with failed checks should be rejected");
    }

    private static void GatePassesWithKnownFailures()
    {
        var baseline = MakeBaseline(BaseRecord("case/a", "fail", null, "candidate-diagnostics-match-oracle"));
        var report = Evaluate(
            baseline,
            [Current("case/a", "fail", null, "candidate-diagnostics-match-oracle")]);
        AssertTrue(report.Passed, "gate should pass when known failure is unchanged");
        AssertEqual(0, report.CandidateRegressionCount, "candidate regression count");
        AssertEqual(0, report.NewSkipCount, "new skip count");
        AssertEqual(0, report.MissingExpectedCaseCount, "missing expected count");
        AssertEqual(1, report.UnchangedCaseCount, "unchanged count");
        AssertSequence([], report.ViolationKinds, "violation kinds");
    }

    private static void GateAllowsFixedAndImprovedCases()
    {
        var baseline = MakeBaseline(
            BaseRecord("case/fixed", "fail", null, "candidate-diagnostics-match-oracle", "candidate-exit-code-matches-oracle"),
            BaseRecord("case/partial", "fail", null, "candidate-diagnostics-match-oracle", "candidate-exit-code-matches-oracle"),
            BaseRecord("case/skipped", "skip", "unsupported-directive"));
        var report = Evaluate(
            baseline,
            [
                Current("case/fixed", "pass"),
                Current("case/partial", "fail", null, "candidate-diagnostics-match-oracle"),
                Current("case/skipped", "pass"),
            ]);
        AssertTrue(report.Passed, "fixed and partially fixed cases should be allowed");
        AssertEqual(1, report.FixedCaseCount, "fixed count");
        AssertSequence(["case/fixed"], report.FixedCases.Select(static item => item.Id), "fixed ids");
        AssertEqual(1, report.PartialImprovementCount, "partial improvement count");
        AssertSequence(["candidate-exit-code-matches-oracle"], report.PartialImprovements[0].FixedCandidateChecks, "partial fixed checks");
        AssertEqual(1, report.NewlyExecutedCount, "newly executed count");
        AssertSequence(["case/skipped"], report.NewlyExecuted.Select(static item => item.Id), "newly executed ids");
    }

    private static void GateFailsOnCandidateRegression()
    {
        var baseline = MakeBaseline(BaseRecord("case/regressed", "pass"));
        var report = Evaluate(
            baseline,
            [Current("case/regressed", "fail", null, "candidate-diagnostics-match-oracle")]);
        AssertTrue(!report.Passed, "candidate regression must fail the gate");
        AssertEqual(1, report.CandidateRegressionCount, "candidate regression count");
        AssertSequence(["candidate-regression"], report.ViolationKinds, "violation kinds");
        AssertSequence(["candidate-diagnostics-match-oracle"], report.CandidateRegressions[0].NewFailedChecks, "new failed checks");
    }

    private static void GateFailsOnNewCandidateCheck()
    {
        var baseline = MakeBaseline(BaseRecord("case/grow", "fail", null, "candidate-diagnostics-match-oracle"));
        var report = Evaluate(
            baseline,
            [Current("case/grow", "fail", null, "candidate-diagnostics-match-oracle", "candidate-exit-code-matches-oracle")]);
        AssertTrue(!report.Passed, "new candidate failure on prior failure must fail the gate");
        AssertEqual(1, report.CandidateRegressionCount, "candidate regression count");
        AssertSequence(["candidate-exit-code-matches-oracle"], report.CandidateRegressions[0].NewFailedChecks, "new failed checks");
    }

    private static void GateFailsOnNewSkips()
    {
        var baseline = MakeBaseline(
            BaseRecord("case/pass", "pass"),
            BaseRecord("case/fail", "fail", null, "candidate-diagnostics-match-oracle"));
        var report = Evaluate(
            baseline,
            [
                Current("case/pass", "skip", "tsx-not-supported"),
                Current("case/fail", "skip", "unsupported-directive"),
            ]);
        AssertTrue(!report.Passed, "new skips must fail the gate");
        AssertEqual(2, report.NewSkipCount, "new skip count");
        AssertSequence(["new-skip"], report.ViolationKinds, "violation kinds");
        AssertEqual("new-skip", report.NewSkips[0].Kind, "violation kind");
    }

    private static void GateReportsSkipReasonChange()
    {
        var baseline = MakeBaseline(BaseRecord("case/skip", "skip", "tsx-not-in-wave1"));
        var report = Evaluate(baseline, [Current("case/skip", "skip", "tsx-not-supported")]);
        AssertTrue(report.Passed, "skip reason change should not be a new skip");
        AssertEqual(1, report.SkipReasonChanges.Count, "skip reason change count");
        AssertEqual("tsx-not-in-wave1", report.SkipReasonChanges[0].BaselineSkipCode, "baseline skip code");
        AssertEqual("tsx-not-supported", report.SkipReasonChanges[0].CurrentSkipCode, "current skip code");
    }

    private static void GateReportsNewlyExecutedFailure()
    {
        var baseline = MakeBaseline(BaseRecord("case/skip", "skip", "unsupported-directive"));
        var report = Evaluate(
            baseline,
            [Current("case/skip", "fail", null, "candidate-diagnostics-match-oracle")]);
        AssertTrue(report.Passed, "skip to failure is newly executed, not a regression");
        AssertEqual(1, report.NewlyExecutedCount, "newly executed count");
        AssertEqual("fail", report.NewlyExecuted[0].CurrentCandidateStatus, "newly executed candidate status");
    }

    private static void GateFailsOnMissingExpectedCase()
    {
        var baseline = MakeBaseline(
            BaseRecord("case/a", "pass"),
            BaseRecord("case/b", "fail", null, "candidate-diagnostics-match-oracle"));
        var report = Evaluate(baseline, [Current("case/a", "pass")]);
        AssertTrue(!report.Passed, "missing expected case must fail the gate");
        AssertSequence(["missing-expected-case"], report.ViolationKinds, "violation kinds");
        AssertSequence(["case/b"], report.MissingExpectedCases.Select(static item => item.Id), "missing ids");
    }

    private static void GateAllowsAddedCases()
    {
        var baseline = MakeBaseline(BaseRecord("case/a", "pass"));
        var report = Evaluate(
            baseline,
            [
                Current("case/a", "pass"),
                Current("case/new", "fail", null, "candidate-diagnostics-match-oracle"),
            ]);
        AssertTrue(report.Passed, "added non-baseline cases should be allowed");
        AssertEqual(1, report.AddedCaseCount, "added count");
        AssertSequence(["case/new"], report.AddedCases.Select(static item => item.Id), "added ids");
    }

    private static void FilteredGateExcludesOutOfScopeCases()
    {
        var baseline = MakeBaseline(
            BaseRecord("parser/a", "pass"),
            BaseRecord("emit/b", "pass"));
        var report = Evaluate(baseline, [Current("parser/a", "pass")], true, "parser/a");
        AssertTrue(report.Passed, "out-of-scope baseline cases must not be missing in filtered runs");
        AssertEqual(1, report.BaselineCasesInScope, "in-scope baseline count");
        AssertEqual(1, report.BaselineCasesOutOfScope, "out-of-scope baseline count");
        AssertSequence(["emit/b"], report.BaselineOutOfScopeIds, "out-of-scope ids");
        AssertEqual(0, report.MissingExpectedCaseCount, "missing expected count");
    }

    private static void FilteredGateFailsOnInScopeProblems()
    {
        var baseline = MakeBaseline(
            BaseRecord("parser/a", "pass"),
            BaseRecord("parser/a(x=1)", "pass"),
            BaseRecord("emit/b", "pass"));

        var missing = Evaluate(baseline, [Current("parser/a", "pass")], true, "parser/a");
        AssertTrue(!missing.Passed, "missing in-scope baseline configuration must fail");
        AssertSequence(["parser/a(x=1)"], missing.MissingExpectedCases.Select(static item => item.Id), "missing in-scope ids");
        AssertEqual(2, missing.BaselineCasesInScope, "in-scope baseline count");
        AssertEqual(1, missing.BaselineCasesOutOfScope, "out-of-scope baseline count");

        var regressed = Evaluate(
            baseline,
            [
                Current("parser/a", "fail", null, "candidate-diagnostics-match-oracle"),
                Current("parser/a(x=1)", "pass"),
            ],
            true,
            "parser/a");
        AssertTrue(!regressed.Passed, "regression in filtered scope must fail");
        AssertSequence(["parser/a"], regressed.CandidateRegressions.Select(static item => item.Id), "regressed in-scope ids");
    }

    private static void FilteredGateNoBaselineScopePasses()
    {
        var baseline = MakeBaseline(BaseRecord("parser/a", "pass"));
        var report = Evaluate(
            baseline,
            [Current("emit/new", "fail", null, "candidate-diagnostics-match-oracle")],
            true,
            "emit/new");
        AssertTrue(report.Passed, "filtered run with no baseline scope should pass");
        AssertEqual(0, report.BaselineCasesInScope, "in-scope baseline count");
        AssertEqual(1, report.BaselineCasesOutOfScope, "out-of-scope baseline count");
        AssertEqual(1, report.AddedCaseCount, "added count");
        AssertTrue(report.Warnings.Contains("no-baseline-cases-in-filter-scope", StringComparer.Ordinal), "missing filter-scope warning");
    }

    private static void GateRetainsOracleDiscrepanciesSeparately()
    {
        var baseline = MakeBaseline(
            BaseRecord("check/oracle-new", "pass"),
            BaseRecord("check/oracle-kept", "fail", null, "candidate-diagnostics-match-oracle", "oracle-diagnostics-match-baseline"),
            BaseRecord("check/oracle-resolved", "fail", null, "oracle-diagnostics-match-baseline"));
        var report = Evaluate(
            baseline,
            [
                Current("check/oracle-new", "fail", null, "oracle-diagnostics-match-baseline"),
                Current("check/oracle-kept", "fail", null, "oracle-diagnostics-match-baseline"),
                Current("check/oracle-resolved", "pass"),
            ]);
        AssertTrue(report.Passed, "oracle-only discrepancies must not fail the candidate gate");
        AssertEqual(0, report.CandidateRegressionCount, "candidate regression count");
        AssertEqual(1, report.FixedCaseCount, "candidate fix count");
        AssertSequence(["check/oracle-kept"], report.FixedCases.Select(static item => item.Id), "candidate fixed cases");
        AssertEqual(2, report.OracleDiscrepancies.BaselineCount, "oracle baseline count");
        AssertEqual(2, report.OracleDiscrepancies.CurrentCount, "oracle current count");
        AssertSequence(["check/oracle-new"], report.OracleDiscrepancies.NewlyObserved.Select(static item => item.Id), "newly observed oracle discrepancies");
        AssertSequence(["check/oracle-resolved"], report.OracleDiscrepancies.Resolved.Select(static item => item.Id), "resolved oracle discrepancies");
        AssertSequence(["check/oracle-kept"], report.OracleDiscrepancies.UnchangedIds, "unchanged oracle discrepancies");
    }

    private static void GateFailsOnRunnerIntegrityFailure()
    {
        var baseline = MakeBaseline(BaseRecord("case/integrity", "pass"));
        var report = Evaluate(
            baseline,
            [Current("case/integrity", "fail", null, "expected-diagnostics-baseline-valid")]);
        AssertTrue(!report.Passed, "runner integrity failure must fail the gate");
        AssertEqual(1, report.RunnerIntegrityFailureCount, "runner integrity count");
        AssertSequence(["runner-integrity-failure"], report.ViolationKinds, "violation kinds");
        AssertSequence(["expected-diagnostics-baseline-valid"], report.RunnerIntegrityFailures[0].NewFailedChecks, "runner failed checks");

        var addedReport = Evaluate(
            baseline,
            [
                Current("case/integrity", "pass"),
                Current("case/added-integrity", "fail", null, "expected-diagnostics-baseline-valid"),
            ]);
        AssertTrue(!addedReport.Passed, "runner integrity failure on an added case must fail the gate");
        AssertEqual(1, addedReport.RunnerIntegrityFailureCount, "added-case runner integrity count");
        AssertSequence(["case/added-integrity"], addedReport.RunnerIntegrityFailures.Select(static item => item.Id), "added-case runner integrity id");
    }

    private static void BaselineRoundtripAndBuilder()
    {
        var document = MakeDocument(
            BaseRecord("case/fail", "fail", null, "candidate-diagnostics-match-oracle"),
            BaseRecord("case/skip", "skip", "tsx-not-supported"),
            BaseRecord("case/pass", "pass"));
        var json = JsonSerializer.Serialize(document, JsonIo.Indented);
        var parsed = JsonSerializer.Deserialize<ConformanceBaseline>(json, JsonIo.CaseInsensitiveRead) ??
                     throw new InvalidOperationException("roundtrip baseline deserialized to null");
        var before = BaselineLoader.ValidateAndNormalize(document, "before-roundtrip");
        var after = BaselineLoader.ValidateAndNormalize(parsed, "after-roundtrip");
        AssertEqual(before.Count, after.Count, "roundtrip count");
        foreach (var id in before.Keys.Order(StringComparer.Ordinal))
        {
            AssertOutcomeEqual(before[id], after[id]);
        }

        var results = new ResultsReport
        {
            GeneratedAtUtc = "2026-01-01T00:00:00Z",
            ManifestPath = "benchmarks/conformance/manifest.json",
            ManifestSha256 = "MANIFEST",
            TimeoutMs = 15000,
            Cases =
            [
                MakeCaseResult("case/pass", "case/pass", "pass"),
                MakeCaseResult("case/fail", "case/fail", "fail", failedChecks: ["candidate-diagnostics-match-oracle"]),
                MakeCaseResult("case/skip", "case/skip", "skip", skipCode: "tsx-not-supported"),
            ],
        };
        var built = BaselineBuilder.BuildFromResults(results, "selfcheck-manifest", "built", "MANIFEST", "selfcheck source");
        AssertEqual(2, built.SchemaVersion, "built schema version");
        var builtOutcomes = BaselineLoader.ValidateAndNormalize(built, "built");
        AssertEqual("fail", builtOutcomes["case/fail"].CandidateStatus, "built fail candidate status");
        AssertEqual("skip", builtOutcomes["case/skip"].CandidateStatus, "built skip candidate status");
        AssertEqual("tsx-not-supported", builtOutcomes["case/skip"].SkipCode, "built skip code");

        var filteredResults = new ResultsReport
        {
            GeneratedAtUtc = results.GeneratedAtUtc,
            ManifestPath = results.ManifestPath,
            ManifestSha256 = results.ManifestSha256,
            Filter = "^case/",
            TimeoutMs = results.TimeoutMs,
            Cases = results.Cases,
        };
        AssertThrows<InvalidOperationException>(
            () => BaselineBuilder.BuildFromResults(filteredResults, "selfcheck-manifest", "filtered", "MANIFEST", null),
            "filtered results must not build a pinned baseline");
    }

    private static void ExitCodeMapping()
    {
        var gateFail = MakeBaseline(BaseRecord("case/a", "pass"));
        var failedReport = Evaluate(gateFail, [Current("case/a", "fail", null, "candidate-diagnostics-match-oracle")]);
        var gatePass = MakeBaseline(BaseRecord("case/a", "pass"));
        var passedReport = Evaluate(gatePass, [Current("case/a", "pass")]);

        AssertEqual(1, Program.ResolveRunExitCode(true, failedReport, failOnFailure: false, failedCount: 10), "gate failure exit code");
        AssertEqual(0, Program.ResolveRunExitCode(true, passedReport, failOnFailure: false, failedCount: 10), "passing gate ignores known failures");
        AssertEqual(1, Program.ResolveRunExitCode(true, passedReport, failOnFailure: true, failedCount: 1), "fail-on-failure exit code");
        AssertEqual(0, Program.ResolveRunExitCode(false, null, failOnFailure: false, failedCount: 10), "run without gate exit code");
        AssertEqual(0, Program.ResolveRunExitCode(false, null, failOnFailure: true, failedCount: 0), "clean run exit code");
    }

    private static ConformanceBaseline MakeDocument(params BaselineCaseRecord[] records) => new()
    {
        SchemaVersion = 2,
        Kind = "typescriptcs-conformance-baseline",
        Name = "selfcheck",
        GeneratedAtUtc = "2026-01-01T00:00:00Z",
        ManifestName = "selfcheck-manifest",
        ManifestSha256 = "MANIFEST",
        SourceReport = "selfcheck",
        Cases = records.ToList(),
    };

    private static LoadedConformanceBaseline MakeBaseline(params BaselineCaseRecord[] records)
    {
        var document = MakeDocument(records);
        var outcomes = BaselineLoader.ValidateAndNormalize(document, "selfcheck-baseline");
        return new LoadedConformanceBaseline
        {
            FullPath = "<selfcheck-baseline>",
            Sha256 = "BASELINE-SHA256",
            Document = document,
            SchemaVersion = document.SchemaVersion,
            Outcomes = outcomes,
        };
    }

    private static BaselineCaseRecord BaseRecord(string id, string status, string? skipCode = null, params string[] failedChecks)
    {
        var manifestId = ManifestIdFor(id);
        return BaselineBuilder.ToRecord(OutcomeNormalizer.Normalize(id, manifestId, status, skipCode, failedChecks));
    }

    private static GateCurrentCase Current(string id, string status, string? skipCode = null, params string[] failedChecks)
    {
        var manifestId = ManifestIdFor(id);
        return new GateCurrentCase(
            OutcomeNormalizer.Normalize(id, manifestId, status, skipCode, failedChecks),
            ManifestCluster: null,
            TriageCluster: null);
    }

    private static string ManifestIdFor(string id)
    {
        var paren = id.IndexOf('(', StringComparison.Ordinal);
        return paren < 0 ? id : id[..paren];
    }

    private static RegressionGateReport Evaluate(
        LoadedConformanceBaseline baseline,
        IReadOnlyList<GateCurrentCase> current,
        bool filtered = false,
        params string[] selectedManifestIds)
    {
        var selected = selectedManifestIds.ToHashSet(StringComparer.Ordinal);
        if (!filtered && selected.Count == 0)
        {
            selected = baseline.Outcomes.Values
                .Select(static item => item.ManifestId)
                .Where(static item => item is not null)
                .Select(static item => item!)
                .ToHashSet(StringComparer.Ordinal);
        }

        return RegressionGateEvaluator.Evaluate(
            baseline,
            current,
            filtered,
            filtered ? "selfcheck-filter" : null,
            selected,
            "selfcheck-manifest",
            "MANIFEST",
            "2026-01-01T00:00:00Z");
    }

    private static CaseResult MakeCaseResult(
        string id,
        string manifestId,
        string status,
        string? skipCode = null,
        params string[] failedChecks)
    {
        var checks = new List<CheckResult>();
        if (status != "skip")
        {
            checks.AddRange(failedChecks.Select(static name => new CheckResult { Name = name, Passed = false }));
            if (failedChecks.Length == 0)
            {
                checks.Add(new CheckResult { Name = "candidate-process-completed", Passed = true });
            }
        }

        return new CaseResult
        {
            Id = id,
            ManifestId = manifestId,
            Source = "tests/cases/compiler/selfcheck.ts",
            Suite = "compiler",
            Mode = "check",
            Cluster = "selfcheck",
            Tags = [],
            Status = status,
            Reasons = failedChecks.ToList(),
            Skip = skipCode is null ? null : new SkipReason { Code = skipCode, Detail = "selfcheck" },
            Directives = [],
            UnsupportedDirectives = [],
            Checks = checks,
            Differences = [],
        };
    }

    private static void AssertOutcomeEqual(NormalizedCaseOutcome expected, NormalizedCaseOutcome actual)
    {
        AssertEqual(expected.Id, actual.Id, $"outcome id for {expected.Id}");
        AssertEqual(expected.ManifestId, actual.ManifestId, $"manifestId for {expected.Id}");
        AssertEqual(expected.Status, actual.Status, $"status for {expected.Id}");
        AssertEqual(expected.SkipCode, actual.SkipCode, $"skipCode for {expected.Id}");
        AssertEqual(expected.CandidateStatus, actual.CandidateStatus, $"candidateStatus for {expected.Id}");
        AssertSequence(expected.CandidateFailedChecks, actual.CandidateFailedChecks, $"candidate failed checks for {expected.Id}");
        AssertSequence(expected.OracleDiscrepancyChecks, actual.OracleDiscrepancyChecks, $"oracle checks for {expected.Id}");
        AssertSequence(expected.RunnerFailedChecks, actual.RunnerFailedChecks, $"runner checks for {expected.Id}");
        AssertSequence(expected.FailedChecks, actual.FailedChecks, $"failed checks for {expected.Id}");
    }

    private static void AssertEqual<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{what}: expected '{expected}', got '{actual}'");
        }
    }

    private static void AssertSequence<T>(IEnumerable<T> expected, IEnumerable<T> actual, string what)
    {
        var expectedList = expected.ToList();
        var actualList = actual.ToList();
        if (!expectedList.SequenceEqual(actualList))
        {
            throw new InvalidOperationException(
                $"{what}: expected [{string.Join(", ", expectedList)}], got [{string.Join(", ", actualList)}]");
        }
    }

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void AssertThrows<TException>(Action action, string what)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException($"{what}: expected {typeof(TException).Name}");
    }
}
