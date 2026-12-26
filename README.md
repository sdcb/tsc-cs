<img src="https://raw.githubusercontent.com/sdcb/tscs/main/assets/icon-512.png" width="64" align="right" alt="tsc# icon">

# tsc# [![CI](https://github.com/sdcb/tscs/actions/workflows/ci.yml/badge.svg)](https://github.com/sdcb/tscs/actions/workflows/ci.yml) [![License: Apache-2.0](https://img.shields.io/badge/license-Apache--2.0-blue.svg)](LICENSE) [![.NET 11](https://img.shields.io/badge/.NET-11-512BD4.svg)](global.json) [![Status: v0.4.0 preview](https://img.shields.io/badge/status-v0.4.0%20preview-orange.svg)](https://github.com/sdcb/tscs/releases)

An independent TypeScript compiler written in C# on .NET, published as Native AOT executables.

## Overview

tsc# (`tscs`) is a from-scratch C# implementation of the TypeScript compiler targeting
.NET 11. It aims to behave like the pinned `microsoft/typescript-go` compiler while exploring how
close a .NET Native AOT implementation can get to the practical compiler performance frontier.

The project is **early-stage (v0.4.0 preview)**. It is useful today for experimenting with a
native .NET TypeScript compiler, running its parser/checker/emitter, and reproducing its
differential verification workflow. It is not yet a drop-in replacement for `tsc`.

## What works

- **Parsing** — TypeScript and TSX syntax, templates, regex rescanning, decorators, classes,
  enums, namespaces, ambient modules, binding patterns, import/export forms, and modern syntax;
  parser recursion guards for deeply nested input.
- **Modules and projects** — multi-file module graph and binder, relative `.js`-to-`.ts` mapping,
  `node_modules` resolution (`types`, `typings`, `exports`, `imports` conditions), `tsconfig`
  `baseUrl`/`paths`, recursive `extends`, `${configDir}`, `include`/`exclude`, `outDir`,
  `declarationDir`, `rootDir`, and JSONC parsing.
- **Type checking** — structural typing for interfaces, classes, aliases and generic constraints;
  unions/intersections, control-flow narrowing, overloads, mapped/conditional/template-literal
  types, utility types, and `tsgo 7.1`-style exit-code conventions.
- **Emit** — JavaScript (including CommonJS/ESM interop and downlevel transforms), declaration
  files, declaration maps, and V3 source maps.
- **Compiler inputs** — 108 embedded standard-library declaration files and a generated catalog
  of 2,130 diagnostic templates from the pinned upstream.
- **Distribution** — one `tscs` command-line compiler; Native AOT executables for Windows,
  Linux and macOS; `Sdcb.TypeScriptCS.Core` /
  `Sdcb.TypeScriptCS.Cli` packages attached to GitHub Releases.

## Verification snapshot

Correctness is measured against a **pinned oracle**, not against evolving upstream releases:

- `microsoft/typescript-go` commit `89d5d5b2849a0db0957065889ca58536fa6d2e4a`
- TypeScript submodule commit `5848bc5157b22ff7f4e3369f4645a514a433b15f`
- Frozen manifests, baselines and expected outputs are never relaxed to make a change pass.

