# Experiment 0005: curated official conformance — wave 2

Date: 2026-12-22/23

## Question

What does the latest Native AOT candidate execute and pass on the expanded 83-case
wave-2 curated manifest, and how does that compare like-for-like with the committed
wave-1 baseline?

## Inputs and commands

- Candidate: current HEAD `ee3228c0271e5d5a476f7046d56ac09a8e91af0f` (`ee3228c`), Native
  AOT `win-x64`, published in isolation to `artifacts/publish/win-x64-aot-ee3228c/tsc-cs.exe`
  (8,374,272 bytes, SHA-256 `6768FED02CD83B6863C09A9FCBF895D29CDFFBCD2FB7B05D68692C2863B766A7`).
  Because the shared worktree contained concurrent uncommitted compiler edits, the candidate
  was built from a clean `git archive` of `ee3228c`; those unrelated edits were not touched or
  included.
- Oracle: pinned `tsgo` `89d5d5b2849a0db0957065889ca58536fa6d2e4a` (`Version 7.1.0-dev`);
  TypeScript submodule `5848bc5157b22ff7f4e3369f4645a514a433b15f`; lock verified.
- Manifest: `benchmarks/conformance/manifest.json` (`wave2-expanded-curated`), SHA-256
  `CC0CB250E732E98B6919F475FA846ED8819162663423CAD599419F9A05EBC1C5`.
- Baseline: `benchmarks/conformance/wave1-baseline.json` (`wave1-initial-curated`, 36 source
  cases, 37 configurations). Expected official files are read only and were not modified.

```powershell
git archive --format=zip -o artifacts/staging/ee3228c.zip ee3228c
Expand-Archive -LiteralPath artifacts/staging/ee3228c.zip -DestinationPath artifacts/staging/ee3228c
dotnet publish artifacts/staging/ee3228c/src/TypeScriptCS.Cli/TypeScriptCS.Cli.csproj `
  -c Release -r win-x64 -p:PublishAot=true --self-contained true `
  -o artifacts/publish/win-x64-aot-ee3228c --nologo
./eng/conformance.ps1 -Mode inventory `
  -OutputDirectory artifacts/conformance/wave2-ee3228c-inventory -NoBuild
./eng/conformance.ps1 -NoBuild `
  -Candidate artifacts/publish/win-x64-aot-ee3228c/tsc-cs.exe `
  -OutputDirectory artifacts/conformance/wave2-ee3228c `
  -Baseline benchmarks/conformance/wave1-baseline.json -TimeoutMs 15000
./eng/conformance.ps1 -NoBuild `
  -Candidate artifacts/publish/win-x64-aot-ee3228c/tsc-cs.exe `
  -OutputDirectory artifacts/conformance/wave2-ee3228c-rerun `
  -Baseline benchmarks/conformance/wave1-baseline.json -TimeoutMs 15000
