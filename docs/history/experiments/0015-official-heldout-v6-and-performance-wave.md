# Experiment 0015: held-out v6 and performance parity wave

Date: 2026-12-24

Compiler snapshot for the measurements below: `e59b104` (Native AOT win-x64 unless marked
CoreCLR).

## Question

Can the C# compiler close the remaining medium/declarations performance gap against the
pinned Go oracle while expanding official held-out coverage and preserving all frozen
correctness gates?

## Inputs

- Pinned oracle: `typescript-go` `89d5d5b2849a0db0957065889ca58536fa6d2e4a`, TypeScript
  submodule `5848bc5157b22ff7f4e3369f4645a514a433b15f`, Go `1.26.3`.
- .NET SDK/runtime: `11.0.101` / `11.0.1`; host: Ryzen 7 5800X, 64 GiB RAM, Windows x64.
- Reference performance snapshot: clean acceptance commit `9caa13a` (Native AOT win-x64).
- New held-out manifest: `benchmarks/conformance/heldout-20261224-stratified-v6.json`,
  generated before execution from the pinned 12,444-case official inventory using seed
  `tscs-heldout-v6-20261224-1645`, excluding the curated manifest and held-out v1-v5,
  six cases from each of ten risk clusters (60 configurations, mode `check`).
- Additional frozen real-project batches: `20261224-r3` (sonner, tsyringe,
  class-transformer, tsdoc) and `20261224-r4` (valtio, is, cmdk, floating-ui).

## Changes landed in the wave

- **Emitter/parser throughput**: vectorized pre-analysis feature prefilter (`42361fd`),
  pooled output buffers, direct declaration/comment emit paths, lazy JavaScript emit
  options, parser modifier inline storage, syntax-identity hashing, binder/table presizing,
  package-scope caching, and fewer closure/path allocations across the earlier wave.
- **Types and inference**: generic mapped-type relations and contextual mapped object
  inference (`7255ca8`, refined by `a175fe2` and `e59b104`), concrete `keyof` relation
  resolution, tuple-constrained callback contextual typing and aggregate contextual
  fallback (`6a88ce9`), and priority-aware replacement of direct intersection-return
  provisionals (`37e646b`).
- **Checker semantics and diagnostics**: strict-mode binding grammar (`2cd9580`), derived
  constructor `super` calls and `noImplicitReturns` (`2506041`), abstract-class property
  initialization without abstract-body regression (`eb83bbc`), JSX static-field and
  class-expression body checking (`5b7f094`), implicit-any class fields (`db40734`),
  computed class names (`b750e47`), generator typing and `yield*` iterability
  (`61dee71`, `3b9e38a`), discriminated-union object contexts and accumulated flow path
  narrowing (`147469d`), default-export and namespace-alias conflicts (`55bdd84`), global
  script interface augmentation merging (`89c76eb`), and non-strict nullish spread unions
  (`6392721`).
- **Declarations and parsers**: block-scoped `var` hoisting plus private-name declaration
  visibility diagnostics (`72af352`), and left-hand-side parsing for prefix update
  operands so `++await ...` reports the oracle's TS1109 (`ec241dd`).

## Verification snapshot

All differential runs compare against the pinned oracle; retained oracle-vs-official
baseline discrepancies are reported separately and frozen inputs are unchanged.

| Gate | Final result at `e59b104` |
| --- | --- |
| xUnit (`dotnet test TypeScriptCS.slnx -c Release`) | **1,564 passed / 0 failed / 0 skipped** |
| Curated gate (209 configurations) | **179 passed / 27 retained oracle-baseline failures / 3 skipped**; candidate regressions 0, new skips 0, missing expected 0, integrity failures 0 |
| Held-out v1 (64 configurations) | 50 passed / 2 oracle-baseline-only failures / 12 skipped; **52/52 executed candidate-clean** |
| Held-out v2 (81 configurations) | 49 passed / 5 oracle-baseline-only failures / 27 skipped; **54/54 executed candidate-clean** |
| Held-out v3 (76 configurations) | 52 passed / 3 oracle-baseline-only failures / 21 skipped; **55/55 executed candidate-clean** |
| Held-out v4 (84 configurations) | 58 passed / 5 oracle-baseline-only failures / 21 skipped; **63/63 executed candidate-clean** |
| Held-out v5 (60 configurations) | 40 passed / 15 failed / 5 skipped; 12 candidate mismatches, 3 oracle-baseline-only failures; **43/55 executed candidate-clean** |
| Held-out v6 (60 configurations) | 54 passed / 3 oracle-baseline-only failures / 3 skipped; **57/57 executed candidate-clean** |

