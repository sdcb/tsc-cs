# Manifest-driven differential conformance runner

Updated: 2026-12-23

This document describes the wave-2 conformance runner in `tools/Conformance/` and its
curated manifest at `benchmarks/conformance/manifest.json`. It is an independent,
manifest-driven differential check against the pinned `typescript-go` CLI and the official
TypeScript submodule baselines. It is a measured slice, not a claim of full TypeScript
conformance. Wave-2 measured results and the like-for-like comparison with
`benchmarks/conformance/wave1-baseline.json` are recorded in
`docs/experiments/0005-official-conformance-wave2.md` and
`benchmarks/conformance/wave2-summary.json`. The regression gate, its pinned wave-2
baseline, normalized outcome rules, filtered scope, and exit codes are documented in
[`conformance-regression-gate.md`](conformance-regression-gate.md).

## Exact scope and denominator

The pinned checkout contains **12,444** official `.ts`/`.tsx` compiler and conformance cases
under `tests/cases/`:

| Dimension | Count |
| --- | ---: |
| `tests/cases/compiler` | 6,537 |
| `tests/cases/conformance` | 5,907 |
| `.ts` inputs (including `.d.ts`) | 12,114 |
| `.tsx` inputs | 330 |

Static inventory classification of those 12,444 containers (discovery labels, not execution
results; the wave-2 option catalog recognizes more directives than wave 1):

| Static class | Cases |
| --- | ---: |
| `candidateReadySingleFileStatic` | 8,242 |
| `containsRemovedOracleOption` | 1,118 |
| `multiFileUnits` (`@filename` units) | 2,590 |
| `structuralLayoutDirective` (`@currentdirectory`, `@symlink`, `@link`) | 70 |
| `tsx` | 330 |
| `unsupportedDirective` | 94 |

The wave-2 curated manifest selects **83 official source cases**, which expand through
supported option variations to **87 configurations**. In the wave-2 measurement **83
executed and 4 were skipped: 13 passed, 70 failed**. The denominator for candidate claims is
therefore 83 executed configurations (out of 87 selected configurations), not 12,444 upstream
cases. The committed wave-1 baseline covers 36 source cases / 37 configurations (32 executed,
5 passed, 27 failed, 5 skipped).

## What the runner compares

- Sources are read directly from the pinned TypeScript submodule. Directive lines are parsed
  with the same rules as upstream `internal/testrunner/test_case_parser.go`: directive lines
  are removed before materializing, comma-separated boolean/enum variations are expanded,
  and baseline names use the upstream `(option=value,...)` suffix. Raw and materialized
  SHA-256 hashes, unit counts, and line counts are recorded.
- Multi-file tests are supported. Every `@filename` unit is materialized, including nested
  relative directories. Root selection follows the upstream harness: the last unit alone is
  passed in `files` when `@noImplicitReferences` is present or the last unit contains
  `require(` or a `reference path`; otherwise all units are roots. Materialized units are
  excluded from emitted-artifact snapshots.
- Expected diagnostics come from the official
  `tests/baselines/reference/<configured-stem>.errors.txt` file (a missing errors file means
  zero expected diagnostics). Continuation lines are kept as part of the diagnostic message.
- Expected emit comes from sections inside `tests/baselines/reference/<configured-stem>.js`
  (`.js` and `.d.ts` sections) and, when `@sourceMap`/`@declarationMap` applies, the `//// [<name>]`
  sections of `<configured-stem>.js.map`. Baseline line endings are normalized from CRLF to
  LF for comparison; expected files are never modified or regenerated.
- The pinned Go `tsgo` oracle and candidate `tsc-cs` run as fresh processes per configuration,
  in separate freshly prepared project directories, with `--project tsconfig.json --pretty
  false` and a 15,000 ms timeout. Both processes run in deterministic order per configuration.
- Diagnostics are compared as sorted canonical records of relative file, line, column,
  severity, TS code, and full multi-line message. Sandbox-specific project paths are replaced
  with `<project>` in both diagnostic file paths and diagnostic message text so oracle and
  candidate runs in separate directories stay comparable and reports stay reproducible.
  Exit codes are compared exactly. Emitted artifacts are compared by relative path, byte
  size, and SHA-256; baseline comparison maps emitted files by output file name to the
  official `.js`/`.d.ts`/map sections.
