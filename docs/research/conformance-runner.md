# Manifest-driven differential conformance runner

Updated: 2026-12-22

This document describes the wave-1 conformance runner in `tools/Conformance/` and its
curated manifest at `benchmarks/conformance/manifest.json`. It is an independent,
manifest-driven differential check against the pinned `typescript-go` CLI and the official
TypeScript submodule baselines. It is a small measured slice, not a claim of full TypeScript
conformance.

## Exact scope and denominator

The pinned checkout contains **12,444** official `.ts`/`.tsx` compiler and conformance cases
under `tests/cases/`:

| Dimension | Count |
| --- | ---: |
| `tests/cases/compiler` | 6,537 |
| `tests/cases/conformance` | 5,907 |
| `.ts` inputs (including `.d.ts`) | 12,114 |
| `.tsx` inputs | 330 |

Static inventory classification of those 12,444 containers (these are discovery labels, not
execution results):

| Static class | Cases |
| --- | ---: |
| `candidateReadySingleFileStatic` | 7,107 |
| `multiFileOrStructuralDirective` | 2,660 |
| `unsupportedDirective` | 1,628 |
| `containsRemovedOracleOption` | 719 |
| `tsx` | 330 |

The curated wave-1 manifest selects **36 official source cases**, which expand through
supported option variations to **37 configurations**. Of those configurations, **32 executed**
and **5 skipped**: **5 passed, 27 failed** in the initial run (executed pass rate 15.625%;
5/37 of all selected configurations). The denominator for candidate claims is therefore 32
executed configurations, not 12,444 upstream cases.

## What the runner compares

* Sources are read directly from the pinned TypeScript submodule. Directive lines are parsed
  with the same rules as upstream `internal/testrunner/test_case_parser.go`: directive lines
  are removed before materializing a source file, comma-separated boolean/enum variations
  are expanded, and baseline names use the upstream `(option=value,...)` suffix. Raw and
  materialized SHA-256 hashes and line counts are recorded.
* Expected diagnostics come from the official `tests/baselines/reference/<configured-stem>.errors.txt`
  file. A missing errors file means zero expected diagnostics. Continuation lines are kept
  as part of the diagnostic message.
* Expected emit comes from sections inside `tests/baselines/reference/<configured-stem>.js`
  (including `//// [<name>.d.ts]` sections). Baseline line endings are normalized from CRLF
  to LF for comparison; expected files are never modified or regenerated.
* The pinned Go `tsgo` oracle and candidate `tsc-cs` run as fresh processes per configuration,
  in separate freshly prepared project directories, with `--project tsconfig.json --pretty false`
  and a 15,000 ms timeout.
* Diagnostics are compared as sorted canonical records of relative file, line, column,
  severity, TS code, and full multi-line message. Exit codes are compared exactly. Emitted
  artifacts are compared by relative path, byte size, and SHA-256; baseline comparison maps
  emitted files by output file name to the official `.js`/`.d.ts` sections.
* Non-diagnostic stdout/stderr lines are also compared. Internal work directories, raw logs,
  materialized sources, and emitted files remain under the report's `work/` directory.

To match the upstream test harness without changing expected outputs, the runner injects
`noErrorTruncation: true` and `skipDefaultLibCheck: true` into each generated `tsconfig.json`,
and uses `outDir: "out"` when the case does not specify one. Manifest mode `check` forces
`noEmit: true` to isolate diagnostics; mode `official` honors the test directives and compares
emit as well.

A configuration passes only when every check passes: valid expected baseline, both processes
complete, oracle diagnostics match the official baseline, oracle exit status follows the
pinned CLI convention (0 on success; 2 for diagnostics; 1 when `noEmitOnError` suppresses
output), oracle emit matches the official baseline, and candidate diagnostics, exit code,
emit bytes, and residual output match the oracle.

## Supported directives and current skip boundary

Extracted directives supported by the wave-1 translator are `target`, `module`,
`moduleResolution`, `strict`, `skipLibCheck`, `declaration`, `emitDeclarationOnly`,
`noEmit`, `noEmitOnError`, `lib`, `outDir`, and `rootDir: "."`. Comma variation is supported for
target/module/moduleResolution and boolean options; wildcard/exclusion variation syntax is
explicitly skipped. `target: es5` (and `es3`), `module: amd/umd/system`, and
`moduleResolution: classic` are skipped per configuration because the pinned TypeScript-Go
7.1 oracle removed them. Unsupported directives are skipped rather than silently ignored.

The initial slice accepts single-file `.ts` implementation inputs only. It skips multi-file
`@filename`/structural containers, TSX/JSX, declaration-source inputs, custom `/.lib/`
fixtures, non-`.` `rootDir` layouts, and baselines with a `DtsFileErrors` section.

Initial skip counts:

| Reason | Count | Cases |
| --- | ---: | --- |
| `unsupported-directive` | 2 | `check/optional-methods-strict-null` (`@strictNullChecks`), `emit/no-emit-on-error-sourcemap` (`@sourceMap`) |
| `multi-file-or-structural-directive` | 1 | `parser/multifile-numeric-separator-errors` (6 `@filename` units) |
| `oracle-option-removed` | 1 | `emit/es5-es2015-date-api(target=es5)` |
| `tsx-not-in-wave1` | 1 | `skip/tsx-dynamic-tag` |

## Initial measured results

Latest measured report: `2026-12-22T15:01:21.4833701+00:00`.

