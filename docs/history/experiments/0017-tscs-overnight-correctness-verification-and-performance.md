# Experiment 0017: tscs 11-hour correctness, verification and performance wave

Date: 2026-12-24 to 2026-12-25

Measurement snapshot: `da5afa7` (`da5afa75b599f3488ed0d505ff9e4dd266160196`),
Native AOT win-x64 unless stated otherwise.

## Question

How far can tscs move in one sustained verification-and-correctness wave without
weakening frozen gates: close the largest real-project diagnostic gaps, expand
held-out and real-project coverage, improve the harness, and establish an honest
Native AOT and four-tool performance position?

## Inputs

- Pinned oracle: `typescript-go` `89d5d5b2849a0db0957065889ca58536fa6d2e4a`,
  TypeScript submodule `5848bc5157b22ff7f4e3369f4645a514a433b15f`.
- .NET SDK/runtime: `11.0.101` / `11.0.1`; Ryzen 7 5800X, 64 GiB RAM, Windows x64.
- New frozen conformance layers generated before execution from the pinned
  12,444-case official inventory:
  - `benchmarks/conformance/heldout-20261224-stratified-v7.json` (115 configurations).
  - `benchmarks/conformance/heldout-20261225-stratified-v8.json` (95 configurations).
- New frozen real-project batch `benchmarks/real-projects/20261225-r5`:
  `ky`, `lit`, `react-hook-form`, and `class-validator`.
- Previously frozen curated manifests/baselines, held-out v1-v6, and real-project
  batches `20261223`, `20261224-r3`, and `20261224-r4` remained unchanged.
- Integrity audit: no public release document, icon/asset, package metadata,
  `.csproj` packaging setting, workflow, or pre-existing frozen baseline/manifest
  changed between `52f81d5` and `da5afa7`; the only new frozen inputs are v7, v8,
  and batch r5.

## Verification and harness upgrades

- **Deterministic held-out and real-project expansion**: frozen held-out v7/v8 and
  real-project r5 add NodeNext rooted fixtures, ESM/CJS edge cases, decorators and
  metadata, React/JSX, DOM template inference, private identifiers, import helpers,
  declaration emit, and validator decorators.
- **Output plus work-metric gates**: the paired harness now records modules,
  top-level statement/type/value counts, diagnostics, and emitted-file counts in
  addition to byte-level output fingerprints (`92027dd`).
- **Four-tool black-box benchmark runner**: `eng/competitor-bench.ps1` runs pinned
  tscs, tsgo, tsc-rs 0.9.0, and tsrs 7.1.0 with rotated/reversed interleaving,
  quiet-host checks, same-binary noise-control pairs, explicit unsupported-mode
  evidence, output gates, and a JSON/Markdown bundle (`ea1be37`).
- **Robustness harness**: `tscs-harness robustness` generates a deterministic 27-case
  corpus covering malformed UTF-8, deep nesting, long tokens, diagnostic storms,
  large flat input, 128/192-module graphs, and seed-driven TS/TSX token soup
  (`3f3a5d4`). All normal compiler exits `0-127` pass; timeouts, abnormal exits,
  and exit codes `>=128` fail.
- **Unit-test review and consolidation**: four refactor waves introduced shared
  compiler/scenario helpers and table-driven `[Theory]` data, removing about 2,094
  net lines of repeated test setup while retaining unique regression cases
  (`42329be`, `4eb5e5a`, `24ab3e1`, `005d862`). Parser/checker fuzz regression tests
  were added, and the total suite grew from 1,583 to **2,093** passing tests.

## Correctness changes landed

- **Control flow and narrowing**: captured-variable and module binding flow,
  switch-true and in-operator narrowing, optional `in` properties, aliased array and
  generic type guards, const-object discriminants, unique-symbol flow through await,
  intersection normalization, comma-expression assignments, and synchronous IIFE
  control-flow sharing.
