# Experiment 0016: v0.1.0 post-release correctness wave and performance probes

Date: 2026-12-24. Compiler snapshot: `2829e0c` (Native AOT win-x64 unless marked
CoreCLR).

## Question

After the v0.1.0 release, how far can the remaining held-out v5 candidate
mismatches be closed without weakening frozen gates, and can low-risk
profile-guided changes improve the remaining medium/declarations AOT gap?

## Inputs

- Pinned oracle: `typescript-go` `89d5d5b2849a0db0957065889ca58536fa6d2e4a`,
  TypeScript submodule `5848bc5157b22ff7f4e3369f4645a514a433b15f`.
- .NET SDK/runtime: `11.0.101` / `11.0.1`; host Ryzen 7 5800X, 64 GiB RAM,
  Windows x64.
- Unchanged frozen inputs: curated wave5/wave6 manifests and baselines, held-out
  v1-v6 manifests, canonical batch `20261223`, real-project batches
  `20261224-r3` and `20261224-r4`.

## Changes landed

- **Control flow and diagnostics**: class-expression constructor bodies use an
  independent flow, top-level lexical declarations participate in
  before-declaration/definite-assignment checking, ambient top-level bindings
  stay outside that temporal-dead-zone scope, and boolean bitwise operands
  report the pinned `TS2447` operator diagnostic.
- **Contextual checking**: unannotated contextual arrows elaborate return
  mismatches at the returned expression; JSX contextual references narrow
  instantiable union constraints and merge union-member properties; generic
  inference accumulates cross-argument candidates and combines nullable/common
  supertypes in both checker and simple resolver paths.
- **Parser and declaration grammar**: JSX attribute/list recovery and TSX
  non-JSX angle handling align with the pinned parser; parameter-property
  modifiers accept object binding patterns then report `TS1187`; `NoInfer<T>`
  is implemented as a transparent intrinsic inference barrier; type-predicate
  recovery ports `parseFunctionBlockOrSemicolon`/`scanTypeMemberStart` list
  recovery and defers checker-stage `TS1108`.
- **Decorators**: use-before checking moves after flow initialization, covers
  class/member/parameter decorators and enum member property initialization,
  preserves non-IIFE deferral, and anchors decorated-parameter `TS7006` at the
  parameter node span.
- **Literal widening**: unresolved `Set`/`Map` constructor type parameters
  widen fresh array/tuple literals from provisional `unknown` contexts to their
  base primitive types, aligning mutable container inference.
- **Generic indexed relations**: generic `T[K]`, `keyof T`, and homomorphic
  mapped element accesses retain deferred indexed types, validate generic keys
  at the element-access span, report readonly mapped writes, and apply
  constraint fallback/error chains in relations.

## Verification snapshot

| Gate | Result at `2829e0c` |
| --- | --- |
| xUnit (`dotnet test TypeScriptCS.slnx -c Release`) | **1,583 passed / 0 failed / 0 skipped** |
| Curated gate (209 configurations) | **179 passed / 27 retained oracle-baseline failures / 3 skipped**; candidate regressions 0, new skips 0, integrity failures 0 |
| Held-out v1 (64 configurations) | 50 passed / 2 oracle-baseline-only failures / 12 skipped; **52/52 candidate-clean** |
| Held-out v2 (81 configurations) | 49 passed / 5 oracle-baseline-only failures / 27 skipped; **54/54 candidate-clean** |
| Held-out v3 (76 configurations) | 52 passed / 3 oracle-baseline-only failures / 21 skipped; **55/55 candidate-clean** |
| Held-out v4 (84 configurations) | 58 passed / 5 oracle-baseline-only failures / 21 skipped; **63/63 candidate-clean** |
| Held-out v5 (60 configurations) | **48 passed / 7 failed / 5 skipped**; **0 candidate mismatches** (7 retained oracle-baseline discrepancies); **55/55 executed candidate-clean** |
| Held-out v6 (60 configurations) | 54 passed / 3 oracle-baseline-only failures / 3 skipped; **57/57 candidate-clean** |

Canonical projects (`20261223`):

- Check: ts-pattern 0/0, type-fest 3/3, zod 2/2, fp-ts 5/5 — all PASS.
- Emit: ts-pattern 20/20, zod 88/88, fp-ts 123/123 byte-identical — all PASS;
  type-fest emit remains not applicable (declaration-only).

Frozen real-project batch `20261224-r3`:

