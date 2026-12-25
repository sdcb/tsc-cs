# Experiment 0018: tscs structural performance sprint

Date: 2026-12-25

Code snapshot: `73f5ca676c405b3a330ab0f61b2e7854bcbb1b27`, built on top of the
published `v0.3.0` baseline `0de1a67`.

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

The `v0.3.0` tag and final `73f5ca6` snapshot were built on the development
workstation with .NET SDK 11.0.101 and published as `win-x64` Native AOT
executables. The 3800X executed those native binaries and the pinned Go/Rust
black-box binaries; no compiler source was copied from a competitor. The
harness and competitor runner ran on the pinned inputs recorded in the bundles.
All four worked workloads passed byte-level output and work-metric gates.

Tool binaries for the final four-tool run:

| Tool | Version | SHA-256 | Bytes |
| --- | --- | --- | ---: |
| tscs AOT (`73f5ca6`) | `Version 0.3.0` | `770145F3E7C86CAD67C62B0D7A1B56C55FE2B2EE97927CA3D2CDA7337F030FF8` | 14,706,688 |
| tsgo | `Version 7.1.0-dev` | `28FF1FEF62635E80A4F9FBDDFFDBE90904F703DB3447215F137BCDD9710936E5` | 29,468,672 |
| tsc-rs 0.9.0 | `7.2.0-dev.20261208.1` | `DCC39315703F8E607F187ED1962C1A6591F371B5CDCFE5E4650867F7A7012F89` | 12,106,240 |
| tsrs 7.1.0 | `7.1.2 (tsrs 7.1.0, microsoft/TypeScript@715a8bf8d11b)` | `2DA0DFDC02DB6F33277F90CFA9C4F0AA642081E26E87B63AB1463BD374E2A3F4` | 25,556,480 |

## Accepted changes

The sprint contains five compiler-side commits on top of `v0.3.0`:

| Commit | Change | Kept because |
| --- | --- | --- |
| `4178f2c` | Reuse contextual object-literal assignability proofs | Removes duplicate relation work for already-certified object literals; retained after A/B against `0de1a67` and full gates. |
| `ec61ab4` | Check eligible isolated modules in parallel | File-local checker eligibility, a single-thread shared-type warmup, guarded read-only bundled-library access, concurrent export lookup cache, atomic identity hashing; stable phase gain and fallback to the serial checker for every non-qualifying module. |
| `e3a6ad4` | Fast-path certified literal object declarations | Exact direct-property primitive/array literal matches avoid a second contextual check and whole-object relation; mismatches and complex shapes fall back to the existing checker. |
| `73bd21e` | Parser, checker grammar/type-resolution, and JavaScript emit hot paths | The combined patch measured faster on quiet A/B and preserved all frozen output/diagnostic gates. |
| `73f5ca6` | Serialize emit writes after bounded parallel generation | Avoids concurrent output-directory metadata contention while keeping memory bounded and preserving source-ordered output. |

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

`73f5ca6` replaced concurrent per-worker file writes with bounded parallel
generation followed by source-order writes on the calling thread. The serial
single-file path stays in `EmitFiles`, and the parallel batch loop lives in a
separate private method so the single-file `huge-file` path remains untouched.
Direct phase timing on 3800X for the final isolated change (8 pairs): medium
`emit 35.86 -> 28.34 ms`, total `45.44 -> 37.83 ms`; declarations
`emit 15.18 -> 10.88 ms`, total `25.00 -> 20.59 ms`; huge-file total
`130.45 -> 130.36 ms`.

The unit suite grew from **2,096** tests at `e19b8cf` to **2,122** at the final
snapshot, including 18 new focused tests in `73bd21e` and the regression tests
from the earlier accepted commits.

## Quiet A/B evidence

### `v0.3.0` -> `73f5ca6` on 3800X

Harness: 7 warmups, 15 samples, alternating oracle/candidate order, swapped
direction repeated in a separate run. Wall values are medians in milliseconds;
RSS is median peak working set in MiB. The final/baseline ratio is computed from
the swapped run by inversion (`1 / reported ratio`).

| Workload | `v0.3.0` wall | Final wall | Final / `v0.3.0` (forward) | Final / `v0.3.0` (swapped) | `v0.3.0` RSS | Final RSS |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `medium` | 93.47 | 62.57 | **0.669** (-33.1%) | **0.673** (-32.7%) | 34.98 | **26.21** |
| `declarations` | 70.44 | 42.99 | **0.610** (-39.0%) | **0.590** (-41.0%) | 33.96 | **24.50** |
| `huge-file` | 255.40 | 147.26 | **0.577** (-42.3%) | **0.588** (-41.2%) | 91.38 | **72.87** |