Snapshot from the final frozen evidence run at compiler source anchor
[`a7508c5`](https://github.com/sdcb/tscs/commit/a7508c5) and release candidate `ed88c6a`,
packaged as `v0.4.0` preview (2026-12-26). Release preparation after that anchor changes version
metadata, documentation, LINQPad samples and packaging checks; it does not claim a new
compiler-parity level.

| Gate | Result |
| --- | --- |
| Unit tests at release prep (`dotnet test TypeScriptCS.slnx -c Release`) | **2,903 passed / 0 failed / 0 skipped** (2,902 frozen-anchor tests plus the LINQPad contract test) |
| Curated conformance gate (209 configurations) | 179 passed / 27 retained oracle-baseline failures / 3 skipped; **0 candidate-vs-oracle failures**, 0 new skips, 0 regressions |
| Frozen held-out samples v1–v9 | 574 passed / 39 retained oracle-baseline failures / 127 skipped; **0 candidate-vs-oracle mismatches** |
| VSCode subset | **5/5 raw exact** |
| Real project checks (`20261223`) | **4/4 PASS**; raw exact 1/4, remaining differences CRLF-only (LF-normalized 4/4 exact) |
| Robustness full corpus | **432/432** cases across 16 seeds; 864/864 normal exits, 0 timeouts, 0 abnormal exits |
| Frozen Native AOT binary | **16,638,976 bytes**, SHA-256 `C1384289…2C94` vs Go oracle 29,468,672 bytes (28.10 MiB) |

Formal frozen-AOT reruns for real-project batches r3-r6 remain outstanding; the r6 exploratory
batch is 0/4. The 167-entry audit ledger records 3 `confirmed-blocker` and 114
`confirmed-should-fix` entries with **partial** audit coverage, so `v0.4.0` is a preview
milestone rather than a complete-parity claim. The 27 curated and 39 held-out failures are
retained oracle-baseline differences, not candidate regressions.

## Performance snapshot

The `v0.3.1` absolute Go comparison is retained as historical data in
[Experiment 0018](docs/history/experiments/0018-tscs-structural-performance-sprint.md). On the
quiet 3800X host, the final `v0.4.0` release candidate was checked with a detached bidirectional
A/B against `74cf97b` (7 warmups / 15 samples per direction; 38.78 s; all four output
fingerprints matched):

| Workload | Forward ratio | Reverse-folded ratio | Bidirectional geometric mean |
| --- | ---: | ---: | ---: |
| `version` | 1.025× | 0.999× | 1.012× (+1.20%; mixed) |
| `medium` | 1.014× | 1.027× | 1.021× (+2.05%) |
| `declarations` | 1.037× | 1.032× | 1.034× (+3.45%) |
| `huge-file` | 1.043× | 1.096× | 1.070× (+6.95%) |

`medium`, `declarations` and `huge-file` are consistently slower relative to that baseline, so
the performance hold stays in place and this preview makes no speedup claim.

## Branding and legacy names

The project brand is **tsc#** (repository and technical slug: **tscs**). Starting with `v0.3.0`,
release archives, executables and the `.NET tool` command use `tscs` (`tscs.exe` on Windows,
`tscs` elsewhere; archive prefix `tscs-`). The `v0.4.0` preview release keeps the same names and package
IDs: `Sdcb.TypeScriptCS.Core` and `Sdcb.TypeScriptCS.Cli`. The historical `v0.2.0` release retains
the `tsc-cs` names.

## Install and use

### Standalone Native AOT executables

Download the archive for your platform from [Releases](https://github.com/sdcb/tscs/releases):

| Platform | Asset |
| --- | --- |
| Windows x64 / x86 / Arm64 | `tscs-0.4.0-win-x64.zip`, `tscs-0.4.0-win-x86.zip`, `tscs-0.4.0-win-arm64.zip` |
| Linux x64 / Arm64 | `tscs-0.4.0-linux-x64.zip`, `tscs-0.4.0-linux-arm64.zip` |
| macOS x64 / Apple silicon | `tscs-0.4.0-osx-x64.zip`, `tscs-0.4.0-osx-arm64.zip` |

Each archive extracts to a versioned folder containing the executable (`tscs.exe` on Windows,
`tscs` elsewhere), `LICENSE`, `THIRD_PARTY_NOTICES.md`, and a short `README.txt`. Verify downloads
with the attached `SHA256SUMS.txt`. The executables are self-contained and do not require the
.NET runtime. They are unsigned; Windows SmartScreen or macOS Gatekeeper may warn on first launch.

```bash
tscs --version
tscs -p tsconfig.json
tscs src/index.ts --outDir dist
tscs -p tsconfig.json --noEmit
```

### .NET tool and class library packages

`Sdcb.TypeScriptCS.Core` and `Sdcb.TypeScriptCS.Cli` are currently distributed as release assets on
GitHub Releases, **not on nuget.org**. Download the `.nupkg` files from the release into a local
folder and use it as a package source:

```bash
# CLI as a local .NET tool
dotnet tool install --tool-path ./tools --add-source ./packages Sdcb.TypeScriptCS.Cli --version 0.4.0
./tools/tscs --version

# Compiler core library (parser/AST, checker, emitters)
dotnet add package Sdcb.TypeScriptCS.Core --source ./packages --version 0.4.0
```

The `.NET tool` package and `Sdcb.TypeScriptCS.Core` target `net11.0` and require the .NET 11
runtime. The NuGet API surface is a preview and may change between releases.

### LINQPad samples

`Sdcb.TypeScriptCS.Core` ships runnable LINQPad 9 C# program queries in the package root under
`linqpad-samples/` (source: [`src/TypeScriptCS.Core/linqpad-samples`](src/TypeScriptCS.Core/linqpad-samples)).
The package carries the `linqpad-samples` NuGet tag, so free LINQPad editions can list them in the
NuGet package's Samples tree when the package is available from a configured NuGet source. If it
is not already available from your configured sources, add the folder containing the downloaded
`.nupkg` as a local NuGet source in LINQPad, and run it under a .NET 11 runtime (for example,
`lprun9 -fx=11.0`). The queries set `Prerelease="true"` so they resolve preview packages as well
as later stable releases.

- `quick-start.linq` — create, load, check and emit a minimal two-file TypeScript project.
- `parse-and-diagnostics.linq` — inspect a syntax tree and parser diagnostic ranges in memory.
- `tsconfig-inspector.linq` — inspect merged options, `files`/`include`/`exclude`, and config diagnostics.
- `emit-javascript-and-types.linq` — compare modern ESM output (JavaScript, declarations, source map)
  with an ES2017 CommonJS build.
- `compiler-timings.linq` — inspect `CompilationPhaseTimings` and `CompilationWorkMetrics` for a
  generated 16-module chain plus an entry module.
- `bundled-standard-library.linq` — browse the 108 embedded standard-library declarations and read one.

## Build from source

Requirements: [.NET SDK 11.0.101](https://dotnet.microsoft.com/) (pinned in `global.json`). Building
Native AOT executables additionally requires the platform C toolchain (MSVC on Windows, clang on
Linux, Xcode command line tools on macOS).

```bash
dotnet build TypeScriptCS.slnx -c Release
dotnet test TypeScriptCS.slnx -c Release --blame-hang-timeout 30s

# Native AOT publish for a specific runtime identifier
dotnet publish src/TypeScriptCS.Cli/TypeScriptCS.Cli.csproj -c Release -r linux-x64 \
  -p:PublishAot=true --self-contained true -o artifacts/publish/linux-x64

# Packages
dotnet pack src/TypeScriptCS.Core/TypeScriptCS.Core.csproj -c Release -o artifacts/packages
dotnet pack src/TypeScriptCS.Cli/TypeScriptCS.Cli.csproj -c Release -o artifacts/packages
```

On Windows, `pwsh ./eng/verify.ps1 -PublishAot` runs tests, conformance self-checks, a Native AOT
publish and a smoke check. Differential benchmarking and conformance runs additionally need
Go 1.26.3 to build the pinned oracle (`pwsh ./eng/bootstrap-oracle.ps1`, `pwsh ./eng/benchmark.ps1`,
`pwsh ./eng/conformance.ps1`); the oracle scripts currently target Windows x64. Build and test
work on Windows, Linux and macOS.

## Repository layout

```text
src/TypeScriptCS.Core/       Compiler core: Text, Syntax, Semantic, Emit, Project, Compilation; LINQPad samples
src/TypeScriptCS.Cli/        `tscs` command-line compiler
tests/TypeScriptCS.Tests/    xUnit test suite
tools/                       Conformance runner, differential harness, diagnostic generator
benchmarks/                  Frozen manifests, configs and smoke benchmark inputs
eng/                         Verification, conformance, benchmark and oracle scripts
docs/                        Architecture notes and experiment records
assets/                      Project icon (SVG source and PNG exports)
.github/workflows/           CI and tag-driven release workflows
upstream.lock.json           Pinned upstream and oracle versions
```

## Verification model

- **Pinned oracle** — changes are compared against a fixed `microsoft/typescript-go` commit and
  TypeScript submodule recorded in `upstream.lock.json`.
- **Byte-level output gates** — emitted JavaScript, declarations and source maps must match the
  oracle byte for byte before a benchmark sample or conformance result is accepted.
- **Frozen inputs** — manifests, baselines and expected outputs are immutable; differences caused
  by historical baseline files are retained and reported separately from candidate failures.
- **No copied compiler code** — the implementation is authored in this repository; existing C#
  ports may be studied for ideas but their compiler code is not copied.

## Known limitations

- This is an early preview, not a complete replacement for `tsc`: watch mode, incremental/build
  mode, language-service/LSP features and full compiler-API compatibility are not implemented.
- Audit coverage is partial: the 167-entry ledger has 3 confirmed blockers and 114 confirmed
  should-fix entries, the full official 12,444-case corpus is not exhausted, formal r3-r6
  real-project reruns are still required, and the r6 exploratory batch is 0/4. See
  [`feature-audit-status.md`](docs/research/feature-audit-status.md).
- Emit is tested on frozen real projects, but broad ecosystem compatibility is not yet proven.
- The final `v0.4.0` candidate remains slower than `74cf97b` on `medium` (+2.05%), `declarations`
  (+3.45%) and `huge-file` (+6.95%) by bidirectional geometric mean; the performance hold remains
  open, and synthetic workload results are not general compiler claims.
- The compiler tracks its pinned upstream snapshot, not the latest TypeScript nightly features.
- NuGet packages are preview releases distributed as GitHub Release assets and mirrored to the
  project's internal ProGet test feed, not nuget.org; their public API is not yet stable.

## Contributing and security

See [CONTRIBUTING.md](CONTRIBUTING.md) for build/test requirements, verification rules and pull
request expectations, and [SECURITY.md](SECURITY.md) for private vulnerability reporting. Please do
not open public issues containing security-sensitive details.

## License

Apache License 2.0 — see [LICENSE](LICENSE). Third-party notices, including the pinned standard
library declarations and icon font attribution, are in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
tsc# (`tscs`) is an independent project and is not affiliated with, sponsored by, or endorsed by
Microsoft. TypeScript and Microsoft are trademarks of Microsoft Corporation.
