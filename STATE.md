# Project state

Updated: 2026-12-26

## Phase

Open-source preview (`v0.4.0`) of tsc# (`tscs`), an independent C#/.NET implementation of the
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
  packages attached to tag-driven GitHub Releases and mirrored to the internal ProGet test feed
- six runnable LINQPad 9 program queries packed under `linqpad-samples/` in Core with the
  `linqpad-samples` NuGet tag and verified against a .NET 11 query host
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

## Frozen evidence snapshot (`v0.4.0` preview, 2026-12-26)

- compiler source freeze: `a7508c5`; release candidate `ed88c6a` adds version metadata `0.4.0`,
  docs, LINQPad samples and packaging checks; GitHub marks the `v0.4.0` release as a pre-release
- xUnit tests at release prep: **2,903 passed / 0 failed / 0 skipped** (2,902 frozen-anchor tests
  plus the LINQPad sample contract test)
- curated gate (209 configurations): 179 passed / 27 retained oracle-baseline discrepancies /
  3 skipped; 0 candidate-vs-oracle failures, 0 regressions
- frozen held-out v1-v9: 574 passed / 39 retained oracle-baseline discrepancies / 127 skipped;
  0 candidate-vs-oracle mismatches
- VSCode subset: 5/5 raw exact; real projects `20261223`: 4/4 PASS (raw exact 1/4,
  CRLF-only differences otherwise; LF-normalized 4/4 exact); zod: 8.34-8.96 s, 590.54-590.89 MiB,
  exact two `TS2339` diagnostics
- robustness: 432/432 cases across 16 seeds; 864/864 normal exits, 0 timeouts or abnormal exits
- frozen release Native AOT `win-x64` binary: 16,638,976 bytes, SHA-256
  `C1384289E7497DC14A592DBFCC3F310B9B602526DF3C692C89E0355A36EA2C94`
- detached 3800X bidirectional A/B vs `74cf97b` (38.78 s, 1% start load): forward/folded ratios
  `version` 1.025x/0.999x, `medium` 1.014x/1.027x, `declarations` 1.037x/1.032x,
  `huge-file` 1.043x/1.096x; geometric means 1.012x/1.021x/1.034x/1.070x; all four output
  fingerprints matched and the performance hold remains
- formal frozen-AOT reruns for real-project batches r3-r6 remain outstanding; r6 exploratory is
  0/4; audit ledger has 3 confirmed blockers, 114 confirmed should-fix entries and partial coverage

Correctness, real-project coverage, performance and robustness work continues on `main` after this
snapshot. See [`docs/history/index.md`](docs/history/index.md) for the chronological history and
document map, and `docs/` for architecture notes and experiment records.

## Known limitations

Still an early preview rather than a complete `tsc` replacement: no watch/incremental/build mode,
no language-service/LSP features, no full compiler-API compatibility, and the public NuGet API is
unstable. Audit coverage is partial, the 167-entry ledger has 3 confirmed blockers and 114
confirmed should-fix entries, formal r3-r6 real-project reruns remain outstanding, and the r6
exploratory batch is 0/4. The final candidate is slower than `74cf97b` on `medium` (+2.05%),
`declarations` (+3.45%) and `huge-file` (+6.95%) by bidirectional geometric mean, so the
performance hold stays open and `v0.4.0` is a preview milestone rather than a parity claim. See
[`docs/research/feature-audit-status.md`](docs/research/feature-audit-status.md)
for the current audit state and next-wave backlog.