Forward noise-control p95: medium 25.8%, version 6.6%; swapped: medium 35.1%,
version 8.6%. The 33-42% wall improvements are well above the paired noise.
Output fingerprints match the baseline on all workloads.

### Incremental checkpoints

- `e3a6ad4` vs preceding `ec61ab4` on 5800X measured `0.86x / 0.81x / 0.68x`
  (medium / declarations / huge-file) in both directions, with RSS falling from
  about `35.5 / 34.2 / 92.5` to `27.9 / 25.9 / 82.9 MiB`.
- `73bd21e` vs `e3a6ad4` on 3800X measured final/previous ratios of
  `0.971-0.975x` medium, `0.951-0.972x` declarations, and `0.906-0.921x`
  huge-file across the two directions; RSS was `28.9 -> 26.5-26.7`,
  `26.5-26.6 -> 24.6`, and `82.6 -> 72.8 MiB`.
- `73f5ca6` vs `73bd21e` on 3800X improved harness wall by 2.7-5.0% on medium and
  1.9-5.0% on declarations across swapped directions; the huge-file harness
  showed about 4% slower wall in both directions even though its serial single-file
  path was unchanged and direct phase timing was identical (`130.45` vs `130.36 ms`).
  That unchanged-path movement is retained as a measurement/layout caveat; the
  15-30% emit-phase reductions are the direct evidence for keeping `73f5ca6`.

## Final Native AOT vs Go on 3800X

7 warmups + 21 samples, alternating order. Values are medians.

| Workload | tsgo wall | tscs wall | tscs / tsgo | tsgo CPU | tscs CPU | tsgo RSS | tscs RSS | Gate |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| `version` | 15.08 ms | 14.12 ms | **0.936x** | 15.6 ms | 15.6 ms | 11.0 MiB | **7.8 MiB** | PASS |
| `medium` | 86.49 ms | 64.77 ms | **0.749x** | 578.1 ms | 62.5 ms | 60.1 MiB | **26.6 MiB** | PASS |
| `declarations` | 69.50 ms | 44.67 ms | **0.643x** | 343.8 ms | 46.9 ms | 55.1 MiB | **24.5 MiB** | PASS |
| `huge-file` | 452.20 ms | 155.55 ms | **0.344x** | 531.3 ms | 156.3 ms | 161.6 MiB | **72.8 MiB** | PASS |

Medium noise-control p95 was 10.1% (median 4.2%); version p95 was 13.2% because
sub-20 ms runs are quantized by Windows scheduling. Final AOT binary size is
**14.03 MiB** vs Go **28.10 MiB**. On this quiet host the C# Native AOT
implementation leads the pinned Go oracle on all four gated workloads and uses
less RSS on all four.

## Four-tool black-box comparison on 3800X

Final HEAD (`73f5ca6`) was run as the tscs binary. Settings: 3 warmups, 7 samples,
2 noise-control pairs, 15% quiet CPU threshold, rotated/reversed interleaving,
`-FailIfBusy`. Gate: **PASS**, 252 measured samples, 12 capability probes, 3 N/A
modes, 0 failures. All supported rows passed output gates. The run was performed
from a clean checkout at `73f5ca676c40...` (full SHA in bundle provenance).

Noise-control p95 was 6.98% on medium, 1.83% on declarations, and 2.47% on
huge-file. All compile workloads used strong output/work gates.

