# Experiment 0018: tscs structural performance sprint

Date: 2026-12-25

Code snapshot: `73bd21e851a7d9da6ec47e3e34c312726c7c0216`, built from the
published `v0.3.0` baseline `0de1a67` in the same source tree.

## Question

Can a profile-driven performance sprint move the independent C#/.NET Native AOT
implementation from the `v0.3.0` baseline to a materially faster position while
keeping every frozen correctness gate unchanged, and produce a quiet-host,
four-tool performance result that is credible enough to defend publicly?

The sprint did not chase exhaustive TypeScript parity or new language features.
It kept the existing frozen gates as a hard boundary, concentrated on measured
hot paths, and retained only changes with a repeatable end-to-end benefit.

## Measurement protocol

Development A/B runs were performed on the Ryzen 7 5800X workstation treating it
as a work machine, where transient process noise was high. Final performance
numbers were therefore collected on the quieter LAN host `3800X`
(`192.168.1.4`), whose CPU was upgraded in place and is actually an
**AMD Ryzen 9 5950X** (16 cores / 32 logical processors, fixed 3401 MHz), 128 GiB
RAM, Windows Server 2025 Datacenter 10.0.26100. The host was idle (about 2% CPU
before measurement) and the competitor runner completed every quiet gate at
0-1.4% system CPU. Machine names and historical `v0.3.0` results from the 5800X
are kept separate; numbers from the two machines are not mixed.

The `v0.3.0` tag, intermediate `e3a6ad4` snapshot, and final `73bd21e` snapshot
were all built on the development workstation with .NET SDK 11.0.101 and
published as `win-x64` Native AOT executables. The 3800X executed those native
binaries and the pinned Go/Rust black-box binaries; no compiler source was copied
from a competitor. The harness and competitor runner ran on the pinned inputs
recorded in the bundles. All four worked workloads passed byte-level output and
work-metric gates.

Tool binaries for the final four-tool run:

| Tool | Version | SHA-256 | Bytes |
| --- | --- | --- | ---: |
| tscs AOT (`73bd21e`) | `Version 0.3.0` | `DF2B6CD5A63ABE12596CC2544E15EEE42ECE12338502EBED7E748767E58CB3D0` | 14,704,128 |
| tsgo | `Version 7.1.0-dev` | `28FF1FEF62635E80A4F9FBDDFFDBE90904F703DB3447215F137BCDD9710936E5` | 29,468,672 |
| tsc-rs 0.9.0 | `7.2.0-dev.20261208.1` | `DCC39315703F8E607F187ED1962C1A6591F371B5CDCFE5E4650867F7A7012F89` | 12,106,240 |
| tsrs 7.1.0 | `7.1.2 (tsrs 7.1.0, microsoft/TypeScript@715a8bf8d11b)` | `2DA0DFDC02DB6F33277F90CFA9C4F0AA642081E26E87B63AB1463BD374E2A3F4` | 25,556,480 |

## Accepted changes

The sprint contains four compiler-side commits on top of `v0.3.0`:

| Commit | Change | Kept because |
| --- | --- | --- |
| `4178f2c` | Reuse contextual object-literal assignability proofs | Removes duplicate relation work for already-certified object literals; retained after A/B against `0de1a67` and full gates. |
| `ec61ab4` | Check eligible isolated modules in parallel | File-local checker eligibility, a single-thread shared-type warmup, guarded read-only bundled-library access, concurrent export lookup cache, atomic identity hashing; stable phase gain and fallback to the serial checker for every non-qualifying module. |
| `e3a6ad4` | Fast-path certified literal object declarations | Exact direct-property primitive/array literal matches avoid a second contextual check and whole-object relation; mismatches and complex shapes fall back to the existing checker. |
| `73bd21e` | Parser, checker grammar/type-resolution, and JavaScript emit hot paths | The combined patch measured faster on quiet A/B and preserved all frozen output/diagnostic gates. |

`73bd21e` consists of bounded changes in three disjoint source areas:

- **Checker and type resolution**: a 256-entry, source-span-keyed cache for pure
  keyword-only inline object types (`{ count: number; text: string }` shapes),
  returning a fresh `ObjectType` and fresh per-occurrence `TsProperty` spans so
  alias display names and relation/declaration state cannot leak across uses;
  ASCII identifier comparison for the literal fast path without decoding every
  property name; removal of array-literal LINQ closures; a depth-limited
  no-stack fast path for trivially grammar-checked literal expressions; and
  conservative whole-source substring guards before ForInOf, interface-implicit-any,
  and class-heritage scans.