- Inputs: sonner `0d32cb4cdab9bba16d373bd2b73450c1ae4a321b` (236 files,
  10,350,466 bytes), tsyringe `78222334f49265ea2874fac2c73284345c1124d9`
  (71 files, 375,470 bytes), class-transformer
  `a2734a5d154c9b0beb9a10555a04416bc371de06` (181 files, 4,066,659 bytes),
  tsdoc `b314616a1ac607fab11b5197992550d47b49c76e` (60 files, 412,373 bytes).
- Check: sonner, tsyringe, class-transformer, tsdoc — all PASS, 0 missing/extra.
- Emit: sonner 5/5, tsyringe 41/41, class-transformer 68/68, tsdoc 59/59 —
  all byte-identical.

Frozen real-project batch `20261224-r4`:

- Inputs: valtio `26d8ca8cb6e5bb3b9516d429e50bc5aab1f42e0d` (116 files,
  2,378,178 bytes), is `e9c026c611c1160eaad50da00be4e676b626018f` (185
  files, 4,153,859 bytes), cmdk
  `dd2250ed608443e8f32bafc5fa2d1d07a3746aa3` (593 files, 6,639,618 bytes),
  floating-ui `799dfa3c01a50f6e777ea5bf543e5d9865f4cc9c` (401 files,
  11,595,538 bytes).
- Check: valtio, is, cmdk PASS; floating-ui remains 65 extra candidate
  diagnostics versus oracle exit 0.
- Emit: valtio 14/14, is 3/3, cmdk 2/2 PASS; floating-ui emits 97/97
  byte-identical artifacts but its combined check remains failed on the same
  65 diagnostics.

Reproduction:

```powershell
dotnet test TypeScriptCS.slnx -c Release --no-restore --nologo --blame-hang-timeout 30s
pwsh ./eng/conformance.ps1 -Mode run -NoBuild -Candidate artifacts/publish/win-x64-aot/tsc-cs.exe -Oracle artifacts/tools/tsgo.exe -OutputDirectory artifacts/session-20261224/final-curated-all -Gate
pwsh ./eng/conformance.ps1 -Mode run -Manifest benchmarks/conformance/heldout-20261224-stratified-v5.json -Candidate artifacts/publish/win-x64-aot/tsc-cs.exe -Oracle artifacts/tools/tsgo.exe -OutputDirectory artifacts/session-20261224/final3-v5-all -NoBuild -Baseline ''
pwsh ./eng/real-projects.ps1 -Mode run -Batch 20261223 -Variant check -OutputDirectory artifacts/session-20261224/canonical-final-check
pwsh ./eng/real-projects.ps1 -Mode run -Batch 20261223 -Variant emit -OutputDirectory artifacts/session-20261224/canonical-final-emit
pwsh ./eng/real-projects.ps1 -Mode run -Batch 20261224-r3 -ProjectRoot C:\Users\sdfly\scratch\tsc-cs-real-projects-20261224 -Variant check -OutputDirectory artifacts/session-20261224/r3-final-check
pwsh ./eng/real-projects.ps1 -Mode run -Batch 20261224-r4 -ProjectRoot C:\Users\sdfly\scratch\tsc-cs-real-projects-20261224-r4 -Variant check -OutputDirectory artifacts/session-20261224/r4-final-check
```

## Native AOT paired benchmark

Final `2829e0c` versus pinned Go oracle, 7 warmups + 9 samples, byte-identical
output fingerprint gating. This run was taken under unusually high host noise
(paired p95: version 22.3%, medium 17.3%); its C# medians for medium (101.25 ms)
and declarations (78.81 ms) agree within 0.7 ms / 0.1 ms with the immediately
preceding clean `d4a2084` run (5 warmups + 7 samples, p95 medium 6.6%;
101.90 ms / 78.70 ms), so the paired ratios are retained with that caveat.

| Workload | Go median | C# AOT median | C# / Go | Go CPU | C# CPU | Peak RSS C# / Go |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `version` | 23.98 ms | 22.79 ms | **0.951x** | 15.6 ms | 15.6 ms | **7.8 / 10.7 MiB** |
| `medium` | 89.69 ms | 101.25 ms | **1.129x** | 312.5 ms | 109.4 ms | **34.5 / 56.6 MiB** |
| `declarations` | 71.39 ms | 78.81 ms | **1.104x** | 234.4 ms | 93.8 ms | **33.4 / 51.2 MiB** |
| `huge-file` | 462.51 ms | 297.81 ms | **0.644x** | 687.5 ms | 281.3 ms | **92.1 / 172.4 MiB** |