| Workload | Tool / mode | Wall median | RSS median | Gate |
| --- | --- | ---: | ---: | --- |
| `version` | tscs default | **13.53 ms** | 7.80 MiB | PASS |
| `version` | tsgo default / singleThreaded | 14.60 / 14.73 ms | 11.04 / 11.00 MiB | PASS |
| `version` | tsc-rs default / fast / singleThreaded | 11.00 / 11.23 / 11.03 ms | 5.22 / 5.23 / 5.22 MiB | PASS |
| `version` | tsrs default / fast / singleThreaded | 12.08 / 11.84 / 12.21 ms | 5.89 / 5.90 / 5.89 MiB | PASS |
| `medium` | tscs default | 66.77 ms | 26.11 MiB | PASS |
| `medium` | tsgo default / singleThreaded | 82.97 / 134.13 ms | 60.30 / 46.77 MiB | PASS |
| `medium` | tsc-rs default / fast / singleThreaded | 60.54 / **54.43** / 63.94 ms | 22.98 / 20.54 / 14.90 MiB | PASS |
| `medium` | tsrs default / fast / singleThreaded | 61.18 / 61.03 / 75.70 ms | 30.10 / 30.93 / 20.08 MiB | PASS |
| `declarations` | tscs default | **41.14 ms** | 24.81 MiB | PASS |
| `declarations` | tsgo default / singleThreaded | 65.93 / 100.80 ms | 55.11 / 42.34 MiB | PASS |
| `declarations` | tsc-rs default / fast / singleThreaded | 43.54 / 38.02 / 44.69 ms | 22.00 / 20.42 / 15.06 MiB | PASS |
| `declarations` | tsrs default / fast / singleThreaded | 45.11 / 45.17 / 55.90 ms | 28.25 / 29.11 / 20.08 MiB | PASS |
| `huge-file` | tscs default | 144.07 ms | 72.85 MiB | PASS |
| `huge-file` | tsgo default / singleThreaded | 409.77 / 425.73 ms | 156.12 / 180.91 MiB | PASS |
| `huge-file` | tsc-rs default / fast / singleThreaded | **113.21 / 113.98 / 109.18 ms** | 58.30 / 58.41 / 57.21 MiB | PASS |
| `huge-file` | tsrs default / fast / singleThreaded | 182.10 / 183.32 / 175.76 ms | 83.82 / 86.23 / 80.24 MiB | PASS |

Honest position:

- tscs beats `tsgo` default on all four workloads in the quiet 3800X run
  (version ~7%, medium ~20%, declarations ~38%, huge-file ~65%), and also beats
  `tsgo --singleThreaded` on all compile workloads.
- Against Rust, tscs is slightly faster than `tsc-rs default` and `tsrs`
  default/fast on declarations (by roughly 5-9%), beats `tsrs` default/fast on
  huge-file by roughly 21% and on `medium` trails `tsrs` default/fast by roughly
  9%. tscs is about 10% slower than `tsc-rs default` on medium, about 23% slower
  than `tsc-rs --fast` on medium and about 8% slower on declarations, and about
  27% slower than `tsc-rs default` on huge-file.
- Against single-threaded Rust modes, tscs beats `tsrs --singleThreaded` on all
  three compile workloads and beats `tsc-rs --singleThreaded` on declarations;
  tscs is about 4% slower than `tsc-rs --singleThreaded` on medium and about 32%
  slower on huge-file.
- Compile-workload RSS is below Go and below `tsrs`, but above `tsc-rs`;
  `tsc-rs` also has the smallest binary (`11.55 MiB` vs `14.03 MiB` tscs,
  `28.10 MiB` Go, `24.37 MiB` tsrs). tscs is now firmly in Rust's default
  performance tier on medium/declarations, with a real remaining gap to
  `tsc-rs --fast` on medium and to `tsc-rs` on huge-file.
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
- The pre-`73f5ca6` medium profile still put `CreateFilePrivate` at 11.9%,
  thread-pool waits at 5.55%, `JavaScriptEmitter.Emit` at 6.4%,
  `JavaScriptEmitter.PreAnalyzeSourceFile` at 2.56%, and `DeclarationEmitter` at
  about 2.9%. That led to the sequential-write validation above; on 3800X final
  direct phase timing put medium `emit 36.7-38.2 ms` out of `45.9-47.0 ms`
  before the write change, falling to `28.34 ms` emit / `37.83 ms` total in the
  isolated final probe. Huge-file remained `graph ~29.4 / bind ~19.7 /
  check ~52.9 / emit ~23.2 ms` out of `~127 ms`. A fresh post-`73f5ca6`
  `r4-medium` profile reduced `CreateFilePrivate` from 11.9% to 0.59% exclusive
  share, leaving JavaScript emitter/parser/DeclarationEmitter work and idle
  thread-pool waits as the remaining sampled costs; this confirms the NTFS
  directory-contention diagnosis.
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
- **Parallelism cap 16 probe**: capping graph/checker/emit parallelism at 16 on
  the 32-thread 3800X was within paired noise (medium ~1.8% faster in one
  direction, +0.4% declarations; the swapped run reversed medium and an unchanged
  single-file huge-file row moved by 8.5%). No cap was retained.
