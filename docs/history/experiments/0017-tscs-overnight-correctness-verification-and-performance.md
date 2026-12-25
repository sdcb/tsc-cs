# Experiment 0017: tscs 11-hour correctness, verification and performance wave

Date: 2026-12-24 to 2026-12-25

Measurement snapshot: `e19b8cf` (`e19b8cfbf8c7d8ebedf2d6465ba39523273c17bf`),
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
  changed between `52f81d5` and `e19b8cf`; the only new frozen inputs are v7, v8,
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
  were added, and the total suite grew from 1,583 to **2,096** passing tests.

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
- **Object-literal allocation hot path** (`e19b8cf`): `CheckObjectLiteralWithContext`
  now lazily allocates spread/excess spans, computed-key collections, and symbol
  name sets only when needed, and promotes property name lookup to an ordinal index
  after eight properties. Spread overwrite, excess-property diagnostics, duplicate
  order, and computed index-signature types are preserved by regression tests.

## Verification snapshot at `e19b8cf`

| Gate | Result |
| --- | --- |
| xUnit (`dotnet test TypeScriptCS.slnx -c Release --blame-hang-timeout 30s`) | **2,096 passed / 0 failed / 0 skipped**, 19 s |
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
| Robustness full, default seed `20261225` | **27/27 PASS**, 54/54 normal exits, 0 timeouts, 0 abnormal exits; 4.90 s |
| Robustness full, additional seeds `1`, `42`, `0xDEADBEEF` | **81/81 PASS**, 162/162 normal exits, 0 timeouts, 0 abnormal exits |
| Robustness exploratory seeds (`3`, `7`, `99`, `123`, `777`, `1024`, `2024`, `31337`, `65535`, `123456`, `987654321`, `4294967295`) | **324/324 PASS**, 648/648 normal exits, 0 timeouts, 0 abnormal exits |

All 38 held-out failures and all 27 curated failures are retained
oracle-versus-official-baseline discrepancies. None is a candidate-versus-pinned-
oracle mismatch. The frozen v1-v6 cohort now executes 337/337 candidate-clean
configurations; v7/v8 add another 185/185.

Clean-checkout reproducibility: a fresh detached worktree at `e19b8cf` restored
all projects from scratch, built, and passed the same **2,096 tests** (15 s).
Across all 16 tested robustness seeds, the deterministic corpus completed **432/432
cases and 864/864 normal exits** with zero timeouts or abnormal exits.

### Real projects

All four frozen batches were re-run at `e19b8cf` with per-batch check then emit.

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

Final `e19b8cf` AOT versus `tsgo`, 7 warmups + 9 samples, byte-identical output
fingerprints, and work-metric gates. Medium noise-control p95 was 9.3% (median
2.5%); version p95 was 31.9% (1.9% median) because of sub-25 ms quantization.

| Workload | Go median | C# AOT median | C# / Go | Go CPU | C# CPU | RSS C# / Go | Output/work gate |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| `version` | 20.20 ms | 19.24 ms | **0.952x** | 15.6 ms | 0.0 ms | **7.9 / 10.8 MiB** | PASS |
| `medium` | 78.41 ms | 94.36 ms | **1.203x** | 203.1 ms | 125.0 ms | **34.8 / 56.6 MiB** | PASS |
| `declarations` | 62.37 ms | 72.08 ms | **1.156x** | 125.0 ms | 93.8 ms | **33.7 / 50.6 MiB** | PASS |
| `huge-file` | 416.06 ms | 263.83 ms | **0.634x** | 453.1 ms | 234.4 ms | **91.9 / 176.6 MiB** | PASS |

Windows CPU sampling is quantized in 15.625 ms ticks, so short-workload CPU values
are approximate. Binary size is **13.99 MiB** (14,664,704 bytes) for tscs AOT
versus **28.10 MiB** for Go (SHA-256 `E4E19CDA...8F8A9A6` versus
`28FF1FEF...0936E5`).

### Direct baseline-to-final A/B

To separate code effects from cross-run host drift, `ad74a89` baseline AOT was
paired directly against final `e19b8cf` with 7 warmups + 9 samples. Medium noise
control p95 was 10.0%.

| Workload | `ad74a89` median | `e19b8cf` median | Final / baseline | RSS baseline / final |
| --- | ---: | ---: | ---: | ---: |
| `version` | 19.50 ms | 19.88 ms | 1.020x | 8.1 / 7.9 MiB |
| `medium` | 94.39 ms | 95.62 ms | 1.013x | 34.8 / 34.8 MiB |
| `declarations` | 72.22 ms | 72.54 ms | 1.004x | 33.8 / 33.8 MiB |
| `huge-file` | 275.08 ms | 262.19 ms | **0.953x** | 91.9 / 102.3 MiB |

