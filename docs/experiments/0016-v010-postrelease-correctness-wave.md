# Experiment 0016: v0.1.0 post-release correctness wave and performance probes

Date: 2026-12-24. Compiler snapshot: `cdb55e0` (Native AOT win-x64 unless marked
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
  is implemented as a transparent intrinsic inference barrier.
- **Generic indexed relations**: generic `T[K]`, `keyof T`, and homomorphic
  mapped element accesses retain deferred indexed types, validate generic keys
  at the element-access span, report readonly mapped writes, and apply
  constraint fallback/error chains in relations.

## Verification snapshot

| Gate | Result at `cdb55e0` |
| --- | --- |
| xUnit (`dotnet test TypeScriptCS.slnx -c Release`) | **1,580 passed / 0 failed / 0 skipped** |
| Curated gate (209 configurations) | **179 passed / 27 retained oracle-baseline failures / 3 skipped**; candidate regressions 0, new skips 0, integrity failures 0 |
| Held-out v1 (64 configurations) | 50 passed / 2 oracle-baseline-only failures / 12 skipped; **52/52 candidate-clean** |
| Held-out v2 (81 configurations) | 49 passed / 5 oracle-baseline-only failures / 27 skipped; **54/54 candidate-clean** |
| Held-out v3 (76 configurations) | 52 passed / 3 oracle-baseline-only failures / 21 skipped; **55/55 candidate-clean** |
| Held-out v4 (84 configurations) | 58 passed / 5 oracle-baseline-only failures / 21 skipped; **63/63 candidate-clean** |
| Held-out v5 (60 configurations) | **47 passed / 8 failed / 5 skipped**; 2 candidate mismatches (7 oracle-baseline discrepancies); **53/55 executed candidate-clean** |
| Held-out v6 (60 configurations) | 54 passed / 3 oracle-baseline-only failures / 3 skipped; **57/57 candidate-clean** |

Canonical projects (`20261223`):

- Check: ts-pattern 0/0, type-fest 3/3, zod 2/2, fp-ts 5/5 — all PASS.
- Emit: ts-pattern 20/20, zod 88/88, fp-ts 123/123 byte-identical — all PASS;
  type-fest emit remains not applicable (declaration-only).

Frozen real-project batch `20261224-r3`:

- Check: sonner, tsyringe, class-transformer, tsdoc — all PASS, 0 missing/extra.
- Emit: sonner 5/5, tsyringe 41/41, class-transformer 68/68, tsdoc 59/59 —
  all byte-identical.

Frozen real-project batch `20261224-r4`:

- Check: valtio, is, cmdk PASS; floating-ui remains 67 extra candidate
  diagnostics versus oracle exit 0.
- Emit: valtio 14/14, is 3/3, cmdk 2/2 PASS; floating-ui emits 97/97
  byte-identical artifacts but its combined check remains failed on the same
  67 diagnostics.

Reproduction:

```powershell
dotnet test TypeScriptCS.slnx -c Release --no-restore --nologo --blame-hang-timeout 30s
pwsh ./eng/conformance.ps1 -Mode run -NoBuild -Candidate artifacts/publish/win-x64-aot/tsc-cs.exe -Oracle artifacts/tools/tsgo.exe -OutputDirectory artifacts/session-20261224/final-curated-cdb55e0 -Gate
pwsh ./eng/conformance.ps1 -Mode run -Manifest benchmarks/conformance/heldout-20261224-stratified-v5.json -Candidate artifacts/publish/win-x64-aot/tsc-cs.exe -Oracle artifacts/tools/tsgo.exe -OutputDirectory artifacts/session-20261224/final3-v5 -NoBuild -Baseline ''
pwsh ./eng/real-projects.ps1 -Mode run -Batch 20261223 -Variant check -OutputDirectory artifacts/session-20261224/final3-canonical-check
pwsh ./eng/real-projects.ps1 -Mode run -Batch 20261223 -Variant emit -OutputDirectory artifacts/session-20261224/final3-canonical-emit
```

## Native AOT paired benchmark

Final `cdb55e0` versus pinned Go oracle, 3 warmups + 5 samples, byte-identical
output fingerprint gating. Paired noise control p95: version 8.5%, medium 5.9%.

| Workload | Go median | C# AOT median | C# / Go | Go CPU | C# CPU | Peak RSS C# / Go |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `version` | 24.35 ms | 24.20 ms | **0.994x** | 15.6 ms | 0.0 ms* | **8.1 / 10.7 MiB** |
| `medium` | 94.81 ms | 105.95 ms | **1.118x** | 406.3 ms | 171.9 ms | **34.6 / 56.0 MiB** |
| `declarations` | 76.02 ms | 82.80 ms | **1.089x** | 187.5 ms | 93.8 ms | **33.3 / 50.7 MiB** |
| `huge-file` | 482.97 ms | 321.60 ms | **0.666x** | 703.1 ms | 296.9 ms | **92.0 / 167.6 MiB** |

*Windows CPU sampling is quantized in 15.625 ms ticks, so very short workloads
can read zero. This run was recorded with a slower host baseline than the
clean `d56c55c` snapshot (Go medium 83.38 -> 94.81 ms), so absolute times should
not be compared across runs; paired ratios are the performance signal.

Direct paired baseline-to-final comparison (`9caa13a` as first process,
`cdb55e0` as second, 3 warmups + 5 samples, medium noise p95 4.9%):

| Workload | `9caa13a` median | `cdb55e0` median | Final / baseline |
| --- | ---: | ---: | ---: |
| `version` | 24.25 ms | 24.90 ms | 1.027x |
| `medium` | 183.35 ms | 106.99 ms | **0.584x (1.71x faster)** |
| `declarations` | 130.99 ms | 85.17 ms | **0.650x (1.54x faster)** |
| `huge-file` | 393.95 ms | 291.82 ms | **0.741x (1.35x faster)** |

- Binary size: final C# **13,842,432 bytes (13.20 MiB)**; baseline `9caa13a`
  12,263,424 bytes (11.70 MiB); Go oracle 29,468,672 bytes (28.10 MiB).
- Peak working set remains below Go on all four paired workloads.

### CoreCLR comparison

Framework-dependent `dotnet` launch of `tsc-cs.dll`, paired against Go
(medium noise p95 4.4%; version noise p95 21.3%):

| Workload | Go oracle | CoreCLR C# | C# / Go | Peak RSS C# / Go |
| --- | ---: | ---: | ---: | ---: |
| `version` | 24.85 ms | 61.69 ms | 2.482x | 22.4 / 10.7 MiB |
| `medium` | 89.33 ms | 331.19 ms | 3.707x | 59.6 / 56.2 MiB |
| `declarations` | 67.63 ms | 326.04 ms | 4.821x | 59.4 / 50.8 MiB |
| `huge-file` | 461.74 ms | 921.52 ms | 1.996x | 119.8 / 179.7 MiB |

Native AOT remains essential for competitive CLI throughput and startup.

## Performance probes not retained

All probes below ran in isolated worktrees and passed the full xUnit suite
before timing; none showed a repeatable improvement larger than paired noise,
and most trended slower, so they were not merged:

- Declaration source-map token-scan guards when declaration maps are disabled:
  no repeatable medium/declarations gain.
- `ModuleScopeVarScanner` enum-kind dispatch: 1,577 tests passed, but swapped
  5-sample A/B showed roughly 6-15% slower medium/declarations medians.
- Short UTF-8 identifier ASCII conversion via `Ascii.ToUtf16` plus vectorized
  line-break scanning: 1,574 tests passed, combined A/B did not beat baseline.
- Parser top-level statement-list pre-sizing (`sourceLength / 64`): swapped
  A/B trended slower on declarations and increased variance.

Outer-loop allocation/GC and relation active-set costs remain profile targets:
the earlier CoreCLR profile attributed large samples to
`Buffer.BulkMoveWithWriteBarrier` reached through relation `HashSet.Add` and
to parser/emitter collections. No change is retained without clean paired
evidence.

## Remaining risks

- Held-out v5 still has two candidate mismatches:
  `control-flow/typeguardfunctionerrors` (parser recovery around type
  predicates) and `decorators/decoratorusedbeforedeclaration` (decorator
  evaluation/use-before spans). These are the immediate coverage targets.
- Floating-UI emits 97/97 byte-identical files but still produces 67 extra
  check diagnostics, mainly recursive `Prettify` contextual inference,
  unknown-array assignability, and narrowing/implicit-any edges.
- The full 12,444-case official corpus has not been exhaustively executed;
  held-out layers v1-v6 are bounded stratified samples with visible skips.
- CoreCLR is materially slower than Native AOT; watch mode, incremental/build
  mode, LSP/language-service APIs, and full compiler-API compatibility remain
  outside this wave.