```

## Denominators and wave-1 comparison

The full manifest has **83 source cases expanding to 87 configurations**. In the wave-2 run
**83 executed and 4 skipped**: **13 passed, 70 failed, 4 skipped** (15.663% of executed;
14.943% of all 87 selected configurations). The 13 passing IDs are listed in
`benchmarks/conformance/wave2-summary.json`.

| Cohort | Configurations | Executed | Passed | Failed | Skipped | Pass rate of executed |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Wave-1 baseline (`wave1-baseline.json`) | 37 | 32 | 5 | 27 | 5 | 15.625% (5/32) |
| Wave-2 current (expanded manifest) | 87 | 83 | 13 | 70 | 4 | 15.663% (13/83) |
| Wave-1 cohort inside wave-2 | 37 | 35 | 9 | 26 | 2 | 25.714% (9/35) |
| Wave-1 matched baseline for that cohort | 37 | 32 | 5 | 27 | 5 | 15.625% (5/32) |
| New wave-2 cohort | 50 | 48 | 4 | 44 | 2 | 8.333% (4/48) |

The overall 15.625% -> 15.663% (+0.04 pp) comparison is **not like-for-like**: the denominator
grew from 32 to 83 executed configurations. The like-for-like matched wave-1 cohort moved
from **5/32 (15.625%) to 9/35 (25.714%), +10.09 pp**, with three previously skipped wave-1
configurations now executed and all three failing. The 50 newly added configurations
(47 new source cases plus option variations) executed 48 with 4 passes.

### Case-level changes against wave1-baseline

- **Newly fixed (fail -> pass): 4**
  - `classes-emit` (3): `emit/ambient-module-declaration`, `emit/array-literal-script`,
    `emit/class-fields-es2015`.
  - `parser-recovery` (1): `parser/additive-expression` (exit-code mismatch resolved).
- **Newly passing after skip: 0**. **Regressions: 0**. **Newly skipped: 0**.
- **Newly executed (skip -> fail): 3**
  - `classes-emit` (2): `check/optional-methods-strict-null` (previously unsupported
    `@strictNullChecks`; now extra `TS2339` diagnostics and exit-code mismatch),
    `emit/no-emit-on-error-sourcemap` (previously unsupported `@sourceMap`; now diagnostic mismatch).
  - `multi-file-modules` (1): `parser/multifile-numeric-separator-errors` (6 materialized
    files; candidate reports 1 diagnostic vs oracle 9, plus an oracle-baseline discrepancy).
- **Still failing from wave-1 baseline: 23** configurations.
- **New-cohort passes (not in wave-1 baseline, so not counted as newly fixed)**: 4 —
  `check/control-flow-for-of`, `check/generic-constraint-base-reference`,
  `check/assertion-function-wildcard-imports` (5-file nested-directory import graph), and
  `parser/recovery-object-literal`.

## Wave-2 results by mode and cluster

| Mode | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| `check` (forces `noEmit` to isolate diagnostics) | 10 | 48 | 2 |
| `official` (honors directives, compares emit) | 3 | 22 | 2 |

| Manifest cluster | Passed | Failed | Skipped | Executed | Pass rate |
| --- | ---: | ---: | ---: | ---: | ---: |
| `classes-emit` | 3 | 18 | 0 | 21 | 14.3% |
| `control-flow` | 1 | 11 | 0 | 12 | 8.3% |
| `directive-and-layout-probes` | 0 | 1 | 4 | 1 | 0.0% |
| `generics` | 1 | 14 | 0 | 15 | 6.7% |
| `multi-file-modules` | 1 | 5 | 0 | 6 | 16.7% |
| `parser-recovery` | 5 | 12 | 0 | 17 | 29.4% |
| `type-checking` | 2 | 9 | 0 | 11 | 18.2% |

Failure clusters across the 70 failed configurations (one cluster per failed case):
`diagnostics/mixed-diagnostics` 36, `candidate-emit-mismatch` 10,
`diagnostics/extra-candidate-diagnostics` 9, `diagnostics/missing-oracle-diagnostics` 8,
`candidate-diagnostics-and-emit` 6, `oracle-baseline-discrepancy` 1.
The dominant candidate gaps are missing assignability/control-flow diagnostics (`TS2322`,
`TS2454`, `TS2564`, `TS2345`), parser recovery (`TS1109`, `TS1005`, `TS1135`), extra
member-access/name diagnostics (`TS2339`, `TS2304`), class static-block/declaration/CommonJS
emit, and declaration source maps (`classStaticBlock25.d.ts.map`). Across the 25 executed
`official` configurations, 23 emit files; candidate emissions match the oracle on 7 of those
23 emitting configurations (plus both no-emit official configurations, 9/25 checks).

Of the failed check totals across 83 executed configurations: `candidate-diagnostics-match-oracle`
59, `candidate-emissions-match-oracle` 16, `candidate-emissions-match-baseline` 16,
`candidate-exit-code-matches-oracle` 20, `oracle-diagnostics-match-baseline` 9. Candidate
diagnostics matched the oracle in 24/83, exit codes in 63/83, emit sets in 67/83, and
non-diagnostic output in 83/83.

## Oracle-vs-official discrepancies (retained, not weakened)

Nine configurations fail the oracle-diagnostics-match-baseline check even though the runner
passed all 83 `oracle-emissions-match-baseline` and `oracle-exit-code-consistent` checks:

- **7 parser cases** (`parser/multifile-numeric-separator-errors`,
  `parser/object-creation-array-literal`, `parser/recovery-argument-list`,
  `parser/recovery-parameter-list`, `parser/recovery-switch-statement`,
  `parser/unterminated-comment`, `parser/unterminated-generic`): pinned `tsgo` omits semantic
  diagnostics (for example `TS2304`, `TS2552`, `TS2391`) when parse errors are present, while
  the historical baselines retain them. `parser/recovery-parameter-list` matches the oracle
  on everything else and fails only on this oracle discrepancy.
- **1 overload message format** (`check/control-flow-iteration-errors`): pinned `tsgo` emits
  `The last overload gave the following error.` for `TS2769`; the historical baseline lists
  both overloads.
- **1 absolute module-path display** (`emit/alias-assignments-multifile`): pinned `tsgo` prints
  an absolute sandbox path inside `typeof import("<project>/aliasAssignments_moduleA")`,
  while the baseline records `aliasAssignments_moduleA`. The runner normalizes sandbox roots
  to `<project>` for oracle/candidate comparability; it does not rewrite expected files.

## Timeout and data-quality checks

- Timeout: 15,000 ms per process. **0 timeouts, 0 start failures, 0 null exit codes**; all
  83 oracle runs and all 83 candidate runs completed. All 83 expected-diagnostics baselines
  parsed cleanly; oracle exit codes were consistent in 83/83; oracle emit baselines matched in
  83/83; candidate non-diagnostic output matched the oracle in 83/83.
- Durations (single samples, not a performance claim): candidate min/median/p95/max
  **19.5 / 21.5 / 72.8 / 95.3 ms**; oracle **26.5 / 49.8 / 53.8 / 58.1 ms**.
- Independent rerun to `artifacts/conformance/wave2-ee3228c-rerun`: **0** status/reason
  mismatches across 87 configurations, **0** differences in normalized diagnostics, same
  13/70/4 totals and failed-check totals.
- Inventory: **12,444** official `.ts`/`.tsx` cases (`compiler` 6,537; `conformance` 5,907;
  `.ts` 12,114; `.tsx` 330); static discovery labels: `candidateReadySingleFileStatic` 8,242,
  `containsRemovedOracleOption` 1,118, `multiFileUnits` 2,590, `structuralLayoutDirective` 70,
  `tsx` 330, `unsupportedDirective` 94 (sum 12,444). All 83 manifest sources were found.
  Six multi-file configurations executed (1 pass, 5 fail); the `@currentdirectory` and
  `@symlink` multi-file probes were skipped explicitly. Both pinned upstream checkouts were
  clean; no official expectation was modified.

## Runner/reporting changes made for wave 2

- Normalized sandbox project paths inside diagnostic message text to `<project>` (not only
  diagnostic file paths), and hashed normalized stdout/stderr, so oracle/candidate and
  cross-run reports are comparable and deterministic.
- Replaced the misleading all-current-vs-baseline delta with exact cohort denominators,
  matched-baseline rates, like-for-like cohort delta, added/removed counts, and case-level
  newly-fixed/newly-executed/regression lists and clusters in `summary.json` and the console.
  Filtered runs compare against the matched baseline subset.
- Triage now prioritizes candidate failures relative to the oracle; `oracle-baseline-discrepancy`
  is used only when the candidate matches the oracle, and oracle discrepancies include the
  expected/actual diagnostics.
- Split inventory discovery into `multiFileUnits` and `structuralLayoutDirective` instead of
  lumping both into one bucket.

## Limitations

- This is a curated 83-case / 87-configuration slice sampled from 12,444 official cases, not a
  general TypeScript conformance percentage. `check` mode forces `noEmit`; only 25 `official`
  configurations validate emit.
- The baseline is the committed initial wave-1 baseline (5/32 executed); the later targeted
  wave-1 checkpoint cited in experiment 0004 is intentionally not treated as this baseline.
- Four configurations remain explicitly skipped: removed `target=es5`, TSX, non-dot
  `@currentdirectory`, and `@symlink`. Embedded `tsconfig.json` fixtures, custom `/.lib/`
  fixtures, and non-`.ts` inputs are outside the slice; JSX/decorator/ambient/library-parity
  features are only partially exercised.
- Nine configurations carry pinned-oracle-vs-historical-baseline discrepancies above; they are
  recorded rather than suppressed. Conformance timings are single samples and do not support
  performance claims.

## Preserved outputs

- Machine-readable committed summary: `benchmarks/conformance/wave2-summary.json`.
- Ignored run evidence: `artifacts/conformance/wave2-ee3228c/{summary,comparison,results,inventory}.json`,
  `artifacts/conformance/wave2-ee3228c/work/<run-id>/`, standalone inventory under
  `artifacts/conformance/wave2-ee3228c-inventory/inventory.json`, and rerun under
  `artifacts/conformance/wave2-ee3228c-rerun/`.