The correctness work between `ad74a89` and `e19b8cf` added 23,552 bytes to the AOT
binary, left `medium`/`declarations` within about 1.3% (inside paired noise), and
cut `huge-file` by 4.7%.

The object-literal allocation optimization was also paired directly against the
preceding `da5afa7` binary. A 9-sample run measured `version 1.0203x`,
`medium 0.991x`, `declarations 0.998x`, `huge-file 0.962x` (medium p95 16.1%).
A 15-sample clean confirmation (medium p95 7.7%) measured `version 1.027x`,
`medium 0.985x`, `declarations 1.011x`, `huge-file 0.941x`. The repeated 3.8-5.9%
`huge-file` gain and output/work parity justified keeping the change.

## Four-tool black-box benchmark

Settings: 3 warmups, 7 samples, 2 noise-control pairs, 15% quiet CPU threshold,
120 s timeout, rotated/reversed interleaving. Gate: **PASS**, 252 measured samples,
12 capability probes, 3 N/A modes, 0 failures. Wall values below are medians;
output gates passed for every supported row.

| Tool | Reported version | SHA-256 |
| --- | --- | --- |
| tscs AOT | `Version 0.2.0` | `E4E19CDA2D453B244628D399C2B1D80133DEEB18CA90925A350BAE0868F8A9A6` |
| tsgo | `Version 7.1.0-dev` | `28FF1FEF62635E80A4F9FBDDFFDBE90904F703DB3447215F137BCDD9710936E5` |
| tsc-rs 0.9.0 | `7.2.0-dev.20261208.1` | `DCC39315703F8E607F187ED1962C1A6591F371B5CDCFE5E4650867F7A7012F89` |
| tsrs 7.1.0 | `7.1.2 (tsrs 7.1.0)` | `2DA0DFDC02DB6F33277F90CFA9C4F0AA642081E26E87B63AB1463BD374E2A3F4` |

Mode support probes: tscs supports `default` only; `--fast` and `--singleThreaded`
are rejected with exit 1 (N/A evidence, not fake timings). tsgo supports `default`
and `--singleThreaded`; tsc-rs and tsrs support all three modes.

### `version` (wall / CPU / RSS median)

| Tool | Mode | Wall ms | CPU ms | RSS MiB | Gate |
| --- | --- | ---: | ---: | ---: | --- |
| tscs | default | 20.311 | 0.000 | 8.09 | PASS |
| tsgo | default | 21.781 | 15.625 | 10.82 | PASS |
| tsgo | singleThreaded | 20.902 | 15.625 | 10.74 | PASS |
| tsc-rs | default | 16.433 | 0.000 | 5.20 | PASS |
| tsc-rs | fast | 16.246 | 15.625 | 5.21 | PASS |
| tsc-rs | singleThreaded | 16.532 | 15.625 | 5.20 | PASS |
| tsrs | default | 17.067 | 0.000 | 5.88 | PASS |
| tsrs | fast | 18.236 | 0.000 | 5.89 | PASS |
| tsrs | singleThreaded | 18.165 | 0.000 | 5.88 | PASS |

### `medium` (wall / CPU / RSS median)

| Tool | Mode | Wall ms | CPU ms | RSS MiB | Gate |
| --- | --- | ---: | ---: | ---: | --- |
| tscs | default | 101.916 | 109.375 | 34.83 | PASS |
| tsgo | default | 88.587 | 203.125 | 56.73 | PASS |
| tsgo | singleThreaded | 147.095 | 140.625 | 47.41 | PASS |
| tsc-rs | default | 63.526 | 140.625 | 21.78 | PASS |
| tsc-rs | fast | 60.419 | 62.500 | 20.38 | PASS |
| tsc-rs | singleThreaded | 87.230 | 62.500 | 14.89 | PASS |
| tsrs | default | 62.328 | 156.250 | 26.41 | PASS |
| tsrs | fast | 63.593 | 109.375 | 27.18 | PASS |
| tsrs | singleThreaded | 97.082 | 93.750 | 19.21 | PASS |

### `declarations` (wall / CPU / RSS median)