- **Classes, decorators, and access**: class heritage cycle/arity checks, constructor
  and intersection construct signatures, super-call ordering, private identifier
  scope and conflicts, accessor inference/readonly behavior, legacy and standard
  decorator grammar/emit/source maps, abstract overload and private-field guards,
  and explicit `this` parameters.
- **Generic, conditional, mapped, and tuple inference**: deferred conditional
  inference, rest-tuple projection and packing, mapped modifiers and key filtering,
  recursive mapped/conditional depth diagnostics, intersection constructor and
  heritage members, callable-overload candidate collection, DOM/JSX contextual
  typing, lazy cache return inference, and conditional-library `globalThis` lookup.
- **Modules and emit**: NodeNext JSON modules and rooted fixtures, import attributes,
  verbatim import/export-equals diagnostics, external `tslib` helper validation,
  ESM/CJS/type-only elision, declaration serialization and portability diagnostics,
  lowered nullish conditional layout, and source-map fixes.
- **Directives and robustness**: `@ts-ignore` and `@ts-expect-error` suppression and
  unused-directive reporting, program syntax-diagnostic suppression before semantic
  checks, diagnostic storms, and malformed UTF-8 recovery.

## Verification snapshot at `da5afa7`

| Gate | Result |
| --- | --- |
| xUnit (`dotnet test TypeScriptCS.slnx -c Release --blame-hang-timeout 30s`) | **2,093 passed / 0 failed / 0 skipped**, 15 s |
| Conformance runner self-checks | **30 passed / 0 failed** |
| Curated gate (159 sources / 209 configurations) | **179 passed / 27 retained oracle-baseline discrepancies / 3 skipped**; candidate regressions 0, new skips 0, missing expected 0, integrity failures 0 |
| Held-out v1 (64 configurations) | 50 passed / 2 oracle-baseline-only failures / 12 skipped; **52/52 executed candidate-clean** |
| Held-out v2 (81 configurations) | 49 passed / 5 oracle-baseline-only failures / 27 skipped; **54/54 executed candidate-clean** |
| Held-out v3 (76 configurations) | 53 passed / 3 oracle-baseline-only failures / 20 skipped; **56/56 executed candidate-clean** |
| Held-out v4 (84 configurations) | 58 passed / 5 oracle-baseline-only failures / 21 skipped; **63/63 executed candidate-clean** |
| Held-out v5 (60 configurations) | 48 passed / 7 oracle-baseline-only failures / 5 skipped; **55/55 executed candidate-clean** |
| Held-out v6 (60 configurations) | 54 passed / 3 oracle-baseline-only failures / 3 skipped; **57/57 executed candidate-clean** |
| Held-out v7 (115 configurations) | 90 passed / 9 oracle-baseline-only failures / 16 skipped; **99/99 executed candidate-clean** |
| Held-out v8 (95 configurations) | 82 passed / 4 oracle-baseline-only failures / 9 skipped; **86/86 executed candidate-clean** |
| Held-out total v1-v8 | **635 configurations, 522 executed, 484 passed, 38 oracle-baseline-only failures, 113 visible skips, 0 candidate mismatches** |
| Robustness full, default seed `20261225` | **27/27 PASS**, 54/54 normal exits, 0 timeouts, 0 abnormal exits; 4.17 s |
| Robustness full, additional seeds `1`, `42`, `0xDEADBEEF` | **81/81 PASS**, 162/162 normal exits, 0 timeouts, 0 abnormal exits |

All 38 held-out failures and all 27 curated failures are retained
oracle-versus-official-baseline discrepancies. None is a candidate-versus-pinned-
oracle mismatch. The frozen v1-v6 cohort now executes 337/337 candidate-clean
configurations; v7/v8 add another 185/185.

### Real projects

All four frozen batches were re-run at `da5afa7` with per-batch check then emit.