- **Type-grammar fast path probe**: skipping simple keyword-only inline type grammar
  walks moved `huge-file` check from 48.9 to 47.2 ms in direct 8-pair timing, but
  total wall was unchanged (122.5 vs 123.4 ms) and harness A/B was within
  0.4-0.7% noise; not retained.
- **String-file write probe**: replacing `File.WriteAllText` with
  `File.WriteAllBytes(..., utf8.GetBytes(...))` measured medium 66.76 -> 66.63 ms
  and declarations 43.97 -> 43.82 ms on 3800X (within noise; output gates passed),
  so it was not retained. The later `73f5ca6` batch-write reordering was kept
  because it changed the concurrency of directory creates, not the encoding API.
- **Overlapped write-gate probe** (isolated worktree after `73f5ca6`): letting
  workers enter a locked write gate as soon as each file was generated regressed
  medium emit `28.64 -> 30.51 ms` and declarations emit `10.89 -> 12.68 ms`
  (8-pair direct timing); blocking workers on the gate was slower than the clean
  parallel-generation/sequential-write boundary, so it was not retained.
- Earlier relation-key, active-pair-set and duplicate-relation probes from
  Experiment 0017 were not repeated; their negative results still govern that
  design space.

## Final correctness snapshot (`73f5ca6`)

| Gate | Result |
| --- | --- |
| `dotnet build TypeScriptCS.slnx -c Release -warnaserror` | 0 warnings / 0 errors |
| `dotnet test TypeScriptCS.slnx -c Release --blame-hang-timeout 30s` | **2,122 passed / 0 failed / 0 skipped**, 17-22 s |
| Clean detached checkout build + test (`73f5ca6`) | **2,122 passed / 0 failed / 0 skipped**; clean-built AOT repeated curated gate **PASS** and held-out v1-v8 **635 configurations / 522 executed / 0 candidate mismatches** |
| Conformance runner self-checks | 30/30 passed |
| Curated gate | **PASS** — 179 passed / 27 retained oracle-baseline / 3 skipped; candidate regressions 0, new skips 0, missing expected 0, integrity failures 0 |
| Held-out v1-v8 | **635 configurations, 522 executed, 484 passed, 38 retained oracle-baseline, 113 visible skips, 0 candidate mismatches** |
| Real projects | **16/16 check PASS**; 15 applicable emit projects produced **1,242 byte-identical files**; `type-fest` remains declaration-only N/A |
| Robustness full, 16 seeds (`20261225`, `1`, `42`, `0xDEADBEEF`, `3`, `7`, `99`, `123`, `777`, `1024`, `2024`, `31337`, `65535`, `123456`, `987654321`, `4294967295`) | **432/432 PASS**, 864/864 normal exits, 0 timeouts, 0 abnormal exits; default run 3.20 s |
| Unfrozen exploratory v9 re-sample | **66 passed / 25 failed / 14 skipped**; 25 candidate mismatches, not more than the `e19b8cf` baseline |

No frozen oracle, manifest, expected output, baseline, release document, asset,
package metadata, workflow, or existing tag was modified. The workspace changes
added by this wave are the compiler/test changes in commits `4178f2c`, `ec61ab4`,
`e3a6ad4`, `73bd21e`, and `73f5ca6`, plus this historical record and its index
entry.

## Remaining gaps and next steps

- `medium` and `declarations` are now competitive with Rust defaults and clearly
  ahead of Go; `tsc-rs --fast` still has a meaningful medium lead (about 18%) and
  `tsc-rs` remains about 27% faster on `huge-file`. The next architectural lever
  is not another micro container change: it is shared read-only type-store /
  checker work reduction, better output-I/O scheduling, and reproducible AOT
  profile-build plumbing.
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
  surface remain future work. The next wave should start from the measured
  `73f5ca6` snapshot and keep the quiet-host swapped-A/B rule.

## Reproduction

