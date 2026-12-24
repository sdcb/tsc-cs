# Experiment 0010: final overnight expanded conformance checkpoint

Date: 2026-12-23

## Inputs

- Clean current HEAD: `9754bd6`, .NET 11 Native AOT `win-x64`, 9,391,104 bytes, SHA-256
  `79B4B788867BAD65BF26C3AB432D63E381631D02A3C27974EE6BABE202B7C131`.
- Pinned oracle: `typescript-go` `89d5d5b2…`, TypeScript submodule `5848bc5157…`.
- Expanded manifest: 159 source cases, 209 configurations across the original 83 and the
  new TSX/source-map/module/library/option clusters.
- Verification: `dotnet test TypeScriptCS.slnx -c Release` passed **253/253**.

## Results

**206 executed: 85 runner passes, 121 failures, 3 explicit skips (41.3% of executed).**
Candidate-oracle parity is **95/206 (46.1%)**; the baseline builder records 27
oracle-vs-historical-baseline discrepancies separately.

The regression gate on the original 87-configuration scoped cohort passed against
`wave4-74`: zero candidate regressions, zero new skips, zero missing cases, and zero runner
integrity failures. The expanded wave is harder than the prior curated slice: 170 new-config
executions produce 52 passes and 118 failures, while the original cohort retains its strong
result.

## Distribution shift

The original 83-case curated cohort had reached 83/83 candidate-oracle parity. The new
clusters deliberately exercise areas that were not covered: TSX/JSX semantics and formatting,
source/declaration maps, Node16/Node20/NodeNext conditional exports, Node module defaults,
library augmentation, and option variations. The dominant remaining failure classes are:

- candidate emit mismatches (24 curated cases);
- missing `TS2307`/module-resolution diagnostics and emit (14+);
- missing Node module/bundling diagnostics (`TS1479`, `TS2349`, `TS1477`, `TS2301`);
- TSX diagnostics/factory/import/emit mismatches;
- source/declaration-map mapping and comment-newline mismatches;
- library declaration merging and `lib-reference` behavior.

These failures are the next implementation queue; the runner never converts them into
passes, and the regression gate prevents the original curated coverage from slipping.