- **Parser and scanner**: inline ASCII whitespace/line-break trivia runs, a decimal
  integer fast path with fallback for separators/exponents/suffixes, packed
  keyword suffix matching, common type-member continuation lookahead, and a
  syntax-kind top-level module-flag switch. The keyword suffix table is covered by
  a test that scans every `SyntaxKind.IsKeyword()` value and near-miss suffixes.
- **JavaScript emit**: one `Parallel.For` emit pass with source-ordered result
  collection, locked `HashSet` output-directory tracking, direct decoding into
  the pooled `CodeWriter` buffer, guarded raw identifier/literal and simple
  object-literal fast paths, first-emission/feature reset skipping, enum prefilter,
  word-level source prefilters, and `SearchValues` line-break scanning. Comments,
  source maps, transforms and CJS plans retain the existing slow paths.

The unit suite grew from **2,096** tests at `e19b8cf` to **2,122** at the final
snapshot, including 18 new focused tests in `73bd21e` and the regression tests
from the earlier accepted commits.

## Quiet A/B evidence

### `v0.3.0` -> `73bd21e` on 3800X

Harness: 7 warmups, 15 samples, alternating oracle/candidate order, swapped
direction repeated in a separate run. Wall values are medians in milliseconds;
RSS is median peak working set in MiB. The final/baseline ratio is computed from
the swapped run by inversion (`1 / reported ratio`).

| Workload | `v0.3.0` wall | Final wall | Final / `v0.3.0` (forward) | Final / `v0.3.0` (swapped) | `v0.3.0` RSS | Final RSS |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `medium` | 89.66 | 64.64 | **0.721** (-27.9%) | **0.697** (-30.3%) | 34.90 | **26.63** |
| `declarations` | 67.65 | 42.49 | **0.628** (-37.2%) | **0.614** (-38.6%) | 34.06 | **24.70** |
| `huge-file` | 248.68 | 142.52 | **0.573** (-42.7%) | **0.590** (-41.0%) | 91.38 | **72.86** |

Forward noise-control p95: medium 23.9%, version 9.6%; swapped: medium 12.0%,
version 18.2%. The 28-43% wall improvements are well above the paired noise.
Output fingerprints match the baseline on all workloads.

### `e3a6ad4` -> `73bd21e` on 3800X

The last commit alone was also measured against `e3a6ad4` in both directions:

| Workload | Forward final / `e3a6ad4` | Swapped final / `e3a6ad4` | RSS `e3a6ad4` -> final |
| --- | ---: | ---: | --- |
| `medium` | 0.971 (-2.9%) | 0.975 (-2.5%) | 28.9 -> **26.5-26.7** |
| `declarations` | 0.972 (-2.8%) | 0.951 (-4.9%) | 26.5-26.6 -> **24.6** |
| `huge-file` | 0.921 (-7.9%) | 0.906 (-9.4%) | 82.6 -> **72.8** |

The medium/declarations gains are close to the paired noise floor on the first
forward run (medium p95 14.2%); the swapped run was tighter and both directions
agreed. The `huge-file` gain is materially larger than noise. Direct
`--phaseTimings` on the development host showed the same shape: total phase time
`161.70 -> 145.61 ms` on `huge-file` (graph 33.23 -> 32.23, check 70.52 -> 60.91,
emit 33.57 -> 30.10 ms); medium moved 44.98 -> 44.88 ms and declarations
25.65 -> 25.44 ms, consistent with the modest quiet-A/B movement.

The 5800X A/B for `e3a6ad4` vs `ec61ab4` (the preceding parallel-checker
snapshot) was `0.86x / 0.81x / 0.68x` (medium / declarations / huge-file) in both
directions, with RSS `35.5 / 34.2 / 92.5 -> 27.9 / 25.9 / 82.9 MiB`. Those
5800X measurements are kept as development-time directional evidence and are not
merged into the 3800X table.

## Final Native AOT vs Go on 3800X

7 warmups + 21 samples, alternating order. Values are medians; the first
15-sample run produced the same direction and within-run noise
(`0.923 / 0.774 / 0.628 / 0.362` vs the confirmation `0.949 / 0.796 / 0.631 / 0.381`).