```powershell
# On the development workstation (SDK 11.0.101)
dotnet build TypeScriptCS.slnx -c Release --no-restore --nologo -warnaserror
dotnet test TypeScriptCS.slnx -c Release --no-build --nologo --blame-hang-timeout 30s
pwsh -NoProfile -File eng/conformance.ps1 -Mode selfcheck -NoBuild
pwsh -NoProfile -File eng/conformance.ps1 -Mode run -Gate -NoBuild -Candidate artifacts/publish/candidate-combined-r5/tscs.exe -OutputDirectory artifacts/conformance/r4-curated
pwsh -NoProfile -File eng/real-projects.ps1 -Mode run -Batch 20261225-r5 -ProjectRoot C:\Users\sdfly\scratch\tscs-real-projects-20261225-r5 -Variant check -Candidate artifacts/publish/candidate-combined-r5/tscs.exe -Oracle artifacts/tools/tsgo.exe -OutputDirectory artifacts/real-projects/r4-20261225-r5-check -TimeoutSeconds 180 -FailOnDifference
pwsh -NoProfile -File eng/real-projects.ps1 -Mode run -Batch 20261225-r5 -ProjectRoot C:\Users\sdfly\scratch\tscs-real-projects-20261225-r5 -Variant emit -Candidate artifacts/publish/candidate-combined-r5/tscs.exe -Oracle artifacts/tools/tsgo.exe -OutputDirectory artifacts/real-projects/r4-20261225-r5-emit -TimeoutSeconds 180 -FailOnDifference
tools/Harness/bin/Release/net11.0/tscs-harness.exe robustness --oracle artifacts/tools/tsgo.exe --candidate artifacts/publish/candidate-combined-r5/tscs.exe --profile full --output artifacts/harness-robustness-r4-seed-20261225
pwsh -NoProfile -File eng/conformance.ps1 -Mode run -NoBuild -Candidate artifacts/publish/candidate-combined-r5/tscs.exe -Manifest artifacts/conformance/exploratory-heldout-v9.json -Baseline '' -OutputDirectory artifacts/conformance/r4-exploratory-v9

# On 3800X (quiet host; binaries built with the same SDK on the workstation)
tscs-perf\harness\tscs-harness.exe --oracle tscs-perf\bin\baseline-v030.exe --candidate tscs-perf\bin\final-r5.exe --warmups 7 --samples 15 --output tscs-perf\results\ab-v030-r5 --filter '^(medium|declarations|huge-file)$'
tscs-perf\harness\tscs-harness.exe --oracle tscs-perf\bin\final-r5.exe --candidate tscs-perf\bin\baseline-v030.exe --warmups 7 --samples 15 --output tscs-perf\results\ab-r5-v030 --filter '^(medium|declarations|huge-file)$'
tscs-perf\harness\tscs-harness.exe --oracle tscs-perf\artifacts\tools\tsgo.exe --candidate tscs-perf\bin\final-r5.exe --warmups 7 --samples 21 --output tscs-perf\results\final-r5-vs-go
pwsh -NoProfile -File eng/competitor-bench.ps1 -Workloads version,medium,declarations,huge-file -HarnessFixtureRoot tscs-perf\results\final-r5-vs-go -Tscs tscs-perf\bin\final-r5.exe -Tsgo tscs-perf\artifacts\tools\tsgo.exe -TscRs tscs-perf\artifacts\competitors\ts-rust-0.9.0\tsc-rs-0.9.0-win32-x64\tsc.exe -Tsrs tscs-perf\artifacts\competitors\tsrs-7.1.0\package\tsrs.exe -Warmups 3 -Samples 7 -NoiseControlPairs 2 -FailIfBusy -Label final-73f5ca6-3800x -OutputDirectory tscs-perf\results\competitors-final-73f5ca6
```

Ignored local artifacts used for this record:

- `artifacts/conformance/r3-curated/`, `r4-curated/`, `r4-v1/` through `r4-v8/`, `r4-exploratory-v9/`
- `artifacts/real-projects/r4-*`
- `artifacts/harness-robustness-r4-seed-*`
- `artifacts/benchmarks/3800x-ab-v030-r5/`, `3800x-ab-r5-v030/`, `3800x-ab-r5-vs-73bd21e/`, `3800x-ab-r5-vs-73bd21e-swapped/`, `3800x-final-r5-vs-go/`
- `artifacts/competitors/results/competitors-final-73f5ca6-3800x/`
- Local profile traces: `artifacts/profiles/r2-huge-file/`, `r2-huge-file-type-cache/`, `r2-huge-file-grammar/`, `r2-medium/`, `r3-medium/`, `r4-medium/`

## Related records

- [Experiment 0017](0017-tscs-overnight-correctness-verification-and-performance.md)
- [Remaining correctness and performance gaps](../../research/remaining-gaps-20261225.md)
- [History index](../index.md)
