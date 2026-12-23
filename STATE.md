# Project state

Updated: 2026-12-23

## Phase

Private first-phase compiler research: find the practical .NET performance frontier while
remaining faithful to one pinned Go oracle. No numeric parity/surpass target and no
upstream-tracking commitment.

## Frozen inputs

- `typescript-go`: `89d5d5b2849a0db0957065889ca58536fa6d2e4a`
- TypeScript submodule: `5848bc5157b22ff7f4e3369f4645a514a433b15f`
- Go oracle toolchain: 1.26.3 (1.26.2 triggers an upstream compiler ICE on this source)
- .NET SDK/runtime: 11.0.101 / 11.0.1
- Primary target: Windows x64, Ryzen 7 5800X

## Working end to end

- UTF-8 source text and byte spans
- VFS-compatible UTF-8 BOM and UTF-16LE/BE decoding at file load
- lazy UTF-8/UTF-16 `PositionMap`, ECMAScript line starts, UTF-16 diagnostic columns
- scanner and typed parser for modern TypeScript declarations and expressions; all 108
  bundled libraries parse with zero syntax diagnostics
- multi-file module graph/binder, relative resolution, re-exports, lazy links and cycle guards
- bare `node_modules` package resolution (`types`, `typings`, `exports` conditions, `imports`
  subpaths) and `tsconfig` `baseUrl`/`paths` aliases
- on-demand bundled-library loading plus structural, generic, class, and module checking
- JavaScript, CommonJS prologue, declaration, and V3 source-map emit
- `tsgo 7.1` CLI exit conventions: 0 success, 2 diagnostics, 1 suppressed `noEmitOnError`
- JSONC project loading, source globbing, output mapping, `tsc-cs` CLI
- recursive `tsconfig` `extends` (single/array, relative/package targets, cycle checks,
  `${configDir}`), per-origin relative path and include/exclude rebasing, TypeScript-like
  implicit directory includes and common-folder pruning, plus `declarationDir` output and
  TS5069 validation
- Native AOT publish
- paired differential benchmark harness with byte-level output gate, elapsed/CPU/RSS report
- 481 passing xUnit tests, smoke and benchmark output files byte-identical to the pinned
  oracle, and all four synthetic benchmark workloads passing the output gate
- all 108 pinned standard-library declaration files embedded as resources and verified by
  SHA-256; the generated upstream diagnostic catalog contains all 2,130 templates
- manifest-driven conformance runner over pinned official compiler cases. The latest
  159-source / 209-configuration curated run has 206 executed configurations:
  **179 passed / 27 failed / 3 skipped (86.9% executed pass rate)**. All 27 failures are
  retained oracle-vs-historical-baseline discrepancies; candidate-vs-pinned-oracle
  checks have **zero failures**, and the wave-6 regression gate passes with **zero
  candidate regressions**. Clean Native AOT results for final tree `015fb78`
  (code identical to `8f88079`): `artifacts/conformance/final-015fb78-aot/`.
- extra probe manifests beyond the curated slice: JSX is candidate-clean (10 pass / 5
  retained baseline-only / 1 skip), enum-extra is 6/6, classes/enums is 28 pass / 4 retained
  baseline-only / 1 skip with zero candidate-vs-oracle failures, standard decorators is
  25/25, declaration portability is 5 pass / 0 failed / 4 skipped (100% executed), and
  declarations-more is 10 pass / 2 failed (11/12 are candidate-vs-oracle clean; one
  failure is a retained official-baseline difference and only `declComputedMember` remains
  a candidate declaration-emit gap).
- Real-project parser check: the pinned TypeScript compiler's 77-file / 9.4 MB
  `src/compiler` tree exposed a 9+ GB parser runaway from raw `<...>` token balancing;
  speculative real type-grammar validation in `a317303` fixes it. Parse-only execution now
  finishes in about 621 ms on CoreCLR, with `checker.ts` clean in 150 ms.
- measured .NET hot paths: Text/StringUtil experiment `0011` gives 30-91% codec time
  reductions and removes ~9 MB allocations on the 16K-literal fixture; Scanner experiment
  `0012` gives 9-20% per-token scan gains (61.7% on JSX text) with identical allocations,
  a 1,428-case differential corpus match, and an unchanged Native AOT output gate.
- latest output-gated Native AOT benchmark (2 warmups / 5 samples, Go control p95 2.3%
  version and 7.9% medium): `version` 18.49 vs 19.64 ms (0.942), `medium` 135.97 vs
  76.53 ms (1.777), `declarations` 91.90 vs 61.21 ms (1.502), `huge-file` 313.52 vs
  425.55 ms (0.737); binary 10.29 MiB vs Go 28.10 MiB. Synthetic, output-gated only.
- GitHub Actions CI covers Windows tests, Linux tests, and Windows Native AOT publish;
  `actions/checkout` and `actions/setup-dotnet` are on Node 24-compatible `v6.1.0`

## Known limitations

The curated 209-configuration slice is candidate-clean against the pinned oracle, but it is
still a curated subset of the 12,444 official compiler/conformance cases. Remaining work
includes expanding coverage across the full corpus, closing the remaining
`declarations-more` gap (computed class-member emission),
validating full semantic checking on real
projects, full mapped/conditional type semantics, incremental/watch/build, LSP, and API.
Synthetic speed summaries are not full-compiler claims.

## Next work queue

1. Close the remaining `declarations-more` computed-class-member gap.
2. Expand the conformance corpus beyond the curated 159 sources and add held-out real
   projects; retain skips and oracle discrepancies explicitly.
3. Profile full semantic checking on the 77-file TypeScript compiler project once its
   diagnostics stabilize; continue equal-output profiling, GC, PGO, and runtime modes.
4. Finish mapped/conditional type inference, module-resolution edge cases, and real-project
   incremental/build/LSP follow-ups.

## Recovery commands

```powershell
dotnet test TypeScriptCS.slnx -c Release
./eng/verify.ps1 -PublishAot
./eng/bootstrap-oracle.ps1
./eng/benchmark.ps1
./eng/conformance.ps1
```

Never accept a speed summary when output differs. Never cite the 2026-12-22 synthetic
ratios as a full TypeScript compiler comparison.
