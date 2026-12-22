# Conformance regression gate

Updated: 2026-12-23

The conformance tool has an opt-in regression gate that compares **normalized case outcomes**
against a pinned, committed baseline. It is intended for CI and pre-merge checks where known
conformance gaps are allowed to remain, fixes are welcome, and any newly introduced candidate
regression, new skip, missing expected case, or runner-integrity failure must fail the run.

The gate lives in `tools/Conformance/RegressionGate.cs`, is exposed by
`tools/Conformance/bin/Release/net11.0/tscs-conformance.exe run --gate`, and is wired through
`eng/conformance.ps1 -Gate`. The historical wave-to-wave comparison remains available
separately (`--baseline benchmarks/conformance/wave1-baseline.json`, `comparison.json`).

## Pinned baseline

The default gate baseline is `benchmarks/conformance/wave4-baseline.json` (schema version 2,
`wave2-initial-curated`). It pins the **87 configurations** of the wave-2 manifest:

- 13 overall passes, 70 overall failures, 4 skips;
- normalized candidate outcomes: 14 candidate-pass and 69 candidate-fail configurations
  (`parser/recovery-parameter-list` is overall-fail because of an oracle-only discrepancy while
  its candidate checks all pass);
- 9 configurations with pinned oracle-vs-official-baseline discrepancies, retained separately
  from candidate failures.

The file was generated from the existing wave-2 evidence artifact
`artifacts/conformance/wave2-ee3228c/results.json` (candidate `ee3228c`, SHA-256
`6768FED02CD83B6863C09A9FCBF895D29CDFFBCD2FB7B05D68692C2863B766A7`) using the same normalizer
as the gate, and its counts and IDs were checked against
`benchmarks/conformance/wave2-summary.json`. `benchmarks/conformance/wave1-baseline.json` is
unchanged and remains the default for historical `comparison.json` output.