| Tool | Mode | Wall ms | CPU ms | RSS MiB | Gate |
| --- | --- | ---: | ---: | ---: | --- |
| tscs | default | 76.703 | 78.125 | 33.93 | PASS |
| tsgo | default | 65.986 | 281.250 | 51.13 | PASS |
| tsgo | singleThreaded | 112.887 | 93.750 | 42.90 | PASS |
| tsc-rs | default | 44.533 | 31.250 | 21.33 | PASS |
| tsc-rs | fast | 42.595 | 46.875 | 20.36 | PASS |
| tsc-rs | singleThreaded | 57.809 | 46.875 | 15.04 | PASS |
| tsrs | default | 46.955 | 109.375 | 24.60 | PASS |
| tsrs | fast | 46.479 | 62.500 | 25.38 | PASS |
| tsrs | singleThreaded | 68.037 | 62.500 | 19.18 | PASS |

### `huge-file` (wall / CPU / RSS median)

| Tool | Mode | Wall ms | CPU ms | RSS MiB | Gate |
| --- | --- | ---: | ---: | ---: | --- |
| tscs | default | 262.523 | 250.000 | 91.88 | PASS |
| tsgo | default | 413.125 | 437.500 | 158.38 | PASS |
| tsgo | singleThreaded | 429.725 | 421.875 | 183.89 | PASS |
| tsc-rs | default | 117.457 | 93.750 | 58.32 | PASS |
| tsc-rs | fast | 116.509 | 109.375 | 58.39 | PASS |
| tsc-rs | singleThreaded | 119.421 | 109.375 | 57.28 | PASS |
| tsrs | default | 197.847 | 187.500 | 82.78 | PASS |
| tsrs | fast | 201.474 | 187.500 | 84.34 | PASS |
| tsrs | singleThreaded | 199.274 | 187.500 | 79.93 | PASS |

Honest position:

- tscs beats Go on `version` and `huge-file`, and is slower than Go on `medium`
  (about 1.15x in the interleaved run, 1.20x in the paired run) and `declarations`
  (about 1.16x in both runs).
- tscs is faster than `tsgo --singleThreaded` on `medium` (101.9 vs 147.1 ms) and
  `declarations` (76.7 vs 112.9 ms), and close to `tsrs --singleThreaded` on
  `medium` (101.9 vs 97.1 ms).
- Rust `default`/`fast` modes lead on `medium` and `declarations` by roughly
  1.6-1.7x against tscs; tsc-rs leads `huge-file` by about 2.2x and tsrs by 1.3x.
  tscs RSS is below Go on all four workloads but above both Rust compilers.
- Competitor-run medium noise-control p95 was 3.8%, declarations 3.2%, and
  huge-file 2.9%. These are the tightest quiet-controlled competitor numbers of
  the wave; the paired benchmark still governs the Go ratios.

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
  trended slower, so the patch was not merged. A follow-up revision split the
  active-set entries into separate `object?[] _sources/_targets` and hash/slot
  arrays to avoid `ComparisonPair[]` struct copies; combined with `e19b8cf` it
  passed 2,099 tests, but A/B measured `version 1.025x`, `medium 1.010x`,
  `declarations 0.997x`, `huge-file 0.984x` (medium p95 8.7%). The ~1.6%
  `huge-file` trend was still inside noise and did not justify the added invariant.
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

`eng/profile.ps1` was run on `da5afa7` for `medium` and `declarations` using the
CoreCLR build because `dotnet-trace` cannot attach to the Native AOT executable.
Each trace is one invocation and is directional; main-thread inclusive shares below
are fractions of sampled thread time, not CPU utilization. Wall times in these
profile runs (CoreCLR 349 ms / 345 ms versus Go 84 ms / 62 ms) are not mixed into
AOT performance claims. The final `e19b8cf` change subsequently removed eager
object-literal container allocations and improved `huge-file` by 4.7% versus
`ad74a89`; the checker profile still identifies the next structural targets.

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
than payload size. The later Faraday `ActivePairSet` probe confirmed that replacing
the pooled `HashSet` alone does not produce an end-to-end check-workload gain.
A final `huge-file` trace at `e19b8cf` attributed about 29% of main-thread sample
time to `Buffer.BulkMoveWithWriteBarrier` beneath `HashSet<ComparisonPair>.Add`, but
the revised separated-array active set improved AOT `huge-file` by only ~1.6%.
That is a useful warning that CoreCLR frame attribution cannot be translated
directly into AOT payoff without paired measurement.

Recommended order for the next wave:

1. **Relation-key and immutable relation reuse**: after the rejected active-set and
   duplicate-relation probes, target the remaining `InstantiationComparisonKey` /
   relation-key allocations and repeatable immutable-pair relations rather than
   another set-container rewrite. Validate with AOT paired A/B and output gates.
