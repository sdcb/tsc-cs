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
            ("normalizer-reclassifies-oracle-process-failure-comparisons", NormalizerReclassifiesOracleProcessFailure),
            ("normalizer-attributes-invalid-oracle-exit-to-oracle", NormalizerAttributesInvalidOracleExit),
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
            ("gate-keeps-oracle-failures-out-of-candidate-regressions", GateKeepsOracleFailuresOutOfCandidateRegressions),
            ("baseline-builder-and-json-roundtrip-are-stable", BaselineRoundtripAndBuilder),
            ("run-exit-code-mapping-is-explicit", ExitCodeMapping),
            ("exit-code-contract-covers-message-warning-and-noemit-grid", ExitCodeContractCoversDiagnosticSeverities),
            ("option-catalog-expands-jsx-variations-and-preserves-string-values", OptionCatalogExpandsJsxAndStrings),
            ("option-catalog-normalizes-rooted-directory-directives", OptionCatalogNormalizesRootedDirectories),
            ("option-catalog-rejects-variation-count-overflow", OptionCatalogRejectsVariationOverflow),
            ("unit-materialization-supports-tsx-modern-modules-and-json-roots", UnitMaterializationSupportsNewExtensions),
            ("pre-execution-skips-allow-tsx-and-reject-unsafe-layouts", PreExecutionSkipsAllowTsx),
            ("expected-diagnostics-ignore-squiggle-duplicate-lines", ExpectedDiagnosticsIgnoreSquiggleDuplicates),
            ("expected-diagnostics-normalize-virtual-root-paths", ExpectedDiagnosticsNormalizeVirtualRootPaths),
            ("expected-diagnostics-keep-unrelated-root-path-forms", ExpectedDiagnosticsKeepUnrelatedRootPathForms),
            ("map-baseline-loader-parses-multiple-map-sections", MapBaselineLoaderParsesSections),
            ("emit-baseline-loader-parses-glued-declaration-map-headers", EmitBaselineLoaderParsesGluedHeaders),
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

    private static void NormalizerReclassifiesOracleProcessFailure()
    {
        var outcome = OutcomeNormalizer.Normalize(
            "case/oracle-timeout",
            "case/oracle-timeout",
            "fail",
            skipCode: null,
            [
                "oracle-process-completed",
                "oracle-diagnostics-match-baseline",
                "oracle-exit-code-consistent",
                "oracle-emissions-match-baseline",
                "candidate-diagnostics-match-oracle",
                "candidate-exit-code-matches-oracle",
                "candidate-emissions-match-oracle",
                "candidate-output-matches-oracle",
            ]);
        AssertEqual("pass", outcome.CandidateStatus, "oracle failure candidate status");
        AssertSequence([], outcome.CandidateFailedChecks, "oracle failure candidate failures");
        AssertSequence(
            [
                "candidate-diagnostics-match-oracle",
                "candidate-emissions-match-oracle",
                "candidate-exit-code-matches-oracle",
                "candidate-output-matches-oracle",
            ],
            outcome.RunnerFailedChecks,
            "oracle failure runner failures");
        AssertSequence(
            [
                "oracle-diagnostics-match-baseline",
                "oracle-emissions-match-baseline",
                "oracle-exit-code-consistent",
                "oracle-process-completed",
            ],
            outcome.OracleDiscrepancyChecks,
            "oracle failure discrepancies");

        var bothFailed = OutcomeNormalizer.Normalize(
            "case/both-failed",
            "case/both-failed",
            "fail",
            skipCode: null,
            ["oracle-process-completed", "candidate-process-completed", "candidate-diagnostics-match-oracle"]);
        AssertEqual("fail", bothFailed.CandidateStatus, "both processes failed candidate status");
        AssertSequence(
            ["candidate-diagnostics-match-oracle", "candidate-process-completed"],
            bothFailed.CandidateFailedChecks,
            "both processes failed candidate checks");
        AssertSequence([], bothFailed.RunnerFailedChecks, "both processes failed runner checks");
    }

    private static void NormalizerAttributesInvalidOracleExit()
    {
        var oracleInvalid = OutcomeNormalizer.Normalize(
            "case/oracle-exit",
            "case/oracle-exit",
            "fail",
            skipCode: null,
            ["oracle-exit-code-consistent", "candidate-exit-code-matches-oracle"]);
        AssertEqual("pass", oracleInvalid.CandidateStatus, "invalid oracle exit candidate status");
        AssertSequence([], oracleInvalid.CandidateFailedChecks, "invalid oracle exit candidate failures");
        AssertSequence(
            ["candidate-exit-code-matches-oracle", "oracle-exit-code-consistent"],
            oracleInvalid.OracleDiscrepancyChecks,
            "invalid oracle exit discrepancies");

        var candidateInvalid = OutcomeNormalizer.Normalize(
            "case/candidate-exit",
            "case/candidate-exit",
            "fail",
            skipCode: null,
            ["oracle-exit-code-consistent", "candidate-exit-code-consistent", "candidate-exit-code-matches-oracle"]);
        AssertEqual("fail", candidateInvalid.CandidateStatus, "invalid candidate exit candidate status");
        AssertSequence(
            ["candidate-exit-code-consistent", "candidate-exit-code-matches-oracle"],
            candidateInvalid.CandidateFailedChecks,
            "invalid candidate exit candidate failures");
        AssertSequence(
            ["oracle-exit-code-consistent"],
            candidateInvalid.OracleDiscrepancyChecks,
            "invalid candidate exit oracle discrepancies");

        var oracleStderr = OutcomeNormalizer.Normalize(
            "case/oracle-stderr",
            "case/oracle-stderr",
            "fail",
            skipCode: null,
            [
                "oracle-exit-code-consistent",
                "candidate-exit-code-matches-oracle",
                "candidate-output-matches-oracle",
            ]);
        AssertEqual("pass", oracleStderr.CandidateStatus, "invalid oracle stderr candidate status");
        AssertSequence([], oracleStderr.CandidateFailedChecks, "invalid oracle stderr candidate failures");
        AssertSequence(
            [
                "candidate-exit-code-matches-oracle",
                "candidate-output-matches-oracle",
                "oracle-exit-code-consistent",
            ],
            oracleStderr.OracleDiscrepancyChecks,
            "invalid oracle stderr discrepancies");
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

    private static void GateKeepsOracleFailuresOutOfCandidateRegressions()
    {
        var timeoutBaseline = MakeBaseline(
            BaseRecord("case/oracle-timeout", "pass"),
            BaseRecord("case/clean", "pass"));
        var timeoutReport = Evaluate(
            timeoutBaseline,
            [
                Current(
                    "case/oracle-timeout",
                    "fail",
                    null,
                    "oracle-process-completed",
                    "oracle-diagnostics-match-baseline",
                    "oracle-exit-code-consistent",
                    "oracle-emissions-match-baseline",
                    "candidate-diagnostics-match-oracle",
                    "candidate-exit-code-matches-oracle",
                    "candidate-emissions-match-oracle",
                    "candidate-output-matches-oracle"),
                Current("case/clean", "pass"),
            ]);
        AssertTrue(!timeoutReport.Passed, "oracle timeout must fail closed as runner integrity");
        AssertEqual(0, timeoutReport.CandidateRegressionCount, "oracle timeout candidate regression count");
        AssertEqual(1, timeoutReport.RunnerIntegrityFailureCount, "oracle timeout runner integrity count");
        AssertSequence(["runner-integrity-failure"], timeoutReport.ViolationKinds, "oracle timeout violation kinds");

        var exitBaseline = MakeBaseline(BaseRecord("case/oracle-exit", "pass"));
        var exitReport = Evaluate(
            exitBaseline,
            [
                Current(
                    "case/oracle-exit",
                    "fail",
                    null,
                    "oracle-exit-code-consistent",
                    "candidate-exit-code-matches-oracle"),
            ]);
        AssertEqual(0, exitReport.CandidateRegressionCount, "invalid oracle exit candidate regression count");
        AssertEqual(0, exitReport.RunnerIntegrityFailureCount, "invalid oracle exit runner integrity count");
        AssertSequence(
            ["case/oracle-exit"],
            exitReport.OracleDiscrepancies.NewlyObserved.Select(static item => item.Id),
            "invalid oracle exit discrepancy");

        var stderrBaseline = MakeBaseline(BaseRecord("case/oracle-stderr", "pass"));
        var stderrReport = Evaluate(
            stderrBaseline,
            [
                Current(
                    "case/oracle-stderr",
                    "fail",
                    null,
                    "oracle-exit-code-consistent",
                    "candidate-exit-code-matches-oracle",
                    "candidate-output-matches-oracle"),
            ]);
        AssertEqual(0, stderrReport.CandidateRegressionCount, "invalid oracle stderr candidate regression count");
        AssertEqual(0, stderrReport.RunnerIntegrityFailureCount, "invalid oracle stderr runner integrity count");
        AssertSequence(
            ["case/oracle-stderr"],
            stderrReport.OracleDiscrepancies.NewlyObserved.Select(static item => item.Id),
            "invalid oracle stderr discrepancy");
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

    private static void ExitCodeContractCoversDiagnosticSeverities()
    {
        var cases = new (int ExpectedDiagnostics, bool EffectiveNoEmit, bool NoEmitOnError, int[] Expected)[]
        {
            (0, false, false, [0]),
            (0, true, true, [0]),
            (1, false, false, [1, 2]),
            (1, false, true, [1]),
            (1, true, false, [2]),
            (1, true, true, [2]),
        };

        foreach (var testCase in cases)
        {
            AssertSequence(
                testCase.Expected,
                ConformanceRunner.GetAllowedOracleExitCodes(
                    testCase.ExpectedDiagnostics,
                    testCase.EffectiveNoEmit,
                    testCase.NoEmitOnError),
                $"exit codes for diagnostics={testCase.ExpectedDiagnostics}, " +
                $"noEmit={testCase.EffectiveNoEmit}, noEmitOnError={testCase.NoEmitOnError}");
        }

        var parsedMessage = DiagnosticTextParser.ParseExpected(
            "main.ts(1,1): message TS1450: Dynamic import.\n");
        var parsedWarning = DiagnosticTextParser.ParseExpected(
            "main.ts(1,1): warning TS9000: Warning only.\n");
        AssertEqual(1, parsedMessage.Diagnostics.Count, "message diagnostic count");
        AssertEqual(1, parsedWarning.Diagnostics.Count, "warning diagnostic count");
        AssertSequence(
            [2],
            ConformanceRunner.GetAllowedOracleExitCodes(parsedMessage.Diagnostics.Count, effectiveNoEmit: true, noEmitOnError: false),
            "message noEmit exit code");
        AssertSequence(
            [1, 2],
            ConformanceRunner.GetAllowedOracleExitCodes(parsedWarning.Diagnostics.Count, effectiveNoEmit: false, noEmitOnError: false),
            "warning emit exit codes");
    }

    private static void OptionCatalogExpandsJsxAndStrings()
    {
        var variation = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["jsx"] = "preserve, react, react-jsx, react-jsxdev",
            },
            [new ParsedTestUnit { Name = "file.tsx", Content = "const el = <div />;\n" }]);
        var expanded = OptionCatalog.Expand(variation);
        AssertTrue(expanded.GlobalSkip is null, "jsx variation should expand");
        AssertEqual(4, expanded.Configurations.Count, "jsx variation count");
        AssertSequence(
            ["jsx=preserve", "jsx=react", "jsx=react-jsx", "jsx=react-jsxdev"],
            expanded.Configurations.Select(static configuration => configuration.Name),
            "jsx variation names");
        foreach (var configuration in expanded.Configurations)
        {
            AssertTrue(OptionCatalog.ValidateForOracle(configuration.Values) is null, "known jsx mode should be oracle-valid");
        }

        var settings = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["jsx"] = "react",
                ["jsxfactory"] = "MyLib.createElement",
                ["jsxfragmentfactory"] = "Frag",
                ["jsximportsource"] = "@emotion/react",
                ["reactnamespace"] = "myReactLib",
                ["sourceroot"] = "LocalRoot",
                ["maproot"] = "/maps",
            },
            [new ParsedTestUnit { Name = "file.tsx", Content = "const el = <div />;\n" }]);
        var strings = OptionCatalog.Expand(settings);
        AssertTrue(strings.GlobalSkip is null, "jsx string options should expand");
        var values = strings.Configurations.Single().Values;
        AssertEqual("MyLib.createElement", values["jsxfactory"], "jsxFactory case");
        AssertEqual("Frag", values["jsxfragmentfactory"], "jsxFragmentFactory case");
        AssertEqual("@emotion/react", values["jsximportsource"], "jsxImportSource case");
        AssertEqual("myReactLib", values["reactnamespace"], "reactNamespace case");
        AssertEqual("LocalRoot", values["sourceroot"], "sourceRoot case");
        AssertEqual("/maps", values["maproot"], "mapRoot case");
        AssertEqual("jsxFactory", OptionCatalog.ToTsConfigName("jsxfactory"), "jsxFactory tsconfig name");
        AssertEqual("reactNamespace", OptionCatalog.ToTsConfigName("reactnamespace"), "reactNamespace tsconfig name");
        AssertEqual("sourceRoot", OptionCatalog.ToTsConfigName("sourceroot"), "sourceRoot tsconfig name");
        AssertEqual("mapRoot", OptionCatalog.ToTsConfigName("maproot"), "mapRoot tsconfig name");

        var unknown = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["jsx"] = "custom" },
            [new ParsedTestUnit { Name = "file.tsx", Content = "" }]);
        var unknownExpansion = OptionCatalog.Expand(unknown);
        AssertTrue(unknownExpansion.GlobalSkip is null, "unknown jsx mode should reach oracle validation");
        var unknownSkip = OptionCatalog.ValidateForOracle(unknownExpansion.Configurations.Single().Values);
        AssertEqual("unsupported-oracle-option-value", unknownSkip?.Code, "unknown jsx skip code");

        var emptyFactory = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["jsxfactory"] = "   " },
            [new ParsedTestUnit { Name = "file.tsx", Content = "" }]);
        var emptyExpansion = OptionCatalog.Expand(emptyFactory);
        AssertEqual("invalid-directive-value", emptyExpansion.GlobalSkip?.Code, "empty jsxFactory skip code");
    }

    private static void OptionCatalogNormalizesRootedDirectories()
    {
        var rooted = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["outdir"] = "/pkg/dist",
                ["rootdir"] = "/pkg/src",
                ["declarationdir"] = "/pkg/types/",
            },
            [new ParsedTestUnit { Name = "/pkg/src/index.ts", Content = "export const x = 1;\n" }]);
        var rootedExpansion = OptionCatalog.Expand(rooted);
        AssertTrue(rootedExpansion.GlobalSkip is null, "rooted directory directives should be accepted");
        var rootedValues = rootedExpansion.Configurations.Single().Values;
        AssertEqual("pkg/dist", rootedValues["outdir"], "rooted outDir");
        AssertEqual("pkg/src", rootedValues["rootdir"], "rooted rootDir");
        AssertEqual("pkg/types", rootedValues["declarationdir"], "rooted declarationDir");

        var relative = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["outdir"] = "./out/",
                ["rootdir"] = ".",
                ["declarationdir"] = "./types",
            },
            [new ParsedTestUnit { Name = "src/index.ts", Content = "export const x = 1;\n" }]);
        var relativeExpansion = OptionCatalog.Expand(relative);
        AssertTrue(relativeExpansion.GlobalSkip is null, "relative directory directives should be accepted");
        var relativeValues = relativeExpansion.Configurations.Single().Values;
        AssertEqual("out", relativeValues["outdir"], "normalized relative outDir");
        AssertEqual(".", relativeValues["rootdir"], "current-directory rootDir");
        AssertEqual("types", relativeValues["declarationdir"], "normalized relative declarationDir");

        string[] badPaths = ["/", "///", "/.", "//server/share", "C:/out", "/../out", "../out", "/CON", "bad?"];
        string[] directives = ["outdir", "rootdir", "declarationdir"];
        foreach (var directive in directives)
        {
            foreach (var badPath in badPaths)
            {
                var container = MakeParsedContainer(
                    new Dictionary<string, string>(StringComparer.Ordinal) { [directive] = badPath },
                    [new ParsedTestUnit { Name = "index.ts", Content = "export const x = 1;\n" }]);
                var expansion = OptionCatalog.Expand(container);
                AssertEqual(
                    "unsafe-or-unsupported-path-directive",
                    expansion.GlobalSkip?.Code,
                    $"unsafe directory directive @{directive}: {badPath}");
            }
        }
    }

    private static void OptionCatalogRejectsVariationOverflow()
    {
        var booleanVaryOptions = OptionCatalog.All
            .Where(static spec => spec.Kind == OptionValueKind.Boolean && spec.Vary)
            .ToArray();
        AssertTrue(booleanVaryOptions.Length >= 31, "catalog needs at least 31 varying boolean options");

        var sixteenExpansion = OptionCatalog.Expand(MakeVaryingBooleanContainer(booleanVaryOptions.Take(4)));
        AssertTrue(sixteenExpansion.GlobalSkip is null, "16 variations should expand");
        AssertEqual(16, sixteenExpansion.Configurations.Count, "16 variation configurations");

        var thirtyTwoExpansion = OptionCatalog.Expand(MakeVaryingBooleanContainer(booleanVaryOptions.Take(5)));
        AssertEqual("too-many-variations", thirtyTwoExpansion.GlobalSkip?.Code, "32 variations must be rejected");
        AssertEqual(0, thirtyTwoExpansion.Configurations.Count, "rejected 32 variations must not expand");

        var overflowExpansion = OptionCatalog.Expand(MakeVaryingBooleanContainer(booleanVaryOptions.Take(31)));
        AssertEqual(
            "too-many-variations",
            overflowExpansion.GlobalSkip?.Code,
            "31 boolean factors must reject without 32-bit overflow");
        AssertEqual(0, overflowExpansion.Configurations.Count, "overflowing variations must not expand");
    }

    private static void UnitMaterializationSupportsNewExtensions()
    {
        foreach (var path in new[] { "index.ts", "index.tsx", "index.mts", "index.cts", "index.d.ts", "index.d.mts", "index.d.cts", "node_modules/pkg/package.json" })
        {
            AssertTrue(ConformanceRunner.IsSupportedUnitPath(path), $"supported unit: {path}");
            AssertTrue(ConformanceRunner.TryNormalizeUnitPath(path) == path, $"normalized unit: {path}");
        }

        foreach (var path in new[] { "index.js", "index.jsx", "style.css", "" })
        {
            AssertTrue(!ConformanceRunner.IsSupportedUnitPath(path), $"unsupported unit: {path}");
        }

        foreach (var (rawPath, expectedPath) in new[]
        {
            ("/index.ts", "index.ts"),
            ("/a.ts", "a.ts"),
            ("/node_modules/pkg/package.json", "node_modules/pkg/package.json"),
            ("/src/bar.cts", "src/bar.cts"),
            (" /src/./bar.cts ", "src/bar.cts"),
            ("/src\\bar.cts", "src/bar.cts"),
        })
        {
            AssertEqual(expectedPath, ConformanceRunner.TryNormalizeUnitPath(rawPath), $"rooted unit normalized: {rawPath}");
        }

        foreach (var path in new[]
        {
            "../index.ts",
            "/../index.ts",
            "/src/../../index.ts",
            "//server/share/a.ts",
            "///index.ts",
            "C:/index.ts",
            "C:\\index.ts",
            "/C:/index.ts",
            "\\index.ts",
            "\\\\server\\share\\a.ts",
            "/",
            "//",
            "/.",
            "/CON.ts",
            "/aux/index.ts",
            "/NUL.txt",
            "/COM1.ts",
            "/LPT9.log",
            "/bad?.ts",
            "/bad:name.ts",
            "/bad /index.ts",
            "/bad./index.ts",
            "CON.ts",
            "bad?.ts",
            ".",
        })
        {
            AssertTrue(ConformanceRunner.TryNormalizeUnitPath(path) is null, $"unsafe unit rejected: {path}");
        }

        AssertTrue(ConformanceRunner.IsDeclarationUnitPath("types.d.ts"), ".d.ts declaration");
        AssertTrue(ConformanceRunner.IsDeclarationUnitPath("types.d.mts"), ".d.mts declaration");
        AssertTrue(ConformanceRunner.IsDeclarationUnitPath("types.d.cts"), ".d.cts declaration");
        AssertTrue(!ConformanceRunner.IsDeclarationUnitPath("index.tsx"), "tsx is not a declaration");

        var jsonLast = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal),
            [
                new ParsedTestUnit { Name = "index.ts", Content = "export const x = 1;\n" },
                new ParsedTestUnit { Name = "index.mts", Content = "export const y = 2;\n" },
                new ParsedTestUnit { Name = "index.cts", Content = "export const z = 3;\n" },
                new ParsedTestUnit { Name = "package.json", Content = "{}" },
            ]);
        AssertSequence(
            ["index.ts", "index.mts", "index.cts"],
            ConformanceRunner.SelectRootUnitPaths(jsonLast),
            "json unit excluded from roots");

        var noImplicitReferences = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["noimplicitreferences"] = "true" },
            [
                new ParsedTestUnit { Name = "dep.ts", Content = "export const dep = 1;\n" },
                new ParsedTestUnit { Name = "package.json", Content = "{}" },
                new ParsedTestUnit { Name = "main.ts", Content = "import { dep } from './dep';\n" },
            ]);
        AssertSequence(["main.ts"], ConformanceRunner.SelectRootUnitPaths(noImplicitReferences), "noImplicitReferences root selection");

        var requireLast = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal),
            [
                new ParsedTestUnit { Name = "dep.ts", Content = "export const dep = 1;\n" },
                new ParsedTestUnit { Name = "main.ts", Content = "const dep = require('./dep');\n" },
            ]);
        AssertSequence(["main.ts"], ConformanceRunner.SelectRootUnitPaths(requireLast), "require root selection");

        var trailingJsonNoImplicitReferences = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["noimplicitreferences"] = "true" },
            [
                new ParsedTestUnit { Name = "dep.ts", Content = "export const dep = 1;\n" },
                new ParsedTestUnit { Name = "main.ts", Content = "import { dep } from './dep';\n" },
                new ParsedTestUnit { Name = "package.json", Content = "{\"name\":\"probe\"}\n" },
            ]);
        AssertSequence(
            ["main.ts"],
            ConformanceRunner.SelectRootUnitPaths(trailingJsonNoImplicitReferences),
            "trailing JSON noImplicitReferences root selection");

        var trailingJsonRequire = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal),
            [
                new ParsedTestUnit { Name = "dep.ts", Content = "export const dep = 1;\n" },
                new ParsedTestUnit { Name = "main.ts", Content = "const dep = require('./dep');\n" },
                new ParsedTestUnit { Name = "package.json", Content = "{\"name\":\"probe\"}\n" },
            ]);
        AssertSequence(
            ["main.ts"],
            ConformanceRunner.SelectRootUnitPaths(trailingJsonRequire),
            "trailing JSON require root selection");

        var trailingJsonReference = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal),
            [
                new ParsedTestUnit { Name = "dep.ts", Content = "export const dep = 1;\n" },
                new ParsedTestUnit { Name = "main.ts", Content = "/// <reference path=\"./dep.ts\" />\n" },
                new ParsedTestUnit { Name = "package.json", Content = "{\"name\":\"probe\"}\n" },
            ]);
        AssertSequence(
            ["main.ts"],
            ConformanceRunner.SelectRootUnitPaths(trailingJsonReference),
            "trailing JSON reference-path root selection");
    }

    private static void PreExecutionSkipsAllowTsx()
    {
        var tsx = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal),
            [new ParsedTestUnit { Name = "file.tsx", Content = "const el = <div />;\n" }]);
        AssertTrue(ConformanceRunner.GetPreExecutionSkip(tsx, "case.tsx") is null, "tsx should no longer be pre-skipped");

        var rootedLayout = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal),
            [
                new ParsedTestUnit { Name = "/node_modules/pkg/package.json", Content = "{}\n" },
                new ParsedTestUnit { Name = "/src/bar.cts", Content = "export const value = 1;\n" },
                new ParsedTestUnit { Name = "/index.ts", Content = "import './src/bar.cjs';\n" },
            ]);
        AssertTrue(ConformanceRunner.GetPreExecutionSkip(rootedLayout, "case.ts") is null, "rooted units map into project root");

        var unsafeUnit = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal),
            [new ParsedTestUnit { Name = "/../index.ts", Content = "export const x = 1;\n" }]);
        AssertEqual("unsafe-or-unsupported-unit-path", ConformanceRunner.GetPreExecutionSkip(unsafeUnit, "case.ts")?.Code, "unsafe rooted unit skip");

        var duplicateRootedUnit = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal),
            [
                new ParsedTestUnit { Name = "index.ts", Content = "export const x = 1;\n" },
                new ParsedTestUnit { Name = "/index.ts", Content = "export const y = 2;\n" },
            ]);
        AssertEqual("duplicate-unit-name", ConformanceRunner.GetPreExecutionSkip(duplicateRootedUnit, "case.ts")?.Code, "duplicate rooted unit skip");

        var embeddedTsconfig = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal),
            [new ParsedTestUnit { Name = "/tsconfig.json", Content = "{}\n" }]);
        AssertEqual("embedded-tsconfig-fixture", ConformanceRunner.GetPreExecutionSkip(embeddedTsconfig, "case.ts")?.Code, "embedded tsconfig skip");

        var customLib = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal),
            [new ParsedTestUnit { Name = "/index.ts", Content = "/// <reference path=\"/.lib/lib.d.ts\" />\n" }]);
        AssertEqual("custom-lib-fixture", ConformanceRunner.GetPreExecutionSkip(customLib, "case.ts")?.Code, "custom lib skip");

        var currentDirectory = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal),
            [new ParsedTestUnit { Name = "/index.ts", Content = "export const x = 1;\n" }],
            [new RawDirective(1, "currentdirectory", "/")]);
        AssertEqual("unsupported-current-directory", ConformanceRunner.GetPreExecutionSkip(currentDirectory, "case.ts")?.Code, "currentDirectory skip");

        var jsonOnly = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal),
            [new ParsedTestUnit { Name = "package.json", Content = "{}" }]);
        AssertEqual("no-source-units", ConformanceRunner.GetPreExecutionSkip(jsonOnly, "case.ts")?.Code, "json-only skip");

        var scriptUnit = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal),
            [new ParsedTestUnit { Name = "file.js", Content = "module.exports = {};\n" }]);
        AssertEqual("unsupported-source-extension", ConformanceRunner.GetPreExecutionSkip(scriptUnit, "case.ts")?.Code, "js unit skip");

        var rootedScriptUnit = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal),
            [new ParsedTestUnit { Name = "/file.js", Content = "module.exports = {};\n" }]);
        AssertEqual("unsupported-source-extension", ConformanceRunner.GetPreExecutionSkip(rootedScriptUnit, "case.ts")?.Code, "rooted js unit skip");

        var outDirCollision = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["outdir"] = "out" },
            [new ParsedTestUnit { Name = "out/index.ts", Content = "export const x = 1;\n" }]);
        AssertEqual("unit-collides-with-output-directory", ConformanceRunner.GetPreExecutionSkip(outDirCollision, "case.ts")?.Code, "outDir collision skip");

        var rootedOutDirCollision = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["outdir"] = "out" },
            [new ParsedTestUnit { Name = "/out/index.ts", Content = "export const x = 1;\n" }]);
        AssertEqual("unit-collides-with-output-directory", ConformanceRunner.GetPreExecutionSkip(rootedOutDirCollision, "case.ts")?.Code, "rooted outDir collision skip");

        var declarationDirCollision = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["declarationdir"] = "types", ["declaration"] = "true" },
            [new ParsedTestUnit { Name = "types/index.d.ts", Content = "export declare const x: number;\n" }]);
        AssertEqual("unit-collides-with-output-directory", ConformanceRunner.GetPreExecutionSkip(declarationDirCollision, "case.ts")?.Code, "declarationDir collision skip");

        var declarationCollision = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["declaration"] = "true" },
            [
                new ParsedTestUnit { Name = "index.tsx", Content = "export const x = 1;\n" },
                new ParsedTestUnit { Name = "index.d.ts", Content = "export declare const x: number;\n" },
            ]);
        AssertEqual("unit-collides-with-emitted-output", ConformanceRunner.GetPreExecutionSkip(declarationCollision, "case.tsx")?.Code, "emitted declaration collision skip");

        var noDeclarationCollision = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal),
            [
                new ParsedTestUnit { Name = "index.ts", Content = "export const x = 1;\n" },
                new ParsedTestUnit { Name = "index.d.ts", Content = "export declare const x: number;\n" },
            ]);
        AssertTrue(ConformanceRunner.GetPreExecutionSkip(noDeclarationCollision, "case.ts") is null, "no-declaration layout should not collide");

        AssertTrue(
            ConformanceRunner.GetPreExecutionSkip(declarationCollision, "case.tsx", "check") is null,
            "check mode should bypass collision pre-skip because it forces noEmit");

        var explicitNoEmitCollision = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["declaration"] = "true", ["noemit"] = "true" },
            [
                new ParsedTestUnit { Name = "index.tsx", Content = "export const x = 1;\n" },
                new ParsedTestUnit { Name = "index.d.ts", Content = "export declare const x: number;\n" },
            ]);
        AssertTrue(
            ConformanceRunner.GetPreExecutionSkip(explicitNoEmitCollision, "case.tsx") is null,
            "explicit noEmit should bypass collision pre-skip");
        AssertEqual(
            "unit-collides-with-emitted-output",
            ConformanceRunner.GetPreExecutionSkip(
                explicitNoEmitCollision,
                "case.tsx",
                "official",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["declaration"] = "true", ["noemit"] = "false" })?.Code,
            "per-configuration noEmit=false must still skip emitting collision");

        var checkModeOutDirCollision = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal) { ["outdir"] = "out" },
            [new ParsedTestUnit { Name = "out/index.ts", Content = "export const x = 1;\n" }]);
        AssertTrue(
            ConformanceRunner.GetPreExecutionSkip(checkModeOutDirCollision, "case.ts", "check") is null,
            "check mode should bypass outDir collision pre-skip");

        var noEmitDeclarationDirCollision = MakeParsedContainer(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["declarationdir"] = "types",
                ["declaration"] = "true",
                ["noemit"] = "true",
            },
            [new ParsedTestUnit { Name = "types/index.d.ts", Content = "export declare const x: number;\n" }]);
        AssertTrue(
            ConformanceRunner.GetPreExecutionSkip(noEmitDeclarationDirCollision, "case.ts") is null,
            "noEmit should bypass declarationDir collision pre-skip");
    }

    private static void ExpectedDiagnosticsIgnoreSquiggleDuplicates()
    {
        const string baseline = "error TS5069: Option 'declarationMap' cannot be specified without specifying option 'declaration' or option 'composite'.\n\n\n!!! error TS5069: Option 'declarationMap' cannot be specified without specifying option 'declaration' or option 'composite'.\n==== declarationMapsWithoutDeclaration.ts (0 errors) ====\n    const x = 1;\n";
        var parsed = DiagnosticTextParser.ParseExpected(baseline);
        AssertEqual(1, parsed.Diagnostics.Count, "global diagnostic count");
        AssertEqual("Option 'declarationMap' cannot be specified without specifying option 'declaration' or option 'composite'.", parsed.Diagnostics[0].Message, "global diagnostic message");
        AssertSequence([], parsed.UnparsedOutput, "squiggle duplicate lines must not be unparsed");

        const string continued = "error TS6046: Argument for option '--target' must be one of the following values.\n  'es5'\n\n!!! error TS6046: duplicate\n==== a.ts (0 errors) ====\n";
        var parsedContinued = DiagnosticTextParser.ParseExpected(continued);
        AssertEqual(1, parsedContinued.Diagnostics.Count, "continued global diagnostic count");
        AssertSequence([], parsedContinued.UnparsedOutput, "continued global diagnostic unparsed");
        AssertTrue(parsedContinued.Diagnostics[0].Message.Contains("'es5'", StringComparison.Ordinal), "continuation retained");
    }

    private static void ExpectedDiagnosticsNormalizeVirtualRootPaths()
    {
        const string baseline =
            "/a.ts(2,1): error TS2456: Type alias 'A' circularly references itself.\n" +
            "/node_modules/pkg/index.d.ts(3,4): warning TS9000: package declaration.\n" +
            "/src/bar.cts(4,5): message TS9001: nested source.\n";
        var expected = DiagnosticTextParser.ParseExpected(baseline);
        AssertSequence(["a.ts", "node_modules/pkg/index.d.ts", "src/bar.cts"], expected.Diagnostics.Select(static item => item.File), "virtual-root baseline paths");
        AssertEqual(
            "a.ts(2,1): error TS2456: Type alias 'A' circularly references itself.",
            expected.Diagnostics[0].ToDisplayString(),
            "virtual-root diagnostic display identity");

        var projectDirectory = Path.Combine(Path.GetTempPath(), "typescriptcs-conformance-selfcheck", "materialized-project");
        var oracleOutput =
            $"{projectDirectory}\\a.ts(2,1): error TS2456: Type alias 'A' circularly references itself.\n" +
            $"{projectDirectory}/node_modules/pkg/index.d.ts(3,4): warning TS9000: package declaration.\n" +
            $"{projectDirectory}\\src\\bar.cts(4,5): message TS9001: nested source.\n";
        var oracle = DiagnosticTextParser.ParseProcessOutput(oracleOutput, string.Empty, projectDirectory);
        AssertSequence([], expected.UnparsedOutput, "virtual-root baseline unparsed output");
        AssertTrue(
            DiagnosticTextParser.SequencesEqual(expected.Diagnostics, oracle.Diagnostics),
            "virtual-root diagnostics match materialized oracle diagnostics");

        var dotRelative = DiagnosticTextParser.ParseExpected("./a.ts(2,1): error TS2456: message.\n");
        AssertEqual("a.ts", dotRelative.Diagnostics.Single().File, "existing dot-relative baseline normalization preserved");
        var literalRootedProcess = DiagnosticTextParser.ParseProcessOutput(
            "/a.ts(2,1): error TS2456: message.\n",
            string.Empty,
            projectDirectory);
        AssertEqual("/a.ts", literalRootedProcess.Diagnostics.Single().File, "process diagnostic paths are not virtual-root normalized");

        var lowerCase = DiagnosticTextParser.ParseExpected("/a.ts(2,1): error TS2456: message.\n");
        var upperCase = DiagnosticTextParser.ParseExpected("/A.ts(2,1): error TS2456: message.\n");
        var rootOnly = DiagnosticTextParser.ParseExpected("a.ts(2,1): error TS2456: message.\n");
        var subdirectory = DiagnosticTextParser.ParseExpected("/src/a.ts(2,1): error TS2456: message.\n");
        var otherRoot = DiagnosticTextParser.ParseExpected("/project/a.ts(2,1): error TS2456: message.\n");
        AssertTrue(!DiagnosticTextParser.SequencesEqual(lowerCase.Diagnostics, upperCase.Diagnostics), "case differences preserved");
        AssertTrue(DiagnosticTextParser.SequencesEqual(lowerCase.Diagnostics, rootOnly.Diagnostics), "project-root match expected");
        AssertTrue(!DiagnosticTextParser.SequencesEqual(lowerCase.Diagnostics, subdirectory.Diagnostics), "subdirectories preserved");
        AssertTrue(!DiagnosticTextParser.SequencesEqual(otherRoot.Diagnostics, rootOnly.Diagnostics), "different project roots preserved");
    }

    private static void ExpectedDiagnosticsKeepUnrelatedRootPathForms()
    {
        foreach (var (rawPath, expectedPath) in new[]
        {
            ("//server/share/a.ts", "//server/share/a.ts"),
            ("///a.ts", "///a.ts"),
            ("/../a.ts", "/../a.ts"),
            ("/src/../../a.ts", "/src/../../a.ts"),
            ("/C:/a.ts", "/C:/a.ts"),
            ("\\a.ts", "/a.ts"),
            ("\\\\server\\share\\a.ts", "//server/share/a.ts"),
            ("/a//b.ts", "/a//b.ts"),
            ("/a/", "/a/"),
            ("/", "/"),
            ("/.", "/."),
        })
        {
            var parsed = DiagnosticTextParser.ParseExpected($"{rawPath}(2,1): error TS2456: message.\n");
            AssertEqual(expectedPath, parsed.Diagnostics.Single().File, $"unrelated root path preserved: {rawPath}");
        }

        var rootedServer = DiagnosticTextParser.ParseExpected("//server/share/a.ts(2,1): error TS2456: message.\n");
        var relativeServer = DiagnosticTextParser.ParseExpected("server/share/a.ts(2,1): error TS2456: message.\n");
        AssertTrue(!DiagnosticTextParser.SequencesEqual(rootedServer.Diagnostics, relativeServer.Diagnostics), "UNC path not collapsed");
    }

    private static void MapBaselineLoaderParsesSections()
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-conformance-selfcheck", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "case.js.map");
            File.WriteAllText(
                path,
                "//// [a.js.map]\n{\"version\":3,\"file\":\"a.js\"}\n//// https://sokra.github.io/source-map-visualization#base64,abc\n//// [a.d.ts.map]\n{\"version\":3,\"file\":\"a.d.ts\"}\n");
            var baseline = EmitBaselineLoader.LoadMapBaseline(path);
            AssertTrue(baseline.Exists, "map baseline exists");
            AssertTrue(baseline.LayoutValid, "map baseline layout valid");
            AssertTrue(!baseline.HasDuplicateOutputNames, "map baseline unique names");
            AssertSequence(["a.js.map", "a.d.ts.map"], baseline.Outputs.Select(static output => output.FileName), "map baseline output names");
            AssertEqual("{\"version\":3,\"file\":\"a.js\"}", baseline.Outputs[0].Text, "js map text");
            AssertEqual("{\"version\":3,\"file\":\"a.d.ts\"}", baseline.Outputs[1].Text, "declaration map text");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void EmitBaselineLoaderParsesGluedHeaders()
    {
        var directory = Path.Combine(Path.GetTempPath(), "typescriptcs-conformance-selfcheck", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "multi.js");
            File.WriteAllText(
                path,
                "//// [a.ts]\nexport const x = 1;\n//// [b.ts]\nexport const y = 2;\n//// [a.js]\nexports.x = 1;\n//// [b.js]\nexports.y = 2;\n\n//// [a.d.ts]\nexport declare const x: number;\n//# sourceMappingURL=a.d.ts.map//// [b.d.ts]\nexport declare const y: number;\n//# sourceMappingURL=b.d.ts.map");
            var units = new[]
            {
                new ParsedTestUnit { Name = "a.ts", Content = "export const x = 1;\n" },
                new ParsedTestUnit { Name = "b.ts", Content = "export const y = 2;\n" },
            };
            var baseline = EmitBaselineLoader.Load(path, units);
            AssertTrue(baseline.Exists, "emit baseline exists");
            AssertTrue(baseline.LayoutValid, "emit baseline layout valid");
            AssertTrue(!baseline.HasDuplicateOutputNames, "emit baseline unique names");
            AssertSequence(
                ["a.js", "b.js", "a.d.ts", "b.d.ts"],
                baseline.Outputs.Select(static output => output.FileName),
                "emit baseline output names");
            AssertEqual(
                "export declare const x: number;\n//# sourceMappingURL=a.d.ts.map",
                baseline.Outputs[2].Text,
                "glued declaration text excludes next header");
            AssertEqual(
                "export declare const y: number;\n//# sourceMappingURL=b.d.ts.map",
                baseline.Outputs[3].Text,
                "second declaration text");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static ParsedTestContainer MakeVaryingBooleanContainer(IEnumerable<OptionSpec> options)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var option in options)
        {
            settings[option.Name] = "true,false";
        }

        return MakeParsedContainer(
            settings,
            [new ParsedTestUnit { Name = "file.ts", Content = "export const x = 1;\n" }]);
    }

    private static ParsedTestContainer MakeParsedContainer(
        IReadOnlyDictionary<string, string> compilerSettings,
        IReadOnlyList<ParsedTestUnit> units,
        IReadOnlyList<RawDirective>? directives = null) => new()
    {
        SourcePath = "selfcheck/case.ts",
        RawText = string.Empty,
        RawSha256 = "SELFCHECK",
        Units = units,
        Directives = directives ?? [],
        CompilerSettings = compilerSettings,
        GlobalOptions = compilerSettings,
        HasStructuralDirective = false,
        HadCodeBeforeFirstFilename = false,
        StrippedDirectiveLineCount = 0,
    };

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