| Batch | Projects | Check | Emit |
| --- | --- | --- | --- |
| `20261223` | ts-pattern, type-fest, zod, fp-ts | all PASS; diagnostics 0/0, 3/3, 2/2, 5/5 | **231 files** byte-identical; type-fest emit N/A (declaration-only) |
| `20261224-r3` | sonner, tsyringe, class-transformer, tsdoc | all PASS, 0/0 diagnostics | **173 files** byte-identical |
| `20261224-r4` | valtio, is, cmdk, floating-ui | all PASS, 0/0 diagnostics | **116 files** byte-identical |
| `20261225-r5` | ky, lit, react-hook-form, class-validator | all PASS; 0/0, 0/0, 0/0, 1/1 identical diagnostic | **722 files** byte-identical |
| **Total** | **16 projects** | **16/16 PASS** | **1,242 files byte-identical across 15 applicable projects** |

Gaps closed during the wave:

- `floating-ui`: 65 extra check diagnostics to **0**; emit remains 97/97.
- `lit`: 33 check diagnostics to **0**; emit 218/218.
- `react-hook-form`: 60 diagnostics to **0**; emit 120/120.
- `ky`: 3 diagnostics to **0**; emit 62/62.
- `type-fest`: 7 extra diagnostics to **0**; the 3 remaining diagnostics match the oracle.
- `is`: check 0/0 with its generic variadic-tuple regression fixed; emit 3/3.
- `zod`, `fp-ts`, and `class-validator`: candidate matches the oracle's existing
  diagnostics and exits.

## Native AOT paired benchmark versus pinned Go oracle

Final `da5afa7` AOT versus `tsgo`, 7 warmups + 9 samples, byte-identical output
fingerprints, and work-metric gates. Medium noise-control p95 was 9.9% (median
2.3%); version p95 was 32.8% (1.3% median) because of sub-25 ms quantization.

| Workload | Go median | C# AOT median | C# / Go | Go CPU | C# CPU | RSS C# / Go | Output/work gate |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| `version` | 22.42 ms | 20.49 ms | **0.914x** | 15.6 ms | 0.0 ms | **8.1 / 10.8 MiB** | PASS |
| `medium` | 85.38 ms | 102.51 ms | **1.201x** | 359.4 ms | 125.0 ms | **34.8 / 56.6 MiB** | PASS |
| `declarations` | 61.83 ms | 74.67 ms | **1.208x** | 234.4 ms | 62.5 ms | **33.9 / 50.8 MiB** | PASS |
| `huge-file` | 421.41 ms | 275.51 ms | **0.654x** | 593.8 ms | 250.0 ms | **102.7 / 177.9 MiB** | PASS |

Windows CPU sampling is quantized in 15.625 ms ticks, so short-workload CPU values
are approximate. Binary size is **13.98 MiB** for tscs AOT versus **28.10 MiB** for
Go (SHA-256 `2986A4D6...4803C3` versus `28FF1FEF...0936E5`).

### Direct baseline-to-final A/B

To separate code effects from cross-run host drift, `ad74a89` baseline AOT was
paired directly against final `da5afa7` with 7 warmups + 9 samples. Medium noise
control p95 was 7.1%.

| Workload | `ad74a89` median | `da5afa7` median | Final / baseline | RSS baseline / final |
| --- | ---: | ---: | ---: | ---: |
| `version` | 20.29 ms | 20.15 ms | 0.993x | 8.1 / 8.1 MiB |
| `medium` | 96.68 ms | 96.37 ms | 0.997x | 34.6 / 34.5 MiB |
| `declarations` | 74.88 ms | 74.68 ms | 0.997x | 33.9 / 33.9 MiB |
| `huge-file` | 293.28 ms | 290.25 ms | 0.990x | 102.2 / 102.7 MiB |

The correctness work between `ad74a89` and `da5afa7` added 22,528 bytes to the AOT
binary and showed no measurable throughput regression; all four ratios are within
one percent and inside paired noise.

## Four-tool black-box benchmark

