# Experiment 0008: wave-5 conformance expansion

Date: 2026-12-23

## Question

Can the curated differential conformance slice be expanded beyond the 83-case wave-4
manifest into coherent TSX/JSX, source-map/declaration-map, multi-file/module edge,
library-augmentation, and option-variation clusters, while keeping official expectations
read-only, keeping prior wave-4 configurations non-regressing under the regression gate, and
measuring exact denominators, newly exposed failures, and candidate-oracle parity against the
clean `d0b59ca` candidate?

## Inputs

- Clean candidate: commit `d0b59ca`, .NET 11 Native AOT `win-x64`, 9,394,688 bytes, SHA-256
  `265A6509DEA0008FC06B0CC89F79D556606CAB014BBE9AAD19001824D98AAFA6`.
- Oracle: pinned `typescript-go` `89d5d5b2849a0db0957065889ca58536fa6d2e4a` (`Version
  7.1.0-dev`, 29,468,672 bytes, SHA-256
  `28FF1FEF62635E80A4F9FBDDFFDBE90904F703DB3447215F137BCDD9710936E5`), pinned TypeScript
  submodule `5848bc5157b22ff7f4e3369f4645a514a433b15f`.
- Manifest: `benchmarks/conformance/manifest.json`, `wave5-expanded-curated`, SHA-256
  `121CD579A119376E64FB77A9110D8DE1F9B83ED32F0ED9BB7A47D3EE4598A206`; 159 official source
  cases expanding to 209 configurations.
- Official inventory: 12,444 `.ts`/`.tsx` cases (6,537 compiler, 5,907 conformance; 12,114
  `.ts`, 330 `.tsx`) in the pinned TypeScript submodule.
- Regression gate baseline for prior cases: `benchmarks/conformance/wave4-baseline.json`
  (`wave4-74`, schema 2, 87 configurations: 83 executed / 4 skipped; 74 overall passes, 9
  oracle-vs-official discrepancies).
- Raw evidence: `artifacts/conformance/wave5-d0b59ca/{summary,comparison,gate,inventory,results}.json`.
  Committed checkpoint: `benchmarks/conformance/wave5-baseline.json` (`wave5-81`) and
  `benchmarks/conformance/wave5-summary.json`.

## Runner and materialization changes

This wave's changes are confined to `tools/Conformance/**`, `benchmarks/conformance/**`, and
the owned conformance research/experiment documents. Official
`tests/cases/**` and `tests/baselines/reference/**` files remain read-only.

- Added recognized directives `jsx`, `jsxFactory`, `jsxFragmentFactory`, `jsxImportSource`,
  `reactNamespace`, `sourceRoot`, and `mapRoot`. `jsx` is a varyable enum limited to
  `preserve`, `react`, `react-native`, `react-jsx`, and `react-jsxdev`; string-valued
  directives preserve case, reject control characters, and map to their camel-cased tsconfig
  keys. Removed the runner-only `emitDeclarationOnly`/`declaration` combination pre-skip so
  option diagnostics come from parity testing rather than runner policy.
- Removed the TSX pre-execution skip. Safe unit materialization now accepts `.tsx`, `.mts`,
  `.cts`, `.d.mts`, `.d.cts`, and `.json` in addition to `.ts`/`.d.ts`. Embedded
  `tsconfig.json`/`jsconfig.json`, rooted/traversal paths, custom `/.lib/` fixtures, and
  symlink/link fixtures remain explicit skips. JSON units (such as `package.json`) are written
  to the project for package resolution and `resolveJsonModule` output checks but excluded
  from tsconfig `files` roots. Root selection still follows upstream `noImplicitReferences` /
  `require(` / `reference path` rules over non-JSON units.
- Added collision safety for `outDir`, `declarationDir`, and emitted declarations (including
  `.tsx`/`.mts`/`.cts` declaration names) without blocking declaration-free layouts such as
  `foo.ts` plus `foo.d.ts`.
- Expected-diagnostic parsing now ignores duplicate `!!!` squiggle lines that precede the
  `====` source-detail block in global-only official baselines, while keeping continuation
  lines and stopping at the detail block. Emit-baseline parsing now recognizes official
  declaration-map baselines where the next `//// [name]` header is glued onto a
  `//# sourceMappingURL=...` line without an intervening newline.
- The oracle exit-status check now models the pinned `typescript-go` 7.1 convention: 0 with
  no diagnostics; 2 when diagnostics have generated outputs (including check mode); 1 when
  diagnostics have skipped outputs (`noEmitOnError` or declaration emit blocked by declaration
  diagnostics). With emit enabled and no `noEmitOnError`, both 1 and 2 are accepted for the
  oracle diagnostic status while individual emit-baseline checks still apply.