Run command (the script verifies both pinned commits from `upstream.lock.json`):

```powershell
./eng/conformance.ps1 -Upstream C:\Users\sdfly\scratch\tsc-cs-upstream\typescript-go
```

Pinned inputs for this run: `typescript-go` `89d5d5b2849a0db0957065889ca58536fa6d2e4a`,
TypeScript submodule `5848bc5157b22ff7f4e3369f4645a514a433b15f`, oracle `Version 7.1.0-dev`,
candidate `Version 0.1.0-dev` Native AOT `win-x64`.

| Slice | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Mode `check` | 5 | 19 | 2 |
| Mode `official` | 0 | 8 | 3 |
| **Total** | **5** | **27** | **5** |

The five passing configurations are `parser/numeric-separators-binary`,
`parser/keyword-property-names`, `parser/optional-type-members`,
`check/any-assignable-to-void`, and `check/any-assignable-to-object`.

Failed check counts across the 37 results:

| Check | Failures | Meaning |
| --- | ---: | --- |
| `candidate-diagnostics-match-oracle` | 24 | Diagnostic set, position, code, or full message differs (including one timeout). |
| `candidate-exit-code-matches-oracle` | 25 | Candidate returns 1 for diagnostics; pinned `tsgo` 7.1 returns 2 unless `noEmitOnError` suppresses output (then 1). |
| `candidate-emissions-match-oracle` | 8 | All seven emitting official-mode configs differ in artifacts, plus the timeout case's unavailable emission check. |
| `candidate-emissions-match-baseline` | 8 | The same emit gap against official `.js`/`.d.ts` sections, plus the timeout case. |
| `candidate-output-matches-oracle` | 1 | Consequence of the candidate timeout case. |
| `candidate-process-completed` | 1 | `check/optional-function-argument` exceeded 15,000 ms; all other 31 candidate runs completed in roughly 20–33 ms. |
| `oracle-diagnostics-match-baseline` | 2 | Pinned oracle itself differs from two official parser baselines (see below). |

Oracle emit matched all 7 active official emit baselines (and emitted nothing for the
official `noEmit` case), confirming the emitted-section
extraction and directive materialization. Oracle diagnostics matched 30 of 32 executed
baselines. The two oracle-vs-baseline mismatches are retained rather than rewriting expected
outputs: `parser/unterminated-comment` lacks the baseline's secondary `TS2304` in the pinned
oracle, and `parser/object-creation-array-literal` lacks the baseline's `TS2304: Foo` while
The official `noEmit` case correctly produced zero artifacts in both processes but failed
diagnostics. Candidate emit matched none of the seven emitting official configurations.
Candidate diagnostics matched the oracle in 8 of 32 executed configurations (the five
passing cases plus `parser/additive-expression`, `emit/array-literal-script`, and
`emit/declaration-module-commonjs`; the latter two still failed emit comparison). Other
candidate differences include missing control-flow diagnostics, extra
unresolved-name diagnostics (the embedded standard libraries are not yet loaded into checking), a 15-second
timeout on optional generic function arguments, and emit gaps such as the missing `"use strict";`
prologue, CommonJS export boilerplate, and missing declaration statements.

## Reports and commands

Generated reports (ignored build evidence, not committed source):

* `artifacts/conformance/latest/summary.json` — counts, denominator, provenance, hashes,
  versions, skip reasons, failed-check totals, mode/tag breakdowns, and report paths.
* `artifacts/conformance/latest/inventory.json` — all 12,444 discovered official cases,
  suites/extensions, directive case counts, static classifications, and manifest overlap.
* `artifacts/conformance/latest/results.json` — every expanded configuration with extracted
  directives, effective options, materialization hashes, expected diagnostics/artifacts,
  oracle and candidate observations, per-check results, and bounded diffs.
* `artifacts/conformance/latest/work/<run-id>/` — preserved materialized projects, raw logs,
  and emitted files for each executed configuration.

Useful commands:

```powershell
./eng/conformance.ps1 -Mode inventory
./eng/conformance.ps1 -Filter '^emit/'
./eng/conformance.ps1 -FailOnFailure
./eng/conformance.ps1 -NoBuild
```

By default a completed run exits 0 even when the candidate has conformance failures, so
baseline reports can be recorded. `-FailOnFailure` returns 1 if any executed configuration
fails. An existing Native AOT candidate is used; if the default candidate is absent, the
script publishes it unless `-NoBuild` is supplied.

## How to expand

1. Add a case to `benchmarks/conformance/manifest.json` with a unique `id`, an official
   `tests/cases/{compiler,conformance}/...` source path, `mode` (`check` or `official`), and
   tags. The runner discovers the source, directives, variations, baseline suffix, expected
   diagnostics, and expected emit sections automatically.
2. Use `-Filter '^your-id'` for a fast iteration. Inspect `skip` in `results.json` first: a
   skip means an option/directive or layout is not yet translated, not that the case passed.
3. To remove a skip, add explicit support to `TestConfiguration.cs` and `PrepareProject`,
   keeping candidate CLI/tsconfig support and upstream harness semantics aligned. Multi-file
   unit materialization is the next high-value expansion, followed by TSX/JSX and source-map
   baselines.
4. Keep official baseline files read-only. If the pinned oracle disagrees with an official
   baseline, record the divergence in the report and triage it explicitly before adding more
   cases from that family. Do not edit expected outputs to turn a failure into a pass.