2. **Shared type-store / contextual relation work**: inspect repeated
   `ResolveTopLevelValueTypes` and object-literal contextual relation calls; cache
   only immutable instantiated relations with explicit invalidation. Do not
   broadly memoize mutable flow or deferred types.
3. **Parallel checker feasibility**: `Checker.Check` remains mostly main-thread work
   while `Parallel.For` already covers other phases. Prototype file-local resolution
   with a read-only shared library type store and compare end-to-end AOT wall/CPU
   before committing to architectural churn.
4. **Arena / index-handle spike**: reserve a bounded 1.5-2 hour isolated branch after
   the relation/type-store experiments, with rollback criteria and the same
   output/work gates.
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

- `artifacts/conformance/final-e19b8cf-*`
- `artifacts/real-projects/final-e19b8cf-*`
- `artifacts/harness-robustness-final-e19b8cf/` plus the three additional seed directories
- `artifacts/benchmarks/final-e19b8cf/`
- `artifacts/benchmarks/final-ab-ad74a89-e19b8cf/`
- `artifacts/benchmarks/ab-active-set{,-v2}/`, `ab-checker-hotpath/`, and
  `ab-object-literal-alloc{,-confirm}/`
- `artifacts/competitors/results/competitors-final-e19b8cf/`

## Remaining gaps

See [the 2026-12-25 remaining-gaps handoff](../../research/remaining-gaps-20261225.md)
for the concise next-wave backlog and exploratory mismatch clusters.

- The full 12,444-case official corpus has not been exhaustively executed; held-out
  v1-v8 are bounded stratified samples with 113 visible skips for unsupported
  directives, removed options, and custom/embedded fixtures. Candidate parity on
  all 522 executed cases is strong evidence, not proof of complete TypeScript parity.
- An unfrozen exploratory re-sample generated with `heldout-v8.ps1` using seed
  `tscs-exploratory-20261225-0743` (78 sources / 105 configurations, one source
  overlapping v8; output kept only under ignored
  `artifacts/conformance/exploratory-v9-run/`) measured **66 passed / 25 failed /
  14 skipped** (91 exercised, 72.5%): all 25 failed configurations had candidate
  diagnostic mismatches and 13 also differed on exit code. Failures span classes,
  control flow, parser, conditional, mapped, JSX, ESM, decorators, generics, and
  type/index-signature cases. The `ad74a89` baseline produced identical per-case
  statuses (66/25/14), so this sample exposes pre-existing gaps rather than a
  regression from the wave. It is intentionally not frozen or counted as a gate
  after observation; it is the clearest evidence that parity is still sample-dependent
  despite clean pre-registered v1-v8.
- Sixty-five retained failures across curated plus held-out (27 + 38) are retained
  oracle-versus-official discrepancies. They remain visible and must not be silently converted
  into candidate passes when official baselines change.
- `medium` and `declarations` remain about 1.15-1.20x Go and roughly 1.6-1.7x slower
  than Rust default/fast modes. The likely next gains are a parallel checker or shared
  type-store/cache work, followed by an isolated arena/index-handle spike only after
  profiling proves the payoff.
- Watch mode, incremental/build mode, a language-service/LSP surface, and full
  compiler-API compatibility remain outside this wave. Native AOT is the performance
  target; CoreCLR is not claimed to be competitive.
- tscs does not yet implement `--fast` or `--singleThreaded`; those modes remain
  explicitly N/A in the comparison bundle.
- An exploratory object-literal differential probe outside the frozen gates found
  three visible residual gaps that were not changed during final freeze:
  - Duplicate property names (`TS1117`) are not implemented: `{ a: 1, a: 2 }`
    assigned to `{ a?: number }` exits 0 while the oracle reports `TS1117`; when the
    duplicate is also excess, candidate reports `TS2353` at the later span and omits
    `TS1117`.
  - Spread-overwrite `TS2783` is missed on the top-level `const` contextual object
    path when the target has two or more properties and the whole object is
    assignable: `const v: { a?: number; b?: number } = { a: 1, ...input }` exits 0
    while the oracle reports `TS2783`. The `reportMemberErrors: false` path must be
    refined so whole-object reporting does not suppress overwrite diagnostics.
  - Declaration emit for ambient computed string/number/symbol keys differs from the
    oracle: candidate elides the non-exported ambient key declarations and collapses
    the numeric computed key that the oracle prints twice; JavaScript emit matches.
    Local repros remain under ignored
    `artifacts/object-literal-probes-e19b8cf-2/` and `artifacts/object-literal-mini2/`.
    The same three outcomes reproduce with the `ad74a89` baseline binary, confirming
    they predate the final `e19b8cf` allocation change.
