# Project state

Updated: 2026-12-25

## Phase

Open-source preview (`v0.3.0`) of tsc# (`tscs`), an independent C#/.NET implementation of the
TypeScript compiler. The project compares behavior against one pinned Go oracle and explores the
practical .NET Native AOT performance frontier. No numeric parity target and no upstream-tracking
commitment.

## Frozen inputs

- `typescript-go`: `89d5d5b2849a0db0957065889ca58536fa6d2e4a`
- TypeScript submodule: `5848bc5157b22ff7f4e3369f4645a514a433b15f`
- Go oracle toolchain: 1.26.3
- .NET SDK/runtime: 11.0.101 / 11.0.1
- Primary benchmark platform: Windows x64, Ryzen 7 5800X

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

## Clean acceptance snapshot (`v0.3.0`, 2026-12-25)

- xUnit tests at `v0.3.0` release prep: **2,096 passed / 0 failed / 0 skipped**; a fresh detached
  worktree at `e19b8cf` restored and passed the same 2,096 tests
- curated gate (209 configurations): 179 passed / 27 retained oracle-baseline failed / 3 skipped;
  0 candidate-vs-oracle failures, 0 regressions, 0 new skips
- frozen held-out samples v1-v8 (635 configurations): 522 executed configurations — 484 passed /
  38 retained oracle-baseline failed / 113 skipped; 0 candidate-vs-oracle failures
- frozen real projects: 16/16 projects pass check with zero missing/extra diagnostics; 1,242
  emitted files are byte-identical across 15 applicable projects (type-fest is declaration-only)
- robustness full corpus: 432/432 cases across 16 seeds; 864/864 normal exits, 0 timeouts, 0
  abnormal exits
- Native AOT `win-x64` binary: 14,664,704 bytes (13.99 MiB) vs Go oracle 29,468,672 bytes
  (28.10 MiB)
- output-gated benchmark (7 warmups + 9 samples): `version` 0.952×, `medium` 1.203×,
  `declarations` 1.156×, `huge-file` 0.634×; lower peak RSS on all four workloads
- four-tool benchmark gate: PASS, 252 measured samples, 12 capability probes, 3 explicit N/A
  modes, 0 output-gate failures

Correctness, real-project coverage, performance and robustness work continues on `main` after this
snapshot. See [`docs/history/index.md`](docs/history/index.md) for the chronological history and
document map, and `docs/` for architecture notes and experiment records.

## Known limitations

Still an early preview rather than a complete `tsc` replacement: no watch/incremental/build mode,
no language-service/LSP features, no full compiler-API compatibility, and the public NuGet API is
unstable. Frozen curated, held-out v1-v8 and real-project gates are candidate-clean, but an
unfrozen exploratory held-out re-sample still found 25 candidate diagnostic mismatches in 91
executed configurations; the full 12,444-case official corpus is not exhausted. Synthetic
benchmark speedups are not full-compiler claims. See
[`docs/research/remaining-gaps-20261225.md`](docs/research/remaining-gaps-20261225.md) for the
next-wave backlog.