Settings: 3 warmups, 7 samples, 2 noise-control pairs, 15% quiet CPU threshold,
120 s timeout, rotated/reversed interleaving. Gate: **PASS**, 252 measured samples,
12 capability probes, 3 N/A modes, 0 failures. Wall values below are medians;
output gates passed for every supported row.

| Tool | Reported version | SHA-256 |
| --- | --- | --- |
| tscs AOT | `Version 0.2.0` | `2986A4D6486DF95A99492E1E9ABDFB870C7656BFF6568713DAFB0AF30F4803C3` |
| tsgo | `Version 7.1.0-dev` | `28FF1FEF62635E80A4F9FBDDFFDBE90904F703DB3447215F137BCDD9710936E5` |
| tsc-rs 0.9.0 | `7.2.0-dev.20261208.1` | `DCC39315703F8E607F187ED1962C1A6591F371B5CDCFE5E4650867F7A7012F89` |
| tsrs 7.1.0 | `7.1.2 (tsrs 7.1.0)` | `2DA0DFDC02DB6F33277F90CFA9C4F0AA642081E26E87B63AB1463BD374E2A3F4` |

Mode support probes: tscs supports `default` only; `--fast` and `--singleThreaded`
are rejected with exit 1 (N/A evidence, not fake timings). tsgo supports `default`
and `--singleThreaded`; tsc-rs and tsrs support all three modes.

### `version` (wall / CPU / RSS median)

| Tool | Mode | Wall ms | CPU ms | RSS MiB | Gate |
| --- | --- | ---: | ---: | ---: | --- |
| tscs | default | 20.622 | 15.625 | 8.11 | PASS |
| tsgo | default | 21.575 | 0.000 | 10.75 | PASS |
| tsgo | singleThreaded | 21.355 | 15.625 | 10.77 | PASS |
| tsc-rs | default | 16.956 | 0.000 | 5.20 | PASS |
| tsc-rs | fast | 16.887 | 0.000 | 5.21 | PASS |
| tsc-rs | singleThreaded | 16.876 | 0.000 | 5.20 | PASS |
| tsrs | default | 18.157 | 0.000 | 5.88 | PASS |
| tsrs | fast | 18.087 | 0.000 | 5.88 | PASS |
| tsrs | singleThreaded | 19.386 | 15.625 | 5.89 | PASS |

### `medium` (wall / CPU / RSS median)

| Tool | Mode | Wall ms | CPU ms | RSS MiB | Gate |
| --- | --- | ---: | ---: | ---: | --- |
| tscs | default | 99.540 | 109.375 | 34.58 | PASS |
| tsgo | default | 85.662 | 234.375 | 56.74 | PASS |
| tsgo | singleThreaded | 146.041 | 140.625 | 46.58 | PASS |
| tsc-rs | default | 60.381 | 93.750 | 21.84 | PASS |
| tsc-rs | fast | 59.482 | 93.750 | 20.40 | PASS |
| tsc-rs | singleThreaded | 81.302 | 62.500 | 14.89 | PASS |
| tsrs | default | 62.200 | 109.375 | 26.42 | PASS |
| tsrs | fast | 63.792 | 109.375 | 27.24 | PASS |
| tsrs | singleThreaded | 98.033 | 78.125 | 19.16 | PASS |

### `declarations` (wall / CPU / RSS median)

| Tool | Mode | Wall ms | CPU ms | RSS MiB | Gate |
| --- | --- | ---: | ---: | ---: | --- |
| tscs | default | 80.899 | 78.125 | 33.98 | PASS |
| tsgo | default | 64.728 | 281.250 | 50.74 | PASS |
| tsgo | singleThreaded | 110.438 | 93.750 | 43.07 | PASS |
| tsc-rs | default | 45.164 | 62.500 | 21.28 | PASS |
| tsc-rs | fast | 42.688 | 62.500 | 20.41 | PASS |
| tsc-rs | singleThreaded | 56.392 | 46.875 | 15.04 | PASS |
| tsrs | default | 46.009 | 109.375 | 24.56 | PASS |
| tsrs | fast | 46.189 | 62.500 | 25.38 | PASS |
| tsrs | singleThreaded | 66.932 | 46.875 | 19.18 | PASS |