- Added six deterministic selfchecks (28 total, all passing): JSX/string option expansion and
  validation, safe extension/root materialization, TSX/collision/no-source pre-execution
  skips, `!!!` expected-diagnostic handling, multi-section map-baseline loading, and glued
  declaration-map header parsing.

## Exact denominator and results

- Manifest selection: **159 source cases** expanding to **209 configurations**.
- Executed: **206**; skipped: **3**. Skips are excluded from pass and parity counts.
- Overall runner passes: **81/206 executed (39.32%)**, or **81/209 selected configurations
  (38.76%)** if skips are counted in the denominator but never as passes. Overall failures:
  **125**.
- Candidate-oracle parity (all `candidate-*` checks match the pinned oracle): **91/206
  executed (44.17%)**; candidate differs from the oracle on **115/206** executed
  configurations. The 10 overall failures where candidate-oracle parity still holds are
  oracle-vs-official baseline discrepancies (9 retained from wave 4 plus
  `emit/multifile-import-ts-before-dts`).
- Candidate matches the oracle on **10/27** configurations that also carry an
  oracle-vs-official discrepancy; the other 17 have both an oracle discrepancy and a
  candidate mismatch.

The three skips are the two retained layout probes and one removed-target variation:
`emit/es5-es2015-date-api(target=es5)` (`oracle-option-removed`),
`probe/current-directory-layout` (`unsupported-current-directory`), and
`probe/symlink-module-resolution` (`unsupported-symlink-fixture`). All 122 configurations in
the five new clusters executed with zero skips. `skip/tsx-dynamic-tag` moved from skip to
executed and now fails on candidate emit (`tsxDynamicTagName1.js` instead of the oracle's
`tsxDynamicTagName1.jsx`), which the gate classifies as newly executed rather than a
regression.

### By cluster

| Cluster | Source cases | Configurations | Passed | Failed | Skipped | Executed pass rate | Candidate-oracle parity | Oracle discrepancies |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `classes-emit` (prior) | 18 | 21 | 21 | 0 | 0 | 100.0% | 21/21 | 0 |
| `control-flow` (prior) | 12 | 12 | 11 | 1 | 0 | 91.7% | 12/12 | 1 |
| `directive-and-layout-probes` (prior) | 4 | 5 | 1 | 1 | 3 | 50.0% | 1/2 | 0 |
| `generics` (prior) | 15 | 15 | 15 | 0 | 0 | 100.0% | 15/15 | 0 |
| `library-augmentation` (new) | 15 | 15 | 1 | 14 | 0 | 6.7% | 1/15 | 0 |
| `module-edge-cases` (new) | 12 | 27 | 0 | 27 | 0 | 0.0% | 1/27 | 1 |
| `multi-file-modules` (prior) | 6 | 6 | 4 | 2 | 0 | 66.7% | 6/6 | 2 |
| `option-variations` (new) | 12 | 37 | 2 | 35 | 0 | 5.4% | 2/37 | 6 |
| `parser-recovery` (prior) | 17 | 17 | 11 | 6 | 0 | 64.7% | 17/17 | 6 |
| `source-maps` (new) | 13 | 15 | 1 | 14 | 0 | 6.7% | 1/15 | 8 |
| `tsx-jsx` (new) | 24 | 28 | 3 | 25 | 0 | 10.7% | 3/28 | 3 |
| `type-checking` (prior) | 11 | 11 | 11 | 0 | 0 | 100.0% | 11/11 | 0 |
| **Total** | **159** | **209** | **81** | **125** | **3** | **39.3% (81/206 executed)** | **91/206** | **27** |

Mode split: `check` has 100 configurations (54 passed, 44 failed, 2 skipped; 55.1% of 98
executed; candidate parity 62/98 = 63.3%); `official` has 109 configurations (27 passed, 81
failed, 1 skipped; 25.0% of 108 executed; candidate parity 29/108 = 26.9%).

### Prior wave-4 cohort vs wave-5 additions

| Cohort | Configurations | Executed | Passed | Failed | Skipped | Candidate parity | Oracle discrepancies |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Wave-4 cohort (retained IDs) | 87 | 84 | 74 | 10 | 3 | 83/84 | 9 |
| Wave-5 newly added cohort | 122 | 122 | 7 | 115 | 0 | 8/122 | 18 |