- Non-diagnostic stdout/stderr lines are normalized (`<project>`) and compared. Internal work
  directories, raw logs, materialized sources, and emitted files remain under the report's
  `work/` directory.

To match the upstream test harness without changing expected outputs, the runner injects
`noErrorTruncation: true` and `skipDefaultLibCheck: true` into each generated `tsconfig.json`
when the case does not specify them. Manifest mode `check` forces `noEmit: true` to isolate
diagnostics; mode `official` honors the materialized directives and compares emit as well.

A configuration passes only when every check passes: valid expected baseline, both processes
complete, oracle diagnostics match the official baseline, oracle exit status follows the
pinned CLI convention (0 on success; 2 for diagnostics; 1 when `noEmitOnError` suppresses
output), oracle emit matches the official baseline, and candidate diagnostics, exit code,
emit bytes, and residual output match the oracle.

## Supported directives and skip boundary

The wave-2 option catalog recognizes the compiler/harness directives in
`OptionCatalog.All` (target/module/moduleResolution/moduleDetection, strict-family switches,
declaration/emit flags, source maps, lib/outDir/rootDir/declarationDir, and harness booleans
`noImplicitReferences`/`noTypesAndSymbols`) plus structural directives. Comma variation is
supported for varyable boolean/enum options; wildcard/exclusion syntax is skipped explicitly.
`target: es5`/`es3`, `module: amd/umd/system`, and `moduleResolution: classic/node/node10` are
skipped per configuration because the pinned TypeScript-Go 7.1 oracle removed them;
`esModuleInterop=false`, `allowSyntheticDefaultImports=false`, and `alwaysStrict=false` are
skipped to match the upstream harness's unsupported-option gate.

The runner still skips TSX/JSX, `@currentdirectory` values other than `.`, `@symlink`/`@link`
fixtures, embedded `tsconfig.json` units, custom `/.lib/` fixtures, unsafe/rooted unit paths,
non-`.ts` inputs, declaration/emit baselines with a `DtsFileErrors` section, duplicate output
section names, and missing official emit baselines for emitting tests. Every skip records a
machine-readable code and detail in `summary.json` and `results.json`.

Wave-2 skips in the 87 selected configurations:

| Reason | Count | Cases |
| --- | ---: | --- |
| `oracle-option-removed` | 1 | `emit/es5-es2015-date-api(target=es5)` |
| `tsx-not-supported` | 1 | `skip/tsx-dynamic-tag` |
| `unsupported-current-directory` | 1 | `probe/current-directory-layout` |
| `unsupported-symlink-fixture` | 1 | `probe/symlink-module-resolution` |

## Baseline comparison and reports

`--baseline <path>` (default `benchmarks/conformance/wave1-baseline.json`, disable with
`--no-baseline`) compares the current run to a previous case-level baseline and writes
`comparison.json`. The comparison distinguishes:

- the full baseline cohort, the full current cohort, the matched baseline subset, the
  baseline cohort as seen in the current run, and the newly added cohort;
- newly fixed fail -> pass cases, newly passing-after-skip cases, newly executed skip ->
  pass/fail cases, regressions, newly skipped cases, and still-failing IDs;
- exact counts and rates for each cohort, including a like-for-like matched-cohort delta;
- case-level change records with manifest cluster, triage cluster, and failed-check lists,
  plus grouped newly-passed/newly-executed/regression clusters in `summary.json`.

Filtered runs (`--filter`) flag `filtered: true` and compare the current selection against
the baseline subset with matching IDs.

`--gate` enables the regression gate against a pinned normalized baseline
(`--gate-baseline <path>`, an explicit `--baseline`, or
`benchmarks/conformance/wave2-baseline.json` by default).
It writes `gate.json` and adds a compact `gate` summary to `summary.json`. The gate fails on
candidate regressions (including a newly failing candidate check on a previously failing
case), new skips, missing expected cases, and runner-integrity failures; it allows fixed,
partially fixed, newly executed, and added cases and retains oracle-vs-official discrepancies
in a separate `oracleDiscrepancies` section. Filtered gate runs only require baseline cases
belonging to the selected manifest cases; baseline cases outside the filter are reported as
out of scope rather than missing. Exit codes are 0 for a successful run or passing gate, 1 for
a gate violation or `--fail-on-failure`, 2 for usage/configuration/baseline validation errors,
and 3 for unexpected fatal runner errors.

