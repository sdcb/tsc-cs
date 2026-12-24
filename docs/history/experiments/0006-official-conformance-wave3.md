# Experiment 0006: curated official conformance — wave 3

Date: 2026-12-23

## Question

How far does the integrated parser-recovery, generic/flow checker, and module/emit wave move
the same expanded manifest used in wave 2?

## Inputs

- Candidate source commit: `12b4dee` (clean detached worktree; no concurrent edits),
  published as .NET 11 Native AOT `win-x64`.
- Candidate artifact: 9,317,376 bytes, SHA-256
  `5529CDAD5D069584A8718BBB3B9D413D80751606D221B8D945CB97471830FE73`.
- Oracle: pinned `typescript-go` `89d5d5b2…` plus TypeScript submodule
  `5848bc5157…`; `Version 7.1.0-dev`.
- Manifest: `wave2-expanded-curated`, 83 source cases expanding to 87 configurations.
- Clean verification: `dotnet test TypeScriptCS.slnx -c Release` passed **218/218**;
  conformance reports are under `artifacts/conformance/wave3-12b4dee/`.

## Results

**83 configurations executed: 69 passed, 14 failed, 4 skipped — 83.1% of executed
configurations.** Zero timeouts, start failures, or null results.

| Cohort | Configurations | Executed | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: | ---: | ---: |
| Wave 2 (`ee3228c`) | 87 | 83 | 13 | 70 | 4 |
| Wave 3 (`12b4dee`) | 87 | 83 | 69 | 14 | 4 |

Against the committed wave-1 baseline, the runner reports 24 newly fixed configurations,
2 configurations newly passing after they became representable instead of skipped, and
zero regressions. Four of the 14 remaining runner failures are retained oracle-vs-historical-
baseline discrepancies where the candidate already matches the pinned oracle. The remaining
candidate-actionable groups are:

- four parse-error files where the current compilation pipeline still invokes semantic
  checking and adds `TS2304` after syntax errors; the pinned oracle stops after syntax errors;
- two declaration/source-map output cases (`class-static-block-maps-declarations`);
- synthetic default import (`allowSyntheticDefaultImports`) binding and CommonJS transform;
- definite-assignment/generic-flow diagnostics in `control-flow-generic-types`,
  `control-flow-iteration-errors`, and `recursive-mapped-type`.

The full machine-readable counts and triage are committed at
`benchmarks/conformance/wave3-summary.json`. This is still a curated 83-case slice, not a
general TypeScript conformance percentage.