Held-out v6 progressed from 21/55 executed candidate-clean at the 16:00 v5 baseline and
34/57 overall passes initially to 54 overall passes with zero candidate-vs-oracle
mismatches. The three remaining v6 failures are historical oracle-vs-official baseline
differences and remain visible in the reports.

### Real projects

Canonical batch `20261223` (problem: compiler plus declaration/emit parity):

- Check: ts-pattern 0/0, type-fest 3/3, zod 2/2, fp-ts 5/5 — all **PASS**.
- Emit: ts-pattern **20/20**, zod **88/88**, fp-ts **123/123** byte-identical artifacts —
  all **PASS** (type-fest is declaration-only; emit skipped).

Frozen batch `20261224-r3` (NodeNext/CommonJS, decorators, metadata, monorepo-style):

- Check: sonner, tsyringe, class-transformer, tsdoc all **PASS** (0 missing/extra).
- Emit: all **PASS** — sonner 5/5, tsyringe 41/41, class-transformer 68/68, tsdoc 59/59
  byte-identical artifacts.

Frozen batch `20261224-r4` (strict ESM/TSX/NodeNext/multi-tsconfig):

- Check: valtio, is, cmdk **PASS** (0 missing/extra). floating-ui remains **FAIL** with
  67 extra candidate diagnostics (oracle exits 0).
- Emit: valtio 14/14, is 3/3, cmdk 2/2 **PASS**; floating-ui emits **97/97 byte-identical**
  artifacts but its combined check still fails on the same 67 extra diagnostics.

Reproduction examples:

```powershell
dotnet test TypeScriptCS.slnx -c Release --no-restore --nologo --blame-hang-timeout 30s
pwsh ./eng/conformance.ps1 -Mode run -NoBuild -Candidate artifacts/publish/win-x64-aot/tsc-cs.exe -Oracle artifacts/tools/tsgo.exe -OutputDirectory artifacts/conformance/local-curated -Gate
pwsh ./eng/conformance.ps1 -Mode run -NoBuild -Manifest benchmarks/conformance/heldout-20261224-stratified-v6.json -Candidate artifacts/publish/win-x64-aot/tsc-cs.exe -Oracle artifacts/tools/tsgo.exe -OutputDirectory artifacts/conformance/local-v6
pwsh ./eng/real-projects.ps1 -Mode run -Batch 20261223 -Variant check -OutputDirectory artifacts/real-projects/local-check
pwsh ./eng/real-projects.ps1 -Mode run -Batch 20261223 -Variant emit -OutputDirectory artifacts/real-projects/local-emit
```

## Native AOT paired benchmark

Final candidate (`e59b104`) versus the pinned Go oracle, paired Harness with 3 warmups,
5 samples and byte-identical output gating. Paired noise control: version p95 2.6%,
medium p95 5.0%.

| Workload | Go oracle median | Final C# median | C# / Go | Go CPU | C# CPU | Peak RSS C# / Go |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `version` | 20.76 ms | 19.98 ms | **0.962x** | 15.6 ms | 15.6 ms | **8.1 / 10.7 MiB** |
| `medium` | 83.38 ms | 94.17 ms | **1.129x** | 187.5 ms | 125.0 ms | **34.6 / 56.7 MiB** |
| `declarations` | 65.20 ms | 71.98 ms | **1.104x** | 171.9 ms | 78.1 ms | **33.6 / 51.2 MiB** |
| `huge-file` | 424.00 ms | 252.66 ms | **0.596x** | 562.5 ms | 234.4 ms | **90.7 / 182.5 MiB** |

