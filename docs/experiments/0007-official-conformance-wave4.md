# Experiment 0007: curated candidate-oracle parity

Date: 2026-12-23

## Question

After the source/declaration-map and final generic/flow/synthetic-import waves, does the
candidate match the pinned Go oracle on every executed configuration in the 83-case curated
manifest without regressing prior passes?

## Inputs

- Clean candidate: commit `d0b59ca`, .NET 11 Native AOT `win-x64`, 9,394,688 bytes, SHA-256
  `265A6509DEA0008FC06B0CC89F79D556606CAB014BBE9AAD19001824D98AAFA6`.
- Clean verification: `dotnet test TypeScriptCS.slnx -c Release` passed **237/237**.
- Oracle: pinned `typescript-go` `89d5d5b2…` and TypeScript submodule `5848bc5157…`.
- Manifest: 83 source cases expanding to 87 configurations; 83 executed, 4 explicitly skipped.

## Results

- **Candidate vs pinned oracle: 83/83 executed configurations match.** Diagnostics, exit
  codes, emitted artifacts, and residual output all agree.
- **Runner passes: 74; runner failures: 9; skips: 4.** Every remaining runner failure is
  `oracle-diagnostics-match-baseline`: the pinned oracle differs from the historical official
  baseline, and the candidate deliberately matches the pinned oracle. The nine retained
  discrepancies are recorded in `summary.json` and `comparison.json`; no expected baseline
  was weakened.
- **Regression gate: PASS** against `wave3-baseline.json`: zero candidate regressions, zero
  new skips, zero missing expected cases, zero runner-integrity failures, ten fixed cases.
- Against the initial wave-1 cohort, the pass rate moved from 5/32 to 32/35 (91.4%), with
  zero regressions. The complete expanded cohort has 42/48 passes in newly added cases.

Raw evidence: `artifacts/conformance/wave4-d0b59ca/{summary,comparison,results,gate}.json`;
committed baseline and summary: `benchmarks/conformance/wave4-baseline.json` and
`wave4-summary.json`.

## Scope boundary

This is 83 curated cases, not the whole TypeScript language. The next phase must expand
manifest coverage, especially TSX/JSX, source maps, multi-file layouts, library declarations,
remaining syntax/recovery, and real projects, while using the new regression gate for every
wave.