| Workload | tsgo wall | tscs wall | tscs / tsgo | tsgo CPU | tscs CPU | tsgo RSS | tscs RSS | Gate |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| `version` | 15.63 ms | 14.83 ms | **0.949x** | 15.6 ms | 15.6 ms | 11.0 MiB | **7.8 MiB** | PASS |
| `medium` | 82.06 ms | 65.32 ms | **0.796x** | 421.9 ms | 93.8 ms | 60.3 MiB | **26.7 MiB** | PASS |
| `declarations` | 67.30 ms | 42.49 ms | **0.631x** | 218.8 ms | 62.5 ms | 55.1 MiB | **24.6 MiB** | PASS |
| `huge-file` | 428.89 ms | 163.38 ms | **0.381x** | 562.5 ms | 156.3 ms | 165.1 MiB | **72.9 MiB** | PASS |

Medium noise-control p95 was 8.0% in the 21-sample confirmation; version p95 was
22.5% because sub-20 ms runs are quantized by Windows scheduling. Final AOT
binary size is **14.02 MiB** vs Go **28.10 MiB**. On this quiet host the C# Native
AOT implementation leads the pinned Go oracle on all four gated workloads and
uses less RSS on all four.

## Four-tool black-box comparison on 3800X

Final HEAD (`73bd21e`) was run as the tscs binary. Settings: 3 warmups, 7 samples,
2 noise-control pairs, 15% quiet CPU threshold, rotated/reversed interleaving,
`-FailIfBusy`. Gate: **PASS**, 252 measured samples, 12 capability probes, 3 N/A
modes, 0 failures. All supported rows passed output gates. The run was performed
from a clean checkout at `73bd21e851...` (full SHA in bundle provenance).

Medium noise-control p95 was 16.2% in this run (10.9% in the preceding run on the
same binaries), declarations 2.25%, huge-file 2.46%. The medium default-tool gaps
below should be read with that noise caveat.

| Workload | Tool / mode | Wall median | RSS median | Gate |
| --- | --- | ---: | ---: | --- |
| `version` | tscs default | **13.58 ms** | 7.81 MiB | PASS |
| `version` | tsgo default / singleThreaded | 15.29 / 15.22 ms | 11.03 / 10.94 MiB | PASS |
| `version` | tsc-rs default / fast / singleThreaded | 10.71 / 10.77 / 10.91 ms | 5.22 MiB | PASS |
| `version` | tsrs default / fast / singleThreaded | 11.73 / 11.73 / 11.73 ms | 5.89 MiB | PASS |
| `medium` | tscs default | 66.60 ms | 26.62 MiB | PASS |
| `medium` | tsgo default / singleThreaded | 80.58 / 129.95 ms | 60.39 / 46.87 MiB | PASS |
| `medium` | tsc-rs default / fast / singleThreaded | 58.80 / **51.23** / 62.16 ms | 23.00 / 20.50 / 14.90 MiB | PASS |
| `medium` | tsrs default / fast / singleThreaded | 61.35 / 59.83 / 74.31 ms | 30.14 / 30.81 / 20.04 MiB | PASS |
| `declarations` | tscs default | 42.86 ms | 24.69 MiB | PASS |
| `declarations` | tsgo default / singleThreaded | 66.37 / 99.85 ms | 55.09 / 42.97 MiB | PASS |
| `declarations` | tsc-rs default / fast / singleThreaded | 43.24 / **37.78** / 44.81 ms | 22.00 / 20.50 / 15.06 MiB | PASS |
| `declarations` | tsrs default / fast / singleThreaded | 44.97 / 44.73 / 55.39 ms | 28.23 / 29.15 / 20.05 MiB | PASS |
| `huge-file` | tscs default | 150.05 ms | 73.05 MiB | PASS |
| `huge-file` | tsgo default / singleThreaded | 408.65 / 417.67 ms | 157.43 / 182.51 MiB | PASS |
| `huge-file` | tsc-rs default / fast / singleThreaded | **111.71 / 111.11 / 109.52 ms** | 58.42 / 58.40 / 57.21 MiB | PASS |
| `huge-file` | tsrs default / fast / singleThreaded | 184.85 / 187.46 / 179.36 ms | 83.42 / 85.50 / 80.18 MiB | PASS |

