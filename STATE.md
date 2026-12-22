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
- Native AOT publish
- paired differential benchmark harness with byte-level output gate, elapsed/CPU/RSS report
- 253 passing xUnit tests, six smoke output files byte-identical to the pinned oracle, and
  all four synthetic benchmark workloads passing the output gate
- all 108 pinned standard-library declaration files embedded as resources and verified by
  SHA-256; the generated upstream diagnostic catalog contains all 2,130 templates
- manifest-driven conformance runner over pinned official compiler cases. Wave 4 on clean
  commit `d0b59ca` matches the pinned oracle on **83/83 executed configurations** in the
  83-source-case / 87-configuration manifest: 74 runner passes, 9 retained
  `oracle-diagnostics-match-baseline` discrepancies, 4 skips, zero candidate regressions;
  the regression gate passes against the pinned wave-3 baseline
- expanded wave-5 manifest: 159 source cases / 209 configurations with 206 executed (85
  pass, 121 fail, 3 skip; 41.3% pass), candidate-oracle parity 95/206, and 27
  oracle-vs-historical-baseline discrepancies retained. The regression gate against the
  original 87-configuration cohort passes with zero regressions and 122 added cases
- GitHub Actions CI passes Windows tests, Linux tests, and Windows Native AOT publish

## Known limitations

The curated wave-4 slice matches the pinned oracle, but it is only 83 cases. Remaining work
includes expanding into TSX/JSX, source maps, multi-file layouts, library declarations, more
syntax/recovery, real projects, the full upstream corpus, ambient/global library merging,
incremental/watch/build, LSP, and API. Confirmed benchmark speedups are therefore not
full-compiler claims.

## Next work queue

1. Expand conformance beyond 83 cases with TSX, source maps, multi-file, library, and option
   cases; retain skips and oracle discrepancies explicitly.
2. Add real-project and performance workloads now that candidate-oracle parity holds on the
   curated slice.
3. Finish cooked escapes, full error recovery parity, and comment-preserving printing.
4. Complete ambient/global library merging and package/import edge cases.
5. Scale to the full official compiler/conformance corpus and real projects.
6. Profile equal-coverage paths; then test layout, GC, PGO, parallelism, and runtime modes.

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