### `huge-file` (wall / CPU / RSS median)

| Tool | Mode | Wall ms | CPU ms | RSS MiB | Gate |
| --- | --- | ---: | ---: | ---: | --- |
| tscs | default | 278.878 | 250.000 | 102.97 | PASS |
| tsgo | default | 416.583 | 453.125 | 176.64 | PASS |
| tsgo | singleThreaded | 425.732 | 656.250 | 184.36 | PASS |
| tsc-rs | default | 117.834 | 93.750 | 58.33 | PASS |
| tsc-rs | fast | 116.112 | 109.375 | 58.27 | PASS |
| tsc-rs | singleThreaded | 116.046 | 109.375 | 57.18 | PASS |
| tsrs | default | 199.201 | 187.500 | 82.91 | PASS |
| tsrs | fast | 198.250 | 171.875 | 84.23 | PASS |
| tsrs | singleThreaded | 194.827 | 187.500 | 79.95 | PASS |

Honest position:

- tscs beats Go on `version` and `huge-file`, and is slower than Go on `medium`
  (about 1.16x in the interleaved run, 1.20x in the paired run) and `declarations`
  (about 1.21-1.25x).
- tscs is faster than `tsgo --singleThreaded` on `medium` (99.5 vs 146.0 ms) and
  `declarations` (80.9 vs 110.4 ms), and roughly ties `tsrs --singleThreaded` on
  `medium` (99.5 vs 98.0 ms).
- Rust `default`/`fast` modes lead on `medium` and `declarations` by roughly
  1.6-1.9x against tscs; tsc-rs leads `huge-file` by about 2.4x. tscs RSS is below
  Go on all four workloads but above both Rust compilers.
- Competitor-run medium noise-control p95 was 20.5%, declarations 10.2%, and
  huge-file 1.1%. Even though every quiet gate passed, these numbers are a
  calibration of current position rather than a claim about sub-percent ordering.

## Rejected or narrowed experiments

- **Laplace relation-key allocation probe**: reduced component allocations by
  approximately 63.6-73.6%, but direct A/B against `ad74a89` measured
  `version 1.0224x`, `medium 1.0073x`, `declarations 1.0045x`, `huge-file 0.9967x`.
  No end-to-end gain survived noise, so the change was reverted.
- **ActivePairSet probe (Faraday)**: replaced the pooled `HashSet<ComparisonPair>`
  with a 128-slot open-addressed active set plus strict LIFO removal, and reused
  one shared-symbol instantiation key. Its isolated worktree passed 2,096 tests and
  the curated gate, but paired A/B against `da5afa7` measured `version 1.0203x`,
  `medium 1.0035x`, `declarations 1.0034x`, `huge-file 0.9905x` (medium noise p95
  14.5%). The check-workload gain did not survive noise and medium/declarations
  trended slower, so the patch was not merged.
- **Checker duplicate-relation probe (Jason)**: returned the already validated
  object/reduced target from `WidenForAssignmentPreservingUniqueSymbols` instead of
  calling `WidenForAssignment` and repeating the same relation. Its worktree passed
  2,093 tests and the curated gate, but A/B measured `version 1.0320x`,
  `medium 0.9956x`, `declarations 0.9945x`, `huge-file 0.9898x` (medium noise p95
  7.1%). Sub-one-percent movement was not distinguishable from paired noise and was
  not merged.
- **Kuhn AOT probe**: gain was inside paired noise and was not retained.
- **Broad unconstrained generic mixed-overload retention**: broke `Array.reduce`;
  replaced with narrower candidate preservation.