The wave-5 *newly added* cohort has seven overall passes: `parser/tsx-unclosed-tag-recovery`,
`check/tsx-jsx-fragment-factory-variations(jsx=preserve)`,
`check/tsx-jsx-fragment-factory-variations(jsx=react-native)`,
`emit/sourcemap-inline-sources`, `check/lib-module-augment-global-method`,
`variation/logical-assignment-target(target=esnext)`, and
`variation/logical-assignment-target(target=es2021)`. Its eighth candidate-parity case,
`emit/multifile-import-ts-before-dts`, matches the pinned oracle but remains overall failing
because the oracle's diagnostic spells the module path as `<project>/foo_0` while the
official baseline spells it `foo_0`. The 115 new overall failures therefore comprise 114
candidate-oracle mismatches plus that one oracle-only discrepancy.

## Newly exposed failures

The expansion exposed candidate gaps that the 83-case wave-4 slice did not measure. Detailed
per-case diagnostics and emit diffs are in `results.json` and `summary.json`; the main
patterns are:

- **TSX/JSX (25/28 failing; 3/28 pass).** The candidate parses `.tsx`, and the three passes
  show basic unclosed-tag recovery and two JSX fragment-factory check configurations. On the
  remaining configurations the candidate never wires `jsx`, `jsxFactory`, `jsxFragmentFactory`,
  `jsxImportSource`, or `reactNamespace` from project options into emission: it emits `.js`
  with preserved JSX instead of the oracle's `.jsx` output or React/automatic-runtime calls,
  and its JSX text/self-closing formatting differs. Its checker has no JSX semantic checking,
  missing diagnostics such as TS7026, TS7005, TS2322, TS2786, TS2874, TS2875, and TS2339 on
  TSX attribute/component/type-error cases; parser recovery also differs on
  `check/tsx-fragment-errors` (TS17014 position/TS2304) and `parser/tsx-parsing-error`
  (missing TS2695). `emit/tsx-external-module-preserve` and
  `emit/tsx-external-module-react` also expose multi-file JSX module emit gaps.
- **Source maps and declaration maps (14/15 failing; 1/15 pass).** Only
  `emit/sourcemap-inline-sources` matches both oracle and baseline. Candidate map bytes differ
  for source-root/map-root (`sourceRoot`/`mapRoot` ignored), try/finally skipped nodes,
  computed-property names, percent-encoded file names, isolated-modules source maps, and
  target-varied decorator maps. Declaration-map cases expose candidate declaration-map
  mapping differences (`emit/declaration-map-basic`, `emit/declaration-map-multifile`) and
  extra TS2300 duplicate-identifier diagnostics for namespace/var merging;
  `emit/declaration-map-without-declaration` shows the candidate missing the TS5069 option
  diagnostic. On `emit/sourcemap-declaration-map-targets`, the pinned oracle matches the
  official JS/declaration text for `esnext` while its map mappings differ; the candidate
  differs from the oracle in decorator JS/declaration emit and maps on all three target
  variations.
- **Module edge cases (0/27 overall passes; 1/27 candidate parity).** The candidate resolves
  some relative and bare modules, but on `node16`/`node18`/`node20`/`nodenext` package
  exports, conditional exports, pattern exports, and `resolveJsonModule`, it reports missing
  modules or wrong TS1479/TS2307/TS2823 diagnostics, emits `.js`/`.d.ts` where the oracle
  emits `.mjs`/`.cjs`/`.d.mts`/`.d.cts`, and does not copy JSON to `outDir`. Relative
  multi-file cases expose gaps in circular imports, `export =` merged modules, UMD/export
  namespace default handling, nested-directory resolution, `typeof import` declaration emit,
  and CommonJS primary-expression emit. `emit/multifile-import-ts-before-dts` is the sole
  candidate-parity configuration in this cluster; its failure is the retained oracle-vs-
  baseline module-specifier path discrepancy.
- **Library augmentation (14/15 failing; 1/15 pass).** `check/lib-module-augment-global-method`
  passes. The remaining cases expose duplicate-identifier TS2300 on builtin `Array<T>` and
  namespace/interface merges, missing or spurious diagnostics on cross-file declaration
  merging and module augmentation (for example TS2454, TS2564, TS2567, TS2307, TS2304,
  TS2339, TS2318), and declaration emit differences for `declare global` augmentation
  (`emit/lib-module-augment-global-array` adds `export {};` and an unused require). Reference
  lib preservation and `noLib` behavior also differ (`emit/lib-reference-lib-declaration-emit`,
  `emit/lib-reference-no-lib`).