Generated reports (ignored build evidence, not committed source):

- `summary.json` — counts, denominator, provenance, tool hashes/versions, skip reasons,
  failed-check totals, mode/tag/cluster breakdowns, triage groups, oracle discrepancies,
  comparison cohort/count/cluster summary, optional gate summary, timeout and report paths.
- `inventory.json` — all 12,444 discovered official cases, suites/extensions, directive case
  counts, static classifications, and manifest overlap.
- `comparison.json` — full baseline diff with per-case change lists and cohorts.
- `gate.json` — normalized-outcome regression gate result when `--gate` is enabled, including
  scoped baseline counts, violations, allowed movements, and separate oracle discrepancy
  changes.
- `results.json` — every expanded configuration with directives, effective options,
  materialization hashes, expected diagnostics/artifacts, oracle and candidate observations,
  per-check results, and bounded diffs.
- `work/<run-id>/` — preserved materialized projects, raw logs, and emitted files for each
  executed configuration.

## Commands

```powershell
./eng/conformance.ps1 -Mode inventory
./eng/conformance.ps1 -Mode selfcheck
./eng/conformance.ps1
./eng/conformance.ps1 -Filter '^emit/'
./eng/conformance.ps1 -Gate
./eng/conformance.ps1 -Gate -Filter '^emit/' -NoBuild
./eng/conformance.ps1 -FailOnFailure
./eng/conformance.ps1 -NoBuild
./eng/conformance.ps1 -Candidate artifacts/publish/win-x64-aot-<commit>/tsc-cs.exe `
  -OutputDirectory artifacts/conformance/wave2-<commit> `
  -Baseline benchmarks/conformance/wave1-baseline.json `
  -Gate -GateBaseline benchmarks/conformance/wave2-baseline.json
```

By default a completed run exits 0 even when the candidate has conformance failures, so
baseline reports can be recorded. With `-Gate`, the script exits 1 only on new gate
violations (or on any overall failed case when `-FailOnFailure` is also supplied); known
baseline failures and oracle-only discrepancies do not fail the gate. `-Baseline` controls
`comparison.json` (default wave 1); `-GateBaseline` controls `gate.json` (default wave 2).
An existing Native AOT candidate is used; if the default candidate is absent, the script
publishes it unless `-NoBuild` is supplied. The script verifies both pinned commits from
`upstream.lock.json` before running. `-Mode selfcheck` runs the built-in gate checks and
does not require the upstream checkout.

## How to expand

1. Add a case to `benchmarks/conformance/manifest.json` with a unique `id`, an official
   `tests/cases/{compiler,conformance}/...` source path, `mode` (`check` or `official`),
   a cluster, and tags. The runner discovers source units, directives, variations, baseline
   suffixes, expected diagnostics, and expected emit sections automatically.
2. Use `-Filter '^your-id'` for fast iteration. Inspect `skip` in `results.json` first: a skip
   means an option/directive or layout is not yet translated, not that the case passed.
3. Remove a skip by adding explicit support to `TestConfiguration.cs`/`PrepareProject` (and
   `GetPreExecutionSkip`/root selection for layout cases), keeping candidate CLI/tsconfig
   semantics aligned with upstream. Multi-file `@filename` units are supported; `@currentdirectory`,
   symlink fixtures, TSX/JSX, custom libs, and source-map/declaration-map comparison for
   additional cases are the next expansion boundary.
4. Keep official baseline files read-only. If the pinned oracle disagrees with an official
   baseline, record the discrepancy in `summary.json`/`comparison.json`/`gate.json` and triage
   it explicitly. Do not edit expected outputs to turn a failure into a pass.
5. When intentionally pinning a new checkpoint, generate a schema-2 baseline from an unfiltered
   `results.json` with `tscs-conformance baseline` and review the committed diff; see
   [`conformance-regression-gate.md`](conformance-regression-gate.md#updating-the-pinned-baseline).
