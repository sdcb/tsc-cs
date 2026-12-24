# Contributing to tsc# (tscs)

Thanks for your interest in tsc# (`tscs`). The project is an early-stage, independent C#
implementation of the TypeScript compiler. Contributions that improve correctness, real-world
coverage, performance, robustness or documentation are welcome.

## Ground rules

1. **The pinned oracle is the behavioral reference.** `upstream.lock.json` records the
   `microsoft/typescript-go` commit and TypeScript submodule used for comparison. Do not silently
   update the pin or weaken expected results to make a change pass.
2. **Never edit test oracles to force green.** Frozen manifests, baselines, expected outputs and
   conformance fixtures must not be modified to hide a failure. Historical oracle-vs-baseline
   differences stay visible and are reported separately from candidate regressions.
3. **Write compiler code for this repository.** Existing C# ports may be studied for ideas, but do
   not copy compiler implementations from them. When translating a specific upstream algorithm,
   preserve provenance in a source comment.
4. **Every bug fix needs a regression test.** Add the smallest focused test under
   `tests/TypeScriptCS.Tests/` that fails before the fix and passes after it.
5. **Performance changes need correctness evidence.** Keep byte-level output gates intact and
   provide reproducible before/after measurements (including noise controls), not just a faster
   number.
6. **Do not benchmark while building or running tests.** Performance samples are recorded on a
   quiet machine, one run at a time.

## Prerequisites

- .NET SDK `11.0.101` (pinned in `global.json`; roll-forward is disabled)
- Platform Native AOT toolchain if you publish AOT: MSVC on Windows, clang on Linux, Xcode command
  line tools on macOS
- Optional, for differential conformance and benchmarking: Go `1.26.3` and Git to build the pinned
  oracle (`./eng/bootstrap-oracle.ps1`); the oracle scripts currently target Windows x64

## Build and test

```bash
dotnet build TypeScriptCS.slnx -c Release
dotnet test TypeScriptCS.slnx -c Release --blame-hang-timeout 30s
```

On Windows:

```powershell
pwsh ./eng/verify.ps1 -PublishAot
```

Packages are verified by packing and installing from a local source:

```bash
dotnet pack src/TypeScriptCS.Core/TypeScriptCS.Core.csproj -c Release -o artifacts/packages
dotnet pack src/TypeScriptCS.Cli/TypeScriptCS.Cli.csproj -c Release -o artifacts/packages
```

Run the smallest relevant test while iterating, then the full test suite before submitting a pull
request. If your change touches emit, checking, conformance or performance, also run the matching
gate scripts under `eng/` and describe the results.

## Pull requests

- Discuss larger changes (new syntax, type-system features, architecture or performance rewrites)
  in an issue first so design and verification expectations are clear.
- Keep pull requests focused and small enough to review. Separate refactors, behavior changes and
  performance work when practical.
- Describe what changed, why, and exactly which commands were run with their results.
- Do not paste unfiltered tool logs or long generated output; link or summarize the relevant
  evidence.
- Keep the working tree clean and avoid committing build outputs, benchmark artifacts or local
  paths.

## Reporting issues

Include:

- the `tsc-cs --version` output (the v0.2.0 command name) and platform/runtime identifier;
- a minimal TypeScript/`tsconfig.json` reproduction or the relevant project shape;
- expected behavior (with the pinned oracle if applicable) and actual behavior;
- whether the issue affects checking, emit, CLI behavior, packaging or performance.

Security issues should follow [SECURITY.md](SECURITY.md), not the public issue tracker.