- **Option variations (35/37 failing; 2/37 pass).** Only
  `variation/logical-assignment-target(target=esnext)` and `(target=es2021)` pass. The other
  variations expose missing or extra diagnostics across target-sensitive optional-chain and
  error-cause cases, strict/exact-optional-property behavior, class-field initializer scoping,
  side-effect-import checks (`noUncheckedSideEffectImports`), isolated/verbatim module-syntax
  checks, and Node module default imports. Emit-focused variations expose declaration-only
  declaration-emit differences (`variation/declaration-emit-only-strict-null`), missing legacy
  decorator metadata helpers (`variation/decorator-metadata-module`), and `.mjs`/`.cjs` output
  naming plus node default-import diagnostics (`variation/module-node-default-imports`).

## Oracle-vs-official discrepancies

The pinned oracle differs from the historical official baselines on **27 configurations**:
the 9 wave-4 discrepancies are retained unchanged, and **18 newly observed discrepancies**
are recorded by the gate and summary. None of these weaken or modify official expectations.

Newly observed diagnostic discrepancies (11 configurations):

- `check/tsx-fragment-errors`: oracle omits the baseline's TS2304 `Cannot find name 'div'` on
  the broken fragment form.
- `emit/tsx-custom-factory-invalid`: oracle reports TS18035 as a `tsconfig.json(8,27)`
  configuration diagnostic; the official baseline records a global TS18035 plus JSX
  intrinsic-element diagnostics.
- `emit/declaration-map-without-declaration`: oracle reports TS5069 at
  `tsconfig.json(8,5)` instead of the baseline's global TS5069 diagnostic.
- `emit/multifile-import-ts-before-dts`: oracle prints `typeof import("<project>/foo_0")`
  where the baseline prints `typeof import("foo_0")`.
- `variation/module-node-default-imports` (4 configurations): oracle prints
  `typeof import("<project>/mod")` where the baseline prints `typeof import("mod")`.
- `variation/target-optional-chain-instantiation(target=es2019)` and `(target=es2020)` (2
  configurations): oracle omits the baseline's TS2532 diagnostic.

Newly observed emission discrepancies (7 configurations):

- `emit/tsx-preserve-sourcemap`: JS text matches, but `file.jsx.map` mappings differ.
- `emit/declaration-map-basic`: declaration text matches, but `declarationMaps.d.ts.map`
  mappings differ.
- `emit/declaration-map-multifile`: `a.d.ts.map` mappings differ (and the official baseline's
  glued declaration-map header is now parsed correctly).
- `emit/sourcemap-computed-properties-1` and `-2`: JS text matches, but `.js.map` mappings
  differ around `debugger`.
- `emit/sourcemap-declaration-map-targets(target=esnext)`, `(target=es2022)`, and
  `(target=es2015)` (3 configurations): JS/declaration text matches on `esnext`, but
  `.js.map`/`.d.ts.map` mappings differ.

## Regression gate and pinned checkpoint

- **Regression gate vs wave-4 (`wave4-74`): PASS.** Scope: 87 baseline configurations in
  scope, 0 filtered out, 122 added. Violations: **0 candidate regressions, 0 new skips, 0
  missing expected cases, 0 runner-integrity failures**. Allowed movements: 0 fixed, 0 partial
  improvements, 1 newly executed (`skip/tsx-dynamic-tag`). Oracle discrepancies: current 27,
  baseline 9, newly observed 18, resolved 0, changed 0. The only warning is
  `manifest-sha256-differs-from-baseline`, expected because the manifest grew from 83 to 159
  source cases. Prior cohort results in the current run: 74 passed, 10 failed, 3 skipped of
  87 configurations.
- **Pinned wave-5 baseline:** `benchmarks/conformance/wave5-baseline.json` (`wave5-81`,
  schema 2) generated from the unfiltered `artifacts/conformance/wave5-d0b59ca/results.json`:
  209 configurations — 81 overall passes, 125 overall failures, 3 skips; normalized candidate
  outcomes 91 candidate-pass / 115 candidate-fail; 27 oracle discrepancies. Summary copied to
  `benchmarks/conformance/wave5-summary.json`.

## Scope boundary

This is **159 curated source cases / 209 configurations**, or 1.28% of the 12,444 official
compiler/conformance containers, not full TypeScript conformance. Three configurations are
still explicit skips and are not counted as passes; 125 executed configurations fail overall,
and 115 of those have candidate-oracle mismatches. The appropriate claim is narrower: the
wave-4 87 configurations did not regress under the regression gate, the five new clusters
execute without skips, and the new report exposes concrete candidate gaps in TSX/JSX option
and emit plumbing, source/declaration map generation, modern module resolution/emit, library
augmentation, and option-sensitive checking.