The gate report records the baseline path, schema version, and SHA-256. A baseline update is
an explicit committed change; see [Updating the pinned baseline](#updating-the-pinned-baseline).

## Normalized case outcomes

For each expanded configuration, the gate normalizes the runner's check results into three
separate failure categories:

| Category | Checks | Gate treatment |
| --- | --- | --- |
| Candidate | `candidate-process-completed`, `candidate-diagnostics-match-oracle`, `candidate-exit-code-matches-oracle`, `candidate-emissions-match-oracle`, `candidate-emissions-match-baseline`, `candidate-output-matches-oracle`, and other `candidate-*` checks | Drive `candidateStatus` and regression detection |
| Oracle discrepancy | `oracle-process-completed`, `oracle-diagnostics-match-baseline`, `oracle-exit-code-consistent`, `oracle-emissions-match-baseline`, and other `oracle-*` checks | Retained and diffed separately; not a gate violation by itself |
| Runner integrity | `expected-diagnostics-baseline-valid` and any check with neither `candidate-` nor `oracle-` prefix | Fail closed as `runner-integrity-failure` |

One shared check is attributed explicitly. When `candidate-emissions-match-baseline` fails,
`oracle-emissions-match-baseline` also fails, and `candidate-emissions-match-oracle` does not
fail, the candidate matched the pinned oracle and both differ from the historical official
baseline. That shared mismatch is retained with the oracle discrepancy instead of being counted
as a candidate failure. If the candidate also differs from the oracle, the baseline-emission
check remains a candidate failure.

Each normalized outcome carries `status` (overall `pass`/`fail`/`skip`), `skipCode`,
`candidateStatus` (`pass`/`fail`/`skip`), `candidateFailedChecks`,
`oracleDiscrepancyChecks`, `runnerFailedChecks`, and the combined `failedChecks`. Schema-2
baseline records persist all of these; the loader validates that the persisted lists are
exactly the partition derived from `failedChecks` and rejects inconsistent or duplicate
records. Legacy schema-1 baselines are normalized on load using the same partition.

A compact schema-2 record looks like:

```json
{
  "id": "parser/recovery-parameter-list",
  "manifestId": "parser/recovery-parameter-list",
  "status": "fail",
  "failedChecks": ["oracle-diagnostics-match-baseline"],
  "candidateStatus": "pass",
  "candidateFailedChecks": [],
  "oracleDiscrepancyChecks": ["oracle-diagnostics-match-baseline"],
  "runnerFailedChecks": []
}
```

## Gate rules

The gate fails (`verdict: "fail"`, process exit code 1) when any of these violations is
present:

1. **Candidate regression** (`candidate-regression`): a baseline case that was executed is
   still executed and has a candidate failed check that was not failed in the baseline. This
   covers baseline candidate pass -> current candidate fail and also catches a newly failing
   candidate check on a case that was already failing. Partial improvements with no newly
   failing check are allowed.
2. **New skip** (`new-skip`): a baseline case that was not skipped (pass or fail) is skipped in
   the current run. A skip-code change while a case remains skipped is reported in
   `skipReasonChanges` and does not fail the gate.
3. **Missing expected case** (`missing-expected-case`): an in-scope baseline configuration ID is
   absent from the current results. Because the baseline is the expected set, dropping a case
   or an option variation cannot silently reduce coverage.
4. **Runner integrity failure** (`runner-integrity-failure`): an executed case has a failed
   runner-owned or unknown check. This fails closed because the outcome cannot be trusted.

The gate passes (`verdict: "pass"`, exit code 0) when only allowed movements occur:

- **Fixed cases**: baseline candidate fail -> current candidate pass, including partial
  improvements where some candidate failed checks disappear and none are added;
- **Newly executed cases**: baseline skip -> current pass or fail, reported in `newlyExecuted`;
- **Added cases**: current configuration IDs not present in the baseline are reported in
  `addedCases`; skips on newly added, unpinned cases are not counted as new skips until pinned;
- **Oracle-vs-official discrepancies**: current, baseline, newly observed, resolved, changed,
  and unchanged discrepancies are recorded under `oracleDiscrepancies` separately from
  candidate violations. An oracle-only discrepancy does not fail the gate by itself.

Known baseline failures therefore do not fail `--gate`; use `--fail-on-failure` when an
all-green run is required instead. Combining both flags fails on either condition.

## Filtered runs

`--filter <regex>` selects manifest cases by ID or source path. The gate limits missing-case
detection to the selection's baseline scope:

- Every selected manifest case ID is in scope. Baseline records whose `manifestId` matches a
  selected manifest case are expected to appear in the current results; if an option variation
  from the baseline is missing, the gate fails with `missing-expected-case`.
- Baseline records for unselected manifest cases are reported as out of scope
  (`baselineCasesOutOfScope`, `baselineOutOfScopeIds`) and are not treated as missing.
- A baseline record whose ID is present in the current results is always in scope, even if its
  baseline metadata is incomplete.
- If the filter selects only cases that are absent from the baseline, the gate records
  `baselineCasesInScope: 0`, a `no-baseline-cases-in-filter-scope` warning, and the added cases.
  It cannot assert a regression for unbaselined cases, so the gate passes unless another
  violation exists. A filter that matches no manifest case fails with exit code 2.

Regressions and new skips are always evaluated for in-scope cases that are present in the
current results. `comparison.json` continues to compare against its own baseline (the
historical wave-1 baseline by default) and marks filtered results as before.

## Reports

When the gate is enabled, the runner writes `gate.json` (`kind:
typescriptcs-conformance-gate`, schema version 1) to the output directory and adds a compact
`gate` object and `reports.gate` path to `summary.json`. `results.json`, `inventory.json`, and
`comparison.json` keep their existing schemas and semantics.

`gate.json` contains:

- baseline identity (`baselineName`, `baselinePath`, `baselineSha256`,
  `baselineSchemaVersion`), current manifest SHA-256, `manifestMatchesBaseline`, filter,
  verdict, `violationKinds`, and `warnings`;
- scope counts (`baselineCaseCount`, `baselineCasesInScope`, `baselineCasesOutOfScope`,
  `comparedCaseCount`, `unchangedCaseCount`, `addedCaseCount`);
- violation lists with per-case baseline/current status, candidate failed checks, new and
  fixed checks, cluster/triage data, and runner failures: `candidateRegressions`, `newSkips`,
  `missingExpectedCases`, `runnerIntegrityFailures`;
- allowed movement lists: `fixedCases`, `partialImprovements`, `newlyExecuted`,
  `skipReasonChanges`, `addedCases`;
- the separate oracle discrepancy report: `baselineCount`, `currentCount`, `baselineIds`,
  `currentIds`, `newlyObserved`, `resolved`, `changed`, and `unchangedIds`.

Warnings currently emitted are `no-baseline-cases-in-filter-scope`,
`legacy-schema-1-baseline-normalized-on-load`, and
`manifest-sha256-differs-from-baseline`. The last two are informational; missing cases and
regressions are still enforced by ID.

## Exit codes

| Code | Meaning |
| ---: | --- |
| 0 | Run completed; with `--gate`, no gate violations were found. Known baseline failures and oracle-only discrepancies do not change this code. |
| 1 | With `--gate`, at least one gate violation was found; or, with `--fail-on-failure`, at least one executed case has overall status `fail`. |
| 2 | Usage, configuration, missing executable, build, or baseline parse/validation error (including malformed schema-2 normalized fields and filters matching no cases). |
| 3 | Unexpected fatal runner error. The PowerShell wrapper maps any unexpected external exit code to 3. |

`selfcheck` returns 0 when all self-checks pass and 1 when any check fails. `eng/conformance.ps1`
passes through runner codes 0-3 and maps its own precondition/build errors to 2.

## Commands

```powershell
# Built-in gate and normalization self-checks (no upstream checkout needed)
./eng/conformance.ps1 -Mode selfcheck
./eng/conformance.ps1 -Mode selfcheck -NoBuild

# Full regression gate against the pinned wave-2 baseline (comparison still vs wave 1)
./eng/conformance.ps1 -Gate

# Filtered gate run for fast iteration
./eng/conformance.ps1 -Gate -Filter '^emit/' -NoBuild

# Filtered smoke against existing artifacts
./eng/conformance.ps1 -Gate -NoBuild -Filter '^emit/array-literal-script$' `
  -Candidate artifacts/publish/win-x64-aot-ee3228c/tsc-cs.exe `
  -OutputDirectory artifacts/conformance/gate-smoke

# Override either baseline independently
./eng/conformance.ps1 -Gate -GateBaseline benchmarks/conformance/wave4-baseline.json `
  -Baseline benchmarks/conformance/wave1-baseline.json
```

Direct runner options are `--gate` (alias `--fail-on-regression`), `--gate-baseline <path>`,
and `--fail-on-failure`. When `--gate-baseline` is omitted, the runner uses an explicitly
passed `--baseline` path if any, otherwise `benchmarks/conformance/wave4-baseline.json`
(falling back to the wave-1 baseline if the wave-2 baseline is absent). `--no-baseline`
disables `comparison.json` only. The PowerShell wrapper keeps `-Baseline` (default wave 1) and
`-GateBaseline` (default wave 2) as independent settings; `-GateBaseline` without `-Gate` is a
usage error.

## Self-checks

`tscs-conformance selfcheck` (also `./eng/conformance.ps1 -Mode selfcheck`) runs 22
deterministic checks without requiring the pinned upstream checkout:

- check classification and shared emission-baseline attribution;
- legacy schema-1 normalization and schema-2 validation failures;
- passing with known failures, fixed/partial improvements, regressions, check-set growth,
  new skips, skip-code changes, newly executed failures, missing expected cases, and added
  cases;
- filtered scope exclusion, in-scope missing/regressed detection, and empty-scope warnings;
- oracle discrepancy separation (new, retained, resolved) and runner-integrity failures;
- baseline builder rejection of filtered results, JSON round-trip stability, and exit-code
  mapping.

## Updating the pinned baseline

1. Run an unfiltered full conformance run with the desired candidate and checkpoint directory,
   for example `./eng/conformance.ps1 -NoBuild -Candidate <exe> -OutputDirectory
   artifacts/conformance/<checkpoint>`.
2. Generate a schema-2 baseline from that unfiltered `results.json` using the shared normalizer:

   ```powershell
   ./tools/Conformance/bin/Release/net11.0/tscs-conformance.exe baseline `
     --results artifacts/conformance/<checkpoint>/results.json `
     --manifest benchmarks/conformance/manifest.json `
     --name <new-baseline-name> `
     --output benchmarks/conformance/<new-baseline-name>.json `
     --source-report 'artifacts/conformance/<checkpoint> (candidate <commit>, SHA-256 <exe-sha256>)'
   ```

   The builder refuses filtered results, duplicate IDs, and a results manifest SHA-256 that
   does not match `--manifest`, and self-validates the generated baseline.
3. Review and commit the baseline diff explicitly. Use `-GateBaseline` to select it, or update
   the default in `eng/conformance.ps1`/`Program.DefaultGateBaseline` when adopting it broadly.

Official `tests/baselines/reference` expectations and `benchmarks/conformance/manifest.json`
semantics are never modified by gate execution or baseline generation.