- **`Object.fromEntries` / single-parameter overload family**: regressed
  `Object.entries` and floating-ui; reverted/narrowed.
- **Broad literal-union preservation**: broke template-literal regression tests and
  was narrowed to contextual literal slots.
- **Early speculative conditional TS2589 suppression**: hid real recursion; narrowed
  to `InferTypePlaceholder`.
- **Early mapped-intersection materialization**: caused type-fest false positives;
  deferred/materialized only at explicit relation boundaries.
- **Initial `@ts-expect-error` suppression pipeline**: produced a +85 type-fest
  regression until directive validation, unused-report timing, and program syntax
  suppression were aligned.

## Profile and next-wave design

`eng/profile.ps1` was run on final code for `medium` and `declarations` using the
CoreCLR build because `dotnet-trace` cannot attach to the Native AOT executable.
Each trace is one invocation and is directional; main-thread inclusive shares below
are fractions of sampled thread time, not CPU utilization. Wall times in these
profile runs (CoreCLR 349 ms / 345 ms versus Go 84 ms / 62 ms) are not mixed into
AOT performance claims.

| Main-thread inclusive frame | `medium` | `declarations` |
| --- | ---: | ---: |
| `Compiler.CompileProject` | 71.71% | 87.30% |
| `Checker.Check` | 42.18% | 53.17% |
| `Checker.ResolveTopLevelValueTypes` | 36.62% | 38.38% |
| `TypeRelations.IsAssignableTo` | 23.73% | 30.83% |
| `TypeRelations.IsAssignableToCore` | 16.75% | 26.29% |
| `Checker.CheckObjectLiteralWithContext` | 19.73% | 19.00% |
| `HashSet<ComparisonPair>.Add` | 14.21% | 21.26% |
| `Buffer.BulkMoveWithWriteBarrier` | 15.63% | 21.90% |
| `Parallel.For` (inline work on main thread) | 27.45% | 18.55% |
| `Compiler.EmitFiles` | 17.16% | 8.49% |
| `ModuleLinkContext.BindModules` | 6.95% | 11.80% |

The traces (ignored, local) are in `artifacts/profiles/20261225-medium/` and
`artifacts/profiles/20261225-declarations/`. The main actionable signal is that
relation checking and its active-pair set dominate both check-heavy workloads:
`HashSet<ComparisonPair>.Add` and `Buffer.BulkMoveWithWriteBarrier` each appear in
roughly a fifth of `declarations` main-thread inclusive time and in the mid-teens on
`medium` (the frames overlap in the call tree, so the shares are not additive). This
matches the Laplace experiment's allocation counts but explains why shrinking the
key alone did not improve wall time: growth, probing, copying, and churn matter more
than payload size.

Recommended order for the next wave:

1. **Relation active-set spike**: replace per-call `HashSet<ComparisonPair>` growth
   with a small-capacity open-addressed or pooled active set that preserves exact
   cycle/memo semantics, then gate on Native AOT paired A/B. This is the smallest
   change with the largest profile signal.
2. **Shared type-store / contextual relation work**: inspect repeated
   `ResolveTopLevelValueTypes` and `CheckObjectLiteralWithContext` relation calls;
   cache only immutable instantiated relations with explicit invalidation. Do not
   broadly memoize mutable flow or deferred types.
3. **Parallel checker feasibility**: `Checker.Check` remains mostly main-thread work
   while `Parallel.For` already covers other phases. Prototype file-local resolution
   with a read-only shared library type store and compare end-to-end AOT wall/CPU
   before committing to architectural churn.
4. **Arena / index-handle spike**: reserve a bounded 1.5-2 hour isolated branch only
   after the active-set work, with rollback criteria and the same output/work gates.
5. **AOT-side sampling**: establish ETW/platform profiling for the AOT binary so
   future changes target AOT layout rather than CoreCLR frames.

## Reproduction