Honest position:

- tscs beats `tsgo` default on all four workloads in the quiet 3800X run
  (version ~5%, medium ~20%, declarations ~37%, huge-file ~62%), and also beats
  `tsgo --singleThreaded` on all compile workloads.
- Against Rust, tscs is close to `tsrs` default/fast on medium (within the noisy
  medium run), beats `tsrs` default/fast on declarations by roughly 5-8% and on
  huge-file by roughly 20-24%, and beats both Rust compilers' single-threaded
  modes on the compile workloads.
- `tsc-rs` remains the fastest/default reference on `medium` by roughly 10-15%
  (its `--fast` mode by ~23%), on `huge-file` by roughly 34%, and its `--fast`
  mode beats tscs on declarations by roughly 13%. tscs is slightly faster than
  `tsc-rs default` on declarations (~1%).
- RSS is below Go and below `tsrs` on the compile workloads, but above `tsc-rs`;
  `tsc-rs` also has the smallest binary. These are real limits to the \"C# is
  already world-best\" claim; they do not erase the same-host improvement or the
  fact that an independent Native AOT compiler is now competitive with Go and
  in the same performance tier as Rust on declarations/medium.
- `--fast` and `--singleThreaded` are not implemented by tscs and remain visible
  **N/A** evidence, not invented timings.

## Profile evidence and rejected experiments

`eng/profile.ps1` was used on CoreCLR traces for directional frame attribution;
CoreCLR and Native AOT timings are never mixed.

- A fresh `huge-file` profile after `e3a6ad4` put `Checker.ResolveTopLevelValueTypes`
  and pure inline object-type resolution among the largest check-phase costs.
  Adding the bounded shape cache and literal/grammar fast paths reduced the
  profiled `CheckExpressionGrammar` inclusive weight from 21.5 to 1.7 sampled
  units and `Checker.Check` from 191.2 to 176.5; direct AOT phase timing showed
  check 70.5 -> 60.9 ms and emit 33.6 -> 30.1 ms on `huge-file`.
- On 3800X, final direct phase timings gave medium `emit 36.7-38.2 ms` out of
  `45.9-47.0 ms` internal total; declarations `emit 14.3-15.6 ms` out of
  `23.4-26.4 ms`; huge-file `graph ~29.4 / bind ~19.7 / check ~52.9 / emit ~23.2 ms`
  out of `~127 ms`. The final `medium` CoreCLR profile still puts file creation
  (`CreateFilePrivate`, 11.9%), thread-pool waits (5.55%), `JavaScriptEmitter.Emit`
  (6.4%), `JavaScriptEmitter.PreAnalyzeSourceFile` (2.56%), and
  `DeclarationEmitter` (~2.9%) in the remaining hot path. This is I/O and emit
  scheduling territory rather than another checker micro-cache.
- **JS emit options cache (Boyle)** and the **binder top-level statement index**
  (Jason the 2nd) were implemented in isolated worktrees and passed tests, but
  15-sample bidirectional A/B put their wall changes inside noise; both were
  reverted.
- **Declaration emitter / TypePrinter rewrite (Bernoulli)** reached 2,106 tests
  and a passing curated gate, but its 677-line patch did not beat 15-sample
  bidirectional A/B (declarations ~1.00x, huge-file slightly slower in the
  swapped order) and was reverted. Large changes without a measured wall gain
  were not kept.
- **Module binder rewrite (Archimedes the 2nd)** cut the isolated binder phase
  from about 23 ms to 10 ms on `huge-file`, but the end-to-end `check` phase rose
  from about 72 ms to 101 ms (and remained slower after reverting its StrictMode
  sub-change). A 64-capacity variant still measured 157 -> 159 ms overall on
  `huge-file`; the binder patch was therefore rejected as a whole. Its regression
  tests were useful during review and its failure is recorded rather than hidden.
- **Parser/scanner (Anscombe the 2nd)** and **JS emit/CodeWriter (Godel the 2nd)**
  were accepted into `73bd21e` after review, full unit tests, curated/held-out/
  real-project/robustness gates. Godel also tried `File.WriteAllTextAsync` and a
  dedicated writer-thread queue; both were reverted after measuring no gain or a
  ~3.7 ms medium regression.
