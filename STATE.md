# Project state

Updated: 2026-12-24

## Phase

Open-source preview (`v0.2.0`) of tsc# (`tscs`), an independent C#/.NET implementation of the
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
- `tsc-cs` CLI (the legacy v0.2.0 command name; planned to become `tscs`), Native AOT publish,
  and `Sdcb.TypeScriptCS.Core` / `Sdcb.TypeScriptCS.Cli`
  packages attached to tag-driven GitHub Releases
- all 108 pinned standard-library declaration files embedded as resources (SHA-256 verified);
  generated catalog of all 2,130 pinned upstream diagnostic templates
- paired differential benchmark harness with byte-level output gate, elapsed/CPU/RSS reporting
- manifest-driven conformance runner over pinned official compiler cases

## Clean acceptance snapshot (`v0.2.0`, 2026-12-24)

- xUnit tests at `v0.2.0` release prep: 1,583 passed / 0 failed / 0 skipped
- curated gate (209 configurations): 179 passed / 27 retained oracle-baseline failed / 3 skipped;
  0 candidate-vs-oracle failures, 0 regressions, 0 new skips
- frozen held-out samples v1–v6 (425 configurations): 336 executed configurations — 311 passed /
  25 retained oracle-baseline failed / 89 skipped; 0 candidate-vs-oracle failures
- frozen real projects: 11/12 projects pass check; floating-ui emits 97/97 byte-identical files
  but reports 65 extra check diagnostics against oracle exit 0; 520 emitted artifacts are
  byte-identical across the frozen project batches
- Native AOT `win-x64` binary: 13,849,088 bytes (13.21 MiB) vs Go oracle 29,468,672 bytes
  (28.10 MiB)
- output-gated benchmark (7 warmups + 9 samples): `version` 0.95×, `medium` 1.13×,
  `declarations` 1.10×, `huge-file` 0.64×; lower peak RSS on all four workloads

Correctness, real-project coverage, performance and robustness work continues on `main` after this
snapshot. See [`docs/history/index.md`](docs/history/index.md) for the chronological history and
document map, and `docs/` for architecture notes and experiment records.

## Known limitations

Still an early preview rather than a complete `tsc` replacement: no watch/incremental/build mode,
no language-service/LSP features, no full compiler-API compatibility, and the public NuGet API is
unstable. Coverage is expanding beyond the curated/frozen gates toward the full official corpus;
complex type-level edge cases remain. Synthetic benchmark speedups are not full-compiler claims.