```powershell
dotnet test TypeScriptCS.slnx -c Release --no-restore --nologo --blame-hang-timeout 30s
pwsh -NoProfile -File eng/conformance.ps1 -Mode selfcheck -NoBuild
pwsh -NoProfile -File eng/conformance.ps1 -Mode run -NoBuild -Candidate artifacts/publish/win-x64-aot/tsc-cs.exe -Oracle artifacts/tools/tsgo.exe -OutputDirectory artifacts/conformance/final-curated -Gate
pwsh -NoProfile -File eng/conformance.ps1 -Mode run -Manifest benchmarks/conformance/heldout-20261225-stratified-v8.json -NoBuild -Candidate artifacts/publish/win-x64-aot/tsc-cs.exe -Oracle artifacts/tools/tsgo.exe -OutputDirectory artifacts/conformance/final-v8 -Baseline ''
pwsh -NoProfile -File eng/real-projects.ps1 -Mode run -Batch 20261225-r5 -ProjectRoot C:\Users\sdfly\scratch\tscs-real-projects-20261225-r5 -Variant check -OutputDirectory artifacts/real-projects/final-r5-check -TimeoutSeconds 180 -FailOnDifference
pwsh -NoProfile -File eng/real-projects.ps1 -Mode run -Batch 20261225-r5 -ProjectRoot C:\Users\sdfly\scratch\tscs-real-projects-20261225-r5 -Variant emit -OutputDirectory artifacts/real-projects/final-r5-emit -TimeoutSeconds 180 -FailOnDifference
tools/Harness/bin/Release/net11.0/tscs-harness.exe robustness --oracle artifacts/tools/tsgo.exe --candidate artifacts/publish/win-x64-aot/tsc-cs.exe --profile full --output artifacts/harness-robustness-final
pwsh -NoProfile -File eng/benchmark.ps1 -Oracle artifacts/tools/tsgo.exe -Samples 9 -Warmups 7 -OutputDirectory artifacts/benchmarks/final
pwsh -NoProfile -File eng/competitor-bench.ps1 -Workloads version,medium,declarations,huge-file -HarnessFixtureRoot artifacts/benchmarks/final -Warmups 3 -Samples 7 -NoiseControlPairs 2 -FailIfBusy -Label final -OutputDirectory artifacts/competitors/results/competitors-final
```

Artifacts from the measured run are ignored and local to the workstation:

- `artifacts/conformance/final-da5afa7-*`
- `artifacts/real-projects/final-da5afa7-*`
- `artifacts/harness-robustness-final-da5afa7/`
- `artifacts/benchmarks/final-da5afa7/`
- `artifacts/benchmarks/final-ab-ad74a89-da5afa7/`
- `artifacts/benchmarks/ab-active-set/` and `artifacts/benchmarks/ab-checker-hotpath/`
- `artifacts/competitors/results/competitors-final-da5afa7/`

## Remaining gaps

- The full 12,444-case official corpus has not been exhaustively executed; held-out
  v1-v8 are bounded stratified samples with 113 visible skips for unsupported
  directives, removed options, and custom/embedded fixtures. Candidate parity on
  all 522 executed cases is strong evidence, not proof of complete TypeScript parity.
- Sixty-five retained failures across curated plus held-out (27 + 38) are retained
  oracle-versus-official discrepancies. They remain visible and must not be silently converted
  into candidate passes when official baselines change.
- `medium` and `declarations` remain about 1.2x Go and roughly 1.6-1.9x slower than
  Rust default/fast modes. The likely next gains are a parallel checker or shared
  type-store/cache work, followed by an isolated arena/index-handle spike only after
  profiling proves the payoff.
- Watch mode, incremental/build mode, a language-service/LSP surface, and full
  compiler-API compatibility remain outside this wave. Native AOT is the performance
  target; CoreCLR is not claimed to be competitive.
- tscs does not yet implement `--fast` or `--singleThreaded`; those modes remain
  explicitly N/A in the comparison bundle.