*Windows CPU sampling is quantized in 15.625 ms ticks, so very short workloads
can read zero. This run was recorded with a slower host baseline than the
clean `d56c55c` snapshot (Go medium 83.38 -> 89.69 ms), so absolute times should
not be compared across runs; paired ratios are the performance signal.

Direct paired baseline-to-final comparison (`9caa13a` as first process,
`2829e0c` as second, 5 warmups + 7 samples; this run also had high host
noise (medium p95 19.1%), while the clean `d4a2084` pair (p95 6.3%) measured
0.591x / 0.620x / 0.728x for medium / declarations / huge-file):

| Workload | `9caa13a` median | `2829e0c` median | Final / baseline |
| --- | ---: | ---: | ---: |
| `version` | 20.30 ms | 20.12 ms | 0.991x |
| `medium` | 172.31 ms | 100.02 ms | **0.581x (1.72x faster)** |
| `declarations` | 124.09 ms | 75.93 ms | **0.612x (1.63x faster)** |
| `huge-file` | 447.96 ms | 334.81 ms | **0.747x (1.34x faster)** |

- Binary size: final C# **13,849,088 bytes (13.21 MiB)**; baseline `9caa13a`
  12,263,424 bytes (11.70 MiB); Go oracle 29,468,672 bytes (28.10 MiB).
- Peak working set remains below Go on all four paired workloads.

### CoreCLR comparison

Framework-dependent `dotnet` launch of `tsc-cs.dll`, paired against Go
(medium noise p95 5.2%; version noise p95 21.9%):

| Workload | Go oracle | CoreCLR C# | C# / Go | Peak RSS C# / Go |
| --- | ---: | ---: | ---: | ---: |
| `version` | 23.36 ms | 58.16 ms | 2.490x | 22.5 / 10.8 MiB |
| `medium` | 93.17 ms | 335.52 ms | 3.601x | 59.7 / 56.7 MiB |
| `declarations` | 69.89 ms | 334.06 ms | 4.780x | 59.4 / 50.5 MiB |
| `huge-file` | 462.39 ms | 945.93 ms | 2.046x | 119.8 / 177.3 MiB |

Native AOT remains essential for competitive CLI throughput and startup.

## Performance probes not retained

All probes below ran in isolated worktrees; none showed a repeatable improvement
larger than paired noise, and most trended slower, so they were not merged:

- Declaration source-map token-scan guards when declaration maps are disabled:
  no repeatable medium/declarations gain.
- `ModuleScopeVarScanner` enum-kind dispatch: 1,577 tests passed, but swapped
  5-sample A/B showed roughly 6-15% slower medium/declarations medians.
- Short UTF-8 identifier ASCII conversion via `Ascii.ToUtf16` plus vectorized
  line-break scanning: 1,574 tests passed, combined A/B did not beat baseline.
- Parser top-level statement-list pre-sizing (`sourceLength / 64`): swapped
  A/B trended slower on declarations and increased variance.
- `CodeWriter.Write(ReadOnlySpan<char>)` short-string manual copy loop: 5-7
  sample swapped A/B noise p95 ranged 13-37%, with no reliable medium or
  declarations gain.

Outer-loop allocation/GC and relation active-set costs remain profile targets:
the earlier CoreCLR profile attributed large samples to
`Buffer.BulkMoveWithWriteBarrier` reached through relation `HashSet.Add` and
to parser/emitter collections. No change is retained without clean paired
evidence.

## Remaining risks

- Held-out v5 now has **zero candidate mismatches** across all 55 executed
  configurations. Its seven retained failures are frozen oracle-vs-official
  baseline discrepancies and remain visible in reports.
- Floating-UI emits 97/97 byte-identical files but still produces 65 extra
  check diagnostics, mainly recursive `Prettify` contextual inference,
  unknown-array assignability, and narrowing/implicit-any edges.
- Array.from union inference was diagnosed separately: a branch-candidate
  experiment reduced floating-ui to 62 extras (fixing `getClientRects` and
  three cascades) but introduced five React diagnostics, so it was fully
  reverted pending a more faithful port of union-to-union candidate collection.
- The full 12,444-case official corpus has not been exhaustively executed;
  held-out layers v1-v6 are bounded stratified samples with visible skips.
- CoreCLR is materially slower than Native AOT; watch mode, incremental/build
  mode, LSP/language-service APIs, and full compiler-API compatibility remain
  outside this wave.