Direct paired baseline-to-final comparison (`9caa13a` as first process, final `e59b104` as
second; separate run from the Go table, 3 warmups + 5 samples, medium noise p95 4.5%):

| Workload | `9caa13a` C# median | Final C# median | Final / baseline |
| --- | ---: | ---: | ---: |
| `version` | 20.54 ms | 20.54 ms | 1.000x |
| `medium` | 163.89 ms | 93.41 ms | **0.570x** (1.75x faster) |
| `declarations` | 120.10 ms | 71.43 ms | **0.595x** (1.68x faster) |
| `huge-file` | 371.66 ms | 253.04 ms | **0.681x** (1.47x faster) |

Against the Go oracle in the reference baseline run, `9caa13a` was 1.969x on `medium`
and 1.801x on `declarations`; the final snapshot narrows those to 1.129x and 1.104x.
Peak RSS remains below Go on all four final workloads. Note that Windows CPU sampling is
quantized (15.625 ms ticks), so short-workload CPU values are approximate.

- Binary size: final C# **13,813,248 bytes (13.17 MiB)**; baseline `9caa13a` 12,263,424
  bytes (11.70 MiB); Go oracle 29,468,672 bytes (28.10 MiB). The final AOT binary is
  46.9% smaller than Go, with the +1.47 MiB growth over baseline reflecting added
  correctness/diagnostic machinery.

### Isolated scan-prefilter A/B

Two swapped-order paired runs compared `61dee71` with `42361fd` (only the vectorized
`SearchValues<byte>` feature prefilter differs). Noise p95 was 5.3-6.3% on `medium`:

- `medium`: ratios 0.997x and 1.006x depending on order (within ±0.6 ms noise) — no
  measurable standalone gain over the much larger wave changes.
- `declarations`: 1.006x / 0.994x (order-dependent, within ±0.5 ms).
- `huge-file`: 0.990x and 0.977x (final C# / baseline after inverting the swapped run) —
  a repeatable ~1-2% improvement in both orderings.
- Binary sizes were identical at 13,701,120 bytes. We retain the change for the
  reproducible huge-file improvement and note its limited effect on medium/declarations.

### CoreCLR comparison (separate, not mixed into AOT claims)

Framework-dependent `dotnet` launch of `tsc-cs.dll`, paired against Go with the same
workloads (noise p95 medium 5.1%):

| Workload | Go oracle | CoreCLR C# | C# / Go | Peak RSS C# / Go |
| --- | ---: | ---: | ---: | ---: |
| `version` | 21.04 ms | 52.99 ms | 2.518x | 22.7 / 10.7 MiB |
| `medium` | 85.80 ms | 317.32 ms | 3.698x | 59.2 / 56.7 MiB |
| `declarations` | 64.28 ms | 303.26 ms | 4.718x | 59.1 / 51.2 MiB |
| `huge-file` | 420.55 ms | 841.25 ms | 2.000x | 117.8 / 165.7 MiB |

Native AOT remains essential for the current startup and throughput frontier; the
framework-dependent CLI should not inherit AOT performance claims.

## Remaining risks

- `medium` (1.129x) and `declarations` (1.104x) are still slower than Go on Native AOT;
  `version` and `huge-file` are faster, while CPU and RSS measurements favor C# on the
  larger workloads. CoreCLR is materially slower across all four.
- Held-out v6 is 57/57 candidate-clean on executed configurations, but v5 still has 12
  candidate diagnostic mismatches (43/55 candidate-clean), and the full 12,444-case
  official corpus has not been exhaustively run.
- Floating-UI emits 97/97 byte-identical files but still produces 67 extra check
  diagnostics (callback implicit-any, unknown[] assignability, and narrowing edges).
- The compiler remains an early preview: watch mode, incremental/build mode, language
  service/LSP APIs, and full compiler-API compatibility are outside this wave.