- **Parallelism cap 16 probe** (separate isolated worktree after `73bd21e`):
  capping graph/checker/emit parallelism at 16 on the 32-thread 3800X was within
  paired noise (medium ~1.8% faster in one direction, +0.4% declarations; the
  swapped run reversed medium and an unchanged single-file `huge-file` row moved
  by 8.5%, showing host drift). No cap was retained.
- **Type-grammar fast path probe** (separate isolated worktree after `73bd21e`):
  skipping simple keyword-only inline type grammar walks moved `huge-file` check
  from 48.9 to 47.2 ms in direct 8-pair timing, but total wall was unchanged
  (122.5 vs 123.4 ms) and harness A/B was within 0.4-0.7% noise; not retained.
- **String-file write probe** (separate isolated worktree after `73bd21e`):
  replacing `File.WriteAllText` with `File.WriteAllBytes(..., utf8.GetBytes(...))`
  measured medium 66.76 -> 66.63 ms and declarations 43.97 -> 43.82 ms on 3800X
  (within noise; output gates passed), so it was not retained.
- Earlier relation-key, active-pair-set and duplicate-relation probes from
  Experiment 0017 were not repeated; their negative results still govern that
  design space.

## Final correctness snapshot (`73bd21e`)

| Gate | Result |
| --- | --- |
| `dotnet build TypeScriptCS.slnx -c Release -warnaserror` | 0 warnings / 0 errors |
| `dotnet test TypeScriptCS.slnx -c Release --blame-hang-timeout 30s` | **2,122 passed / 0 failed / 0 skipped**, 19 s |
| Clean detached checkout build + test (`3359be0`) | **2,122 passed / 0 failed / 0 skipped**, 22 s; 0 warnings/errors |
| Conformance runner self-checks | 30/30 passed |
| Curated gate | **PASS** — 179 passed / 27 retained oracle-baseline / 3 skipped; candidate regressions 0, new skips 0, missing expected 0, integrity failures 0 |
| Held-out v1-v8 | **635 configurations, 522 executed, 484 passed, 38 retained oracle-baseline, 113 visible skips, 0 candidate mismatches** |
| Real projects | **16/16 check PASS**; 15 applicable emit projects produced **1,242 byte-identical files**; `type-fest` remains declaration-only N/A |
| Robustness full, 16 seeds (`20261225`, `1`, `42`, `0xDEADBEEF`, `3`, `7`, `99`, `123`, `777`, `1024`, `2024`, `31337`, `65535`, `123456`, `987654321`, `4294967295`) | **432/432 PASS**, 864/864 normal exits, 0 timeouts, 0 abnormal exits; default run 3.20 s |
| Unfrozen exploratory v9 re-sample | **66 passed / 25 failed / 14 skipped**; 25 candidate mismatches, not more than the `e19b8cf` baseline |

No frozen oracle, manifest, expected output, baseline, release document, asset,
package metadata, workflow, or existing tag was modified. The workspace changes
added by this wave are the compiler/test changes in commits `4178f2c`, `ec61ab4`,
`e3a6ad4`, and `73bd21e`, plus this historical record and its index entry.

## Remaining gaps and next steps

- `medium` and `declarations` are now close to the Go oracle and competitive with
  Rust defaults, but `medium` still carries emit/file-creation and JS emitter
  costs, and `tsc-rs --fast` remains meaningfully faster on `medium` and
  `declarations`. `huge-file` is dominated by parser/checker/emitter phases and
  `tsc-rs` remains about one third faster there.
- The inline-object shape cache is deliberately bounded and only accepts pure
  keyword property types with exact source-span identity. Broader caching would
  need explicit invalidation and relation-state isolation; the conservative
  version was kept instead.
- The packed keyword suffix table in `Scanner` is generated from the current
  keyword list and is covered by an all-keyword regression test; any future
  `SyntaxKind` keyword addition must regenerate and rerun that test.
- Exploratory v9 still exposes 25 candidate diagnostic mismatches and 13 exit-code
  differences outside the frozen strata. This wave intentionally did not expand
  held-out coverage or fix those pre-existing gaps.
- `--fast`, `--singleThreaded`, watch/incremental/build mode, and a language-service
  surface remain future work. The next architectural lever is not another micro
  container change: it is shared read-only type-store / checker work reduction and
  emit I/O scheduling, measured on a quiet host with the same swapped A/B rules.

## Reproduction

