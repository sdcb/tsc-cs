# TypeScriptCS harness

`tscs-harness` has two modes:

- The default performance mode preserves the paired oracle/candidate timing, output, work-metric, and noise-control workflow.
- `robustness` runs a fixed deterministic stress corpus against both compilers and fails only on hangs, abnormal process exits, or the harness being unable to run a process.

## Robustness mode

```powershell
dotnet build tools/Harness/TypeScriptCS.Harness.csproj -c Release

tools/Harness/bin/Release/net11.0/tscs-harness.exe robustness `
  --oracle artifacts/tools/tsgo.exe `
  --candidate artifacts/publish/win-x64-aot/tsc-cs.exe `
  --profile full `
  --output artifacts/harness-robustness
```

For a managed candidate, add `--candidate-dotnet` and pass the DLL path to `--candidate`.

Options:

| Option | Default | Meaning |
| --- | --- | --- |
| `--profile <sample\|full>` | `full` | `sample` selects 16 representative cases; `full` runs all 27. |
| `--seed <n>` | `20261225` (`0x01352969`) | Decimal or `0x` unsigned 32-bit corpus seed. |
| `--timeout-ms <n>` | `10000` | Per-process wall-clock limit. |
| `--max-runtime-ms <n>` | `60000` | Overall run budget; `0` disables it. |
| `--filter <re>` | `.*` | Case-ID regular expression. |
| `--output <dir>` | `artifacts/harness-robustness` | Generated corpus and `robustness.json` directory. |
| `--candidate-dotnet` | off | Launch the candidate with `dotnet`. |

Each case is regenerated in memory, hashed, and written identically to
`<output>/cases/<case-id>/oracle/` and `<output>/cases/<case-id>/candidate/`. No large fixtures are checked in. Both processes run with `--project . --noEmit --pretty false`.

## Corpus

The default full profile covers seven categories:

| Category | Coverage |
| --- | --- |
| `malformed-utf8` | NUL/C0/DEL bytes, overlong/lone-continuation/truncated sequences, encoded surrogates, mixed BOM, TS and TSX byte damage, seed-driven raw bytes. |
| `deep-nesting` | 2,048 parentheses, 1,024 `keyof` plus 512 `readonly` and 512 `unique` operators, a 1,024-level union chain, 512 arrow types, 512 JSX elements, 4,096-term additive and 2,048-term logical binary chains. |
| `long-tokens` | 65,536-character identifier, 1 MiB escape-heavy string, 1 MiB block comment plus 256 KiB line comment. |
| `limits` | 2,048 malformed declarations that produce a diagnostic storm. |
| `large-input` | 8,192 generated top-level declarations. |
| `module-graph` | 128-module import chain and 192-module layered diamond graph. |
| `token-soup` | Seven seed-driven TS/TSX token soups from 128 to 4,096 tokens. |

The corpus is deterministic. Each case seed is derived from the root seed and a fixed salt; token soup and random-byte generation use an explicit xorshift32 generator. `robustness.json` records the root seed, each case's derived seed, file sizes/SHA-256 hashes, each case fingerprint, and the aggregate corpus fingerprint. Re-running the same profile, filter, and seed yields the same aggregate fingerprint.

## Pass/fail and output handling

- Normal compiler exits `0` through `127` pass, including diagnostic exit codes `1` and `2`.
- A timeout, negative exit code (Windows exception/access-violation codes such as `-1073741819` and `-532462766`), or exit code at least `128` (signal-style termination) fails the case.
- Process start failures and runs skipped because `--max-runtime-ms` was exhausted also fail the run because validation is incomplete.
- Oracle and candidate exit codes, wall times, and diagnostic counts are reported independently. Diagnostics are counted from standard TypeScript `error|warning|message TS<code>:` lines on stdout and stderr; exact diagnostic equality is intentionally not required for broken inputs.
- Compiler output is consumed concurrently and never buffered without a bound. Diagnostic classification retains at most 4,096 characters of each line prefix, and failure previews retain at most 2,048 characters from each end of stdout/stderr. Huge compiler output therefore cannot deadlock the pipe or grow memory without bound.

`robustness.json` contains the selected profile and seed, binary hashes, machine metadata, aggregate totals, and per-case/per-backend results (`outcome`, `exitCode`, `wallTimeMs`, diagnostic counts, and bounded output previews on failures). Exit status is `0` when every case passes, `1` when any case fails, and `2` for invalid arguments or harness setup errors.

The default full corpus completes in a few seconds on the reference workstation; the 10-second per-process timeout and 60-second overall budget bound pathological runs.

