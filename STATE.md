# Project state

Updated: 2026-12-25

## Phase

Open-source preview (`v0.3.1`) of tsc# (`tscs`), an independent C#/.NET implementation of the
TypeScript compiler. The project compares behavior against one pinned Go oracle and explores the
practical .NET Native AOT performance frontier. No numeric parity target and no upstream-tracking
commitment.

## Frozen inputs

- `typescript-go`: `89d5d5b2849a0db0957065889ca58536fa6d2e4a`
- TypeScript submodule: `5848bc5157b22ff7f4e3369f4645a514a433b15f`
- Go oracle toolchain: 1.26.3
- .NET SDK used for release builds: 11.0.101 (development runtime 11.0.1)
- Primary benchmark platform: quiet Windows Server 2025 x64 host 3800X, AMD Ryzen 9 5950X
  16C/32T (fixed 3401 MHz), 128 GiB RAM; binaries built with .NET SDK 11.0.101

## Working end to end

- UTF-8 source text and byte spans with BOM/UTF-16 decoding, line mapping and position projection
- scanner and typed parser for modern TypeScript and TSX; depth guards against stack exhaustion;
  all 108 bundled libraries parse with zero syntax diagnostics
- multi-file module graph/binder, relative resolution, `node_modules` package resolution
  (`types`, `typings`, `exports`, `imports`), `tsconfig` `baseUrl`/`paths` aliases, recursive
  `extends`, `${configDir}`, `include`/`exclude`, `declarationDir`
- structural, generic, class, module and control-flow checking with `tsgo 7.1` exit conventions
- JavaScript (including downlevel transforms and CommonJS/ESM forms), declaration, declaration-map
  and V3 source-map emit
- `tscs` CLI (renamed from historical `tsc-cs` in v0.3.0), Native AOT publish,
  and `Sdcb.TypeScriptCS.Core` / `Sdcb.TypeScriptCS.Cli`
  packages attached to tag-driven GitHub Releases
- Native AOT performance sprint: contextual object-literal certificate reuse, parallel
  checking of eligible isolated modules, certified literal object declaration fast paths,
  a bounded pure inline-object type shape cache, parser/scanner and JavaScript emit hot
  paths, and bounded parallel emit generation with sequential source-order writes
- all 108 pinned standard-library declaration files embedded as resources (SHA-256 verified);
  generated catalog of all 2,130 pinned upstream diagnostic templates
- paired differential benchmark harness with byte-level output, work metrics, elapsed/CPU/RSS and
  noise-control reporting
- reproducible four-tool black-box benchmark runner with quiet-host gates and all supported mode
  comparisons (tsgo, tsc-rs 0.9.0, tsrs 7.1.0) and explicit N/A evidence
- manifest-driven conformance runner over pinned official compiler cases, including frozen
  held-out v1-v8 and 16 frozen real projects
- deterministic robustness harness covering malformed UTF-8, deep nesting, long tokens,
  diagnostic storms, large inputs, module graphs and seed-driven token soup

## Clean acceptance snapshot (`v0.3.1`, 2026-12-25)

- compiler snapshot: `73f5ca6` (packaged with version metadata `0.3.1`); clean detached checkout
  at `73f5ca6` rebuilt and passed the full test suite, curated gate and held-out reproduction
- xUnit tests at `v0.3.1` release prep: **2,122 passed / 0 failed / 0 skipped**
- curated gate (209 configurations): 179 passed / 27 retained oracle-baseline failed / 3 skipped;
  0 candidate-vs-oracle failures, 0 regressions, 0 new skips
- frozen held-out samples v1-v8 (635 configurations): 522 executed configurations — 484 passed /
  38 retained oracle-baseline failed / 113 skipped; 0 candidate-vs-oracle failures (also verified
  from a clean-built AOT binary)
- frozen real projects: 16/16 projects pass check with zero missing/extra diagnostics; 1,242
  emitted files are byte-identical across 15 applicable projects (type-fest is declaration-only)
- robustness full corpus: 432/432 cases across 16 seeds; 864/864 normal exits, 0 timeouts, 0
  abnormal exits
- Native AOT `win-x64` release-prep binary: 14,706,688 bytes (14.03 MiB) vs Go oracle 29,468,672
  bytes (28.10 MiB); `--version` reports `Version 0.3.1`
- output-gated benchmark on quiet 3800X (Ryzen 9 5950X, 7 warmups + 21 samples): `version`
  0.936×, `medium` 0.749×, `declarations` 0.643×, `huge-file` 0.344× vs Go; lower peak RSS on
  all four workloads
- against `v0.3.0` on the same 3800X host (15-sample swapped A/B): `medium` 0.669× / 0.673×,
  `declarations` 0.610× / 0.590×, `huge-file` 0.577× / 0.588×; RSS down on all workloads
- four-tool benchmark gate (tsgo, tsc-rs 0.9.0, tsrs 7.1.0): PASS, 252 measured samples, 12
  capability probes, 3 explicit N/A modes, 0 output-gate failures; `tsc-rs --fast` still leads
  medium/declarations and `tsc-rs` leads `huge-file`, while tscs leads Go on all four workloads

Correctness, real-project coverage, performance and robustness work continues on `main` after this
snapshot. See [`docs/history/index.md`](docs/history/index.md) for the chronological history and
document map, and `docs/` for architecture notes and experiment records.

## Known limitations

Still an early preview rather than a complete `tsc` replacement: no watch/incremental/build mode,
no language-service/LSP features, no full compiler-API compatibility, and the public NuGet API is
unstable. Frozen curated, held-out v1-v8 and real-project gates are candidate-clean, but an
unfrozen exploratory held-out re-sample still found 25 candidate diagnostic mismatches in 91
executed configurations; the full 12,444-case official corpus is not exhausted. On the synthetic
output-gated snapshot, tscs leads Go on all four workloads and is in Rust's default performance
tier on `medium`/`declarations`, but `tsc-rs --fast` still leads `medium`/`declarations` and
`tsc-rs` leads `huge-file`. These are not full-compiler claims. See
[`docs/research/remaining-gaps-20261225.md`](docs/research/remaining-gaps-20261225.md) for the
next-wave backlog.