```powershell
# On the development workstation (SDK 11.0.101)
dotnet build TypeScriptCS.slnx -c Release --no-restore --nologo -warnaserror
dotnet test TypeScriptCS.slnx -c Release --no-build --nologo --blame-hang-timeout 30s
pwsh -NoProfile -File eng/conformance.ps1 -Mode selfcheck -NoBuild
pwsh -NoProfile -File eng/conformance.ps1 -Mode run -Gate -NoBuild -Candidate artifacts/publish/candidate-combined-r3/tscs.exe -OutputDirectory artifacts/conformance/r3-curated
pwsh -NoProfile -File eng/real-projects.ps1 -Mode run -Batch 20261225-r5 -ProjectRoot C:\Users\sdfly\scratch\tscs-real-projects-20261225-r5 -Variant emit -Candidate artifacts/publish/candidate-combined-r3/tscs.exe -Oracle artifacts/tools/tsgo.exe -OutputDirectory artifacts/real-projects/r3-20261225-r5-emit -TimeoutSeconds 180 -FailOnDifference
tools/Harness/bin/Release/net11.0/tscs-harness.exe robustness --oracle artifacts/tools/tsgo.exe --candidate artifacts/publish/candidate-combined-r3/tscs.exe --profile full --output artifacts/harness-robustness-r3
pwsh -NoProfile -File eng/conformance.ps1 -Mode run -NoBuild -Candidate artifacts/publish/candidate-combined-r3/tscs.exe -Manifest artifacts/conformance/exploratory-heldout-v9.json -Baseline '' -OutputDirectory artifacts/conformance/r3-exploratory-v9

# On 3800X (quiet host; binaries built with the same SDK on the workstation)
tscs-perf\harness\tscs-harness.exe --oracle tscs-perf\bin\baseline-v030.exe --candidate tscs-perf\bin\final-tscs.exe --warmups 7 --samples 15 --output tscs-perf\results\ab-v030-final --filter '^(medium|declarations|huge-file)$'
tscs-perf\harness\tscs-harness.exe --oracle tscs-perf\bin\baseline-e3a6ad4.exe --candidate tscs-perf\bin\final-tscs.exe --warmups 7 --samples 15 --output tscs-perf\results\ab-baseline-final --filter '^(medium|declarations|huge-file)$'
tscs-perf\harness\tscs-harness.exe --oracle tscs-perf\artifacts\tools\tsgo.exe --candidate tscs-perf\bin\final-tscs.exe --warmups 7 --samples 21 --output tscs-perf\results\final-vs-go-confirm
pwsh -NoProfile -File eng/competitor-bench.ps1 -Workloads version,medium,declarations,huge-file -HarnessFixtureRoot tscs-perf\results\final-vs-go -Tscs tscs-perf\bin\final-tscs.exe -Tsgo tscs-perf\artifacts\tools\tsgo.exe -TscRs tscs-perf\artifacts\competitors\ts-rust-0.9.0\tsc-rs-0.9.0-win32-x64\tsc.exe -Tsrs tscs-perf\artifacts\competitors\tsrs-7.1.0\package\tsrs.exe -Warmups 3 -Samples 7 -NoiseControlPairs 2 -FailIfBusy -Label final-73bd21e-3800x -OutputDirectory tscs-perf\results\competitors-final-73bd21e
```

Ignored local artifacts used for this record:

- `artifacts/conformance/r3-curated/`, `r3-v1/` through `r3-v8/`, `r3-exploratory-v9/`
- `artifacts/real-projects/r3-*`
- `artifacts/harness-robustness-r3/robustness.json` and `artifacts/harness-robustness-r3-seed-*`
- `artifacts/benchmarks/3800x-ab-v030-final/`, `3800x-ab-final-v030/`, `3800x-ab-baseline-final/`, `3800x-ab-final-baseline/`, `3800x-final-vs-go/`, `3800x-final-vs-go-confirm/`
- `artifacts/competitors/results/competitors-final-73bd21e-3800x/`
- Local profile traces: `artifacts/profiles/r2-huge-file/`, `r2-huge-file-type-cache/`, `r2-huge-file-grammar/`, `r2-medium/`, `r3-medium/`

## Related records

- [Experiment 0017](0017-tscs-overnight-correctness-verification-and-performance.md)
- [Remaining correctness and performance gaps](../../research/remaining-gaps-20261225.md)
- [History index](../index.md)
