# Experiment 0012: scanner hot-path fast paths

Date: 2026-12-23 (Asia/Shanghai)

## Question

Can the `Scanner.ScanToken` hot path drop a measurable fraction of per-token work on
representative ASCII, Unicode, realistic TypeScript, TSX, and JSX-text inputs without
changing any token kind, span, flag, or diagnostic?

## Inputs and environment

- Base commit for the clean comparison: `1821f0b33c47b67c29edf673742b66c1aa5c85e2`.
  The shared checkout continued receiving unrelated `Emit`, `Semantic`, and `Parser` changes
  during this experiment, so clean `git archive` snapshots were used for paired timing,
  tests, and gates. Candidate snapshot = base plus only the scoped `Scanner.cs` and new test
  file below.
- Machine/toolchain: .NET SDK 11.0.101, .NET runtime 11.0.1, `win-x64`, AMD Ryzen 7 5800X
  (8 cores / 16 logical processors), Windows 11 10.0.26200, 128 GiB RAM.
- Baseline CoreCLR DLL SHA-256:
  `5B00D839BAAC8E98F325398A397E90EA53618C369AC75ADA99ABA07BDC13FB08`.
- Candidate CoreCLR DLL SHA-256:
  `E95AC512ABF226029B7DFAAAF20315449A304B202D6C78CED3924236548FA959`.
- Candidate Native AOT executable: `10,622,464` bytes, SHA-256
  `221881B3E96DC3F5466DB039204946DBB9F401E4C3BE5EE810C7F28F390AFE15`.
- Pinned oracle: `89d5d5b2849a0db0957065889ca58536fa6d2e4a` (`tsgo 7.1.0-dev`), SHA-256
  `28FF1FEF62635E80A4F9FBDDFFDBE90904F703DB3447215F137BCDD9710936E5`.

Raw local artifacts (all outside the shared checkout):

- `C:\Users\sdfly\scratch\tsc-cs-0012-scanner\probe\Program.cs` (microbenchmark)
- `C:\Users\sdfly\scratch\tsc-cs-0012-scanner\pairs-final-fixedjit\*.json` (raw batches)
- `C:\Users\sdfly\scratch\tsc-cs-0012-scanner\diff\final-base.txt` and `final-cand.txt`
- `C:\Users\sdfly\scratch\tsc-cs-0012-scanner\artifacts\benchmarks\0012-final-aot\summary.json`
- `C:\Users\sdfly\scratch\tsc-cs-0012-scanner\artifacts\conformance\0012-gate\gate.json`
- `C:\Users\sdfly\scratch\tsc-cs-0012-scanner\artifacts\conformance\0012-shared-gate\gate.json`

## Changes made

- `src/TypeScriptCS.Core/Syntax/Scanner.cs`
  - Replaced repeated `ReadOnlySpan<byte>.StartsWith` calls in compound-operator dispatch
    with one `Peek(1)` classification and direct `Peek(2)` checks, preserving longest-match
    precedence and the special `?.` versus `?.0` split.
  - Simplified `NextToken`'s bounds check and made ASCII non-comment/non-whitespace bytes
    exit `SkipTrivia` before the BOM/U+2028/U+2029/SpaceSeparator checks.
  - Removed redundant identifier-start classification in `ScanIdentifierCharacters` because
    every caller already established a start byte. Made keyword confirmation inline the same
    length/prefix-key decision and compare only the suffix after byte four.
  - Added high bits in the existing 256-byte ASCII classification table for string and
    template stop bytes. `ScanString` and `ScanTemplateLiteral` now skip ordinary bytes with
    one table test while keeping quote/backtick checks first so short ASCII literals do not
    pay an extra lookup on their closing delimiter.
  - Vectorized block-comment close search with `IndexOf("*/"u8)` plus a line-break scan, and
    single-line-comment termination with `IndexOfAny('\r', '\n', 0xE2)` while retaining the
    exact U+2028/U+2029 validation and unterminated-block diagnostic.
  - Added an ASCII path to `ScanJsxTokenCore` before the existing rune decoder. ASCII
    whitespace, line feeds, `<`/`{` stops, and `>`/`}` diagnostics keep the existing state
    machine; all non-ASCII and malformed bytes still use `DecodeRuneAt` and its one-byte
    invalid-input fallback.
- `tests/TypeScriptCS.Tests/ScannerPerformanceWaveTests.cs` (new, 5 tests)
  - Operator longest-match and near-miss probes, trivia/BOM/comment boundaries, string and
    template escapes plus numeric separators, Unicode identifiers with malformed UTF-8/WTF-8
    rejection, and JSX text/identifier/attribute behavior.
- `docs/history/experiments/0012-scanner-hotpaths.md` (this record).

## Microbenchmark methodology

The focused probe scans each source repeatedly through the public scanner API, constructing a
`DiagnosticBag` and `Scanner` once per pass and consuming every token field. Templates use the
same close-brace `ReScanTemplateToken` flow as the parser; TSX uses tag/text/expression scanning;
the JSX-text workload calls `ScanJsxToken` directly over one long text region. The probe warms
each process for at least 900 ms (minimum 3 passes), then runs 17 measured batches. Passes per
batch target about 6 MB of source bytes, clamped to 1–24 passes. `ns/token` and `ns/pass` are
medians across the 17 batches; allocation is mean bytes/pass from
`GC.GetAllocatedBytesForCurrentThread`.

| Workload | Source | Bytes | Tokens/pass | Passes/batch |
| --- | --- | ---: | ---: | ---: |
| `checker-ts` | Pinned TypeScript `checker.ts`, template-aware `NextToken` | 3,151,782 | 348,936 | 1 |
| `huge-file` | 16,384-line generated Unicode string fixture | 1,616,180 | 393,217 | 3 |
| `ascii-ts` | Dense ASCII keywords, identifiers, operators, comments, numbers, strings | 576,254 | 144,385 | 10 |
| `unicode-ts` | Unicode identifiers/literals/escapes, BOM, U+2028, comments | 319,570 | 38,401 | 18 |
| `tsx-scan` | TSX tags, attributes, expressions, comments, and Unicode text | 300,836 | 76,033 | 19 |
| `jsx-text` | Long ASCII/Unicode/entity `ScanJsxToken` text region | 826,282 | 2 | 7 |

To make token mixes comparable, every observation ran in a fresh process with full JIT and no
dynamic PGO: `DOTNET_TieredCompilation=0` and `DOTNET_TieredPGO=0`. Baseline and candidate
processes alternated order across rounds. Other agents intermittently built or ran conformance
on the shared machine, which produced obvious whole-run slowdowns in some pairs. The primary
subset below keeps pairs where both observations had within-run `p90/p10 <= 1.30`; all raw
pairs are still listed. The clean-subset delta is the median of paired percentage changes.

## Results

Primary (low-dispersion paired subset; lower is better):

| Workload | Clean pairs | Before ns/token | After ns/token | Paired median delta | Before ns/pass | After ns/pass | B/pass before → after |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `checker-ts` | 6/10 | 23.68 | 20.86 | -11.79% | 8,263,850 | 7,280,450 | 1,728 → 1,728 |
| `huge-file` | 6/10 | 15.51 | 13.17 | -14.31% | 6,098,067 | 5,176,867 | 136 → 136 |
| `ascii-ts` | 7/10 | 15.61 | 13.95 | -9.33% | 2,254,520 | 2,013,580 | 136 → 136 |
| `unicode-ts` | 8/10 | 29.01 | 25.30 | -12.78% | 1,114,122 | 971,475 | 136 → 136 |
| `tsx-scan` | 4/5 | 15.31 | 12.29 | -19.79% | 1,163,771 | 934,276 | 136 → 136 |
| `jsx-text` | 5/5 | 2,016,364* | 767,700* | -61.74% | 4,032,729 | 1,535,400 | 136 → 136 |

`*` `jsx-text` produces only two tokens per pass (text plus EOF), so its `ns/token` column
is really per-pass time; use `ns/pass` for that row. Allocations were unchanged exactly: the
136 B/pass baseline is the `DiagnosticBag`, `Scanner`, and harness bookkeeping, while
`checker-ts` adds 1,592 B for its nine pre-existing diagnostics.

`Paired median delta` is the median of the per-round candidate/baseline ratios. The before
and after columns are separate medians across the clean observations, so the ratio of those
medians can differ slightly from the paired median delta.

Using all pairs without dispersion filtering gives median paired deltas of -11.79%
(`checker-ts`), -13.51% (`huge-file`), -10.69% (`ascii-ts`), -12.23% (`unicode-ts`),
-19.78% (`tsx-scan`), and -61.74% (`jsx-text`), so the direction does not depend on the filter.

Raw per-pair medians (`ns/token`; `jsx-text` is `ns/pass`):

| Workload | Round | Before | After | Delta | Included |
| --- | ---: | ---: | ---: | ---: | --- |
| `checker-ts` | 1 | 23.30 | 21.27 | -8.72% | yes |
| `checker-ts` | 2 | 34.90 | 36.83 | +5.55% | no |
| `checker-ts` | 3 | 23.79 | 20.87 | -12.25% | yes |
| `checker-ts` | 4 | 23.74 | 20.83 | -12.27% | yes |
| `checker-ts` | 5 | 23.89 | 21.08 | -11.77% | yes |
| `checker-ts` | 6 | 23.47 | 20.69 | -11.82% | yes |
| `checker-ts` | 7 | 38.66 | 21.44 | -44.52% | no |
| `checker-ts` | 8 | 23.63 | 20.86 | -11.72% | yes |
| `checker-ts` | 9 | 39.25 | 23.43 | -40.30% | no |
| `checker-ts` | 10 | 24.25 | 39.30 | +62.08% | no |
| `huge-file` | 1 | 15.84 | 25.71 | +62.28% | no |
| `huge-file` | 2 | 16.08 | 21.21 | +31.94% | no |
| `huge-file` | 3 | 15.51 | 13.42 | -13.53% | yes |
| `huge-file` | 4 | 15.59 | 13.12 | -15.79% | yes |
| `huge-file` | 5 | 15.58 | 13.40 | -13.98% | yes |
| `huge-file` | 6 | 15.24 | 13.19 | -13.49% | yes |
| `huge-file` | 7 | 15.35 | 13.10 | -14.64% | yes |
| `huge-file` | 8 | 15.65 | 24.71 | +57.94% | no |
| `huge-file` | 9 | 16.26 | 23.29 | +43.25% | no |
| `huge-file` | 10 | 15.50 | 13.14 | -15.21% | yes |
| `ascii-ts` | 1 | 15.61 | 13.95 | -10.69% | yes |
| `ascii-ts` | 2 | 15.42 | 13.52 | -12.35% | yes |
| `ascii-ts` | 3 | 15.18 | 13.55 | -10.69% | yes |
| `ascii-ts` | 4 | 15.88 | 30.02 | +89.03% | no |
| `ascii-ts` | 5 | 15.46 | 14.26 | -7.78% | yes |
| `ascii-ts` | 6 | 15.23 | 13.81 | -9.33% | yes |
| `ascii-ts` | 7 | 15.91 | 15.10 | -5.04% | yes |
| `ascii-ts` | 8 | 16.06 | 14.07 | -12.37% | no |
| `ascii-ts` | 9 | 15.88 | 13.73 | -13.54% | yes |
| `ascii-ts` | 10 | 17.84 | 14.03 | -21.36% | no |
| `unicode-ts` | 1 | 29.08 | 25.73 | -11.50% | yes |
| `unicode-ts` | 2 | 28.95 | 24.84 | -14.19% | yes |
| `unicode-ts` | 3 | 28.55 | 25.15 | -11.91% | yes |
| `unicode-ts` | 4 | 29.22 | 51.32 | +75.64% | no |
| `unicode-ts` | 5 | 28.83 | 25.05 | -13.13% | yes |
| `unicode-ts` | 6 | 28.80 | 25.18 | -12.56% | yes |
| `unicode-ts` | 7 | 29.39 | 25.41 | -13.53% | yes |
| `unicode-ts` | 8 | 29.38 | 25.56 | -13.01% | yes |
| `unicode-ts` | 9 | 29.44 | 26.50 | -9.97% | yes |
| `unicode-ts` | 10 | 35.21 | 41.32 | +17.34% | no |
| `tsx-scan` | 1 | 15.28 | 12.19 | -20.19% | yes |
| `tsx-scan` | 2 | 15.49 | 23.25 | +50.07% | no |
| `tsx-scan` | 3 | 15.30 | 12.28 | -19.78% | yes |
| `tsx-scan` | 4 | 15.31 | 12.30 | -19.66% | yes |
| `tsx-scan` | 5 | 15.43 | 12.37 | -19.81% | yes |
| `jsx-text` | 1 | 4,046,657.14 | 1,575,771.43 | -61.06% | yes |
| `jsx-text` | 2 | 4,013,228.57 | 1,535,400.00 | -61.74% | yes |
| `jsx-text` | 3 | 4,018,085.71 | 1,535,157.14 | -61.79% | yes |
| `jsx-text` | 4 | 4,032,728.57 | 1,551,242.86 | -61.53% | yes |
| `jsx-text` | 5 | 4,048,571.43 | 1,534,814.29 | -62.09% | yes |

An exploratory iteration put the string/template stop-table test before the quote/backtick
test. That variant improved the Unicode-heavy cases but regressed the short-ASCII string case
by about 1.1%, so it was rejected; checking the closing delimiter first retained the Unicode
and `huge-file` gain without that ASCII overhead. The initial all-workloads-in-one-process
probe also showed the same direction, but was superseded because dynamic PGO and inter-workload
order made those absolute numbers less stable.

## Verification

- Differential edge corpus: `1,428` cases / `34,975` output lines / `23,638` tokens /
  `9,394` diagnostics / `2,061,616` bytes, byte-identical between pristine base and final
  candidate (`SHA-256 6EBA28EE5A815A0D70448FE73C3CE8DAD0965E0D5CE00B9D361E6C5128BBD228`).
  It covers curated operators/trivia/comments/strings/templates/numbers/identifiers/regex
  rescans/JSX APIs, malformed UTF-8 and WTF-8 sequences, plus 900 deterministic random
  `NextToken` inputs and 500 random JSX-text inputs; output included internal invalid-escape
  and unterminated flags via reflection.
- Full suite on the clean candidate snapshot (`dotnet test TypeScriptCS.slnx -c Release`):
  **423 passed, 0 failed, 0 skipped** (418 existing + 5 new tests). Once the concurrent
  `Emit`/`Parser` edits settled, the shared checkout also passed the full suite:
  **433 passed, 0 failed, 0 skipped**.
- Native AOT differential output gate (`eng/benchmark.ps1 -Warmups 1 -Samples 2`) passed
  byte-exact stdout/stderr/exit-code/emitted-file checks on all four workloads: `version`
  fingerprint `3154FDBA…5032`, `medium` `3C6DB688…6B39`, `declarations`
  `83442F6B…11B6`, and `huge-file` `0459B3A4…4E1B`. The latter two match experiment 0011's
  fingerprints unchanged. Its timings came from a contended, two-sample run and are not used
  as evidence here.
- Conformance regression gate (`eng/conformance.ps1 -Gate`) **PASS** against `wave6-85`:
  `209` configurations in scope, `179` passed, `27` retained oracle-vs-official discrepancies,
  `3` skips, `0` candidate regressions, `0` new skips, `0` missing expected cases, and `0`
  runner-integrity failures. The gate passed both on the clean candidate snapshot and again
  on the settled shared checkout using its Release CLI build.
- `git diff --check` is clean for the scoped source and test files. No commit or push was made.

## Limitations

- These are scanner-only microbenchmarks, not full compiler timings. The corpus combines one
  real 3.15 MB TypeScript file with four synthetic TypeScript/Unicode/TSX fixtures; it does
  not cover every grammar recovery path or a full application.
- Fixed full JIT (`TieredCompilation=0`, `TieredPGO=0`) removes profile/order bias and was the
  only way to get useful signal on the busy shared machine, but it does not model default
  tiered PGO or Native AOT code generation. The AOT run here establishes output identity only.
- Other agents intermittently ran builds/conformance during measurement. The `p90/p10` filter
  removes clearly disturbed pairs, and the all-pairs medians agree, but individual raw rounds
  with large positive outliers should not be read as candidate regressions without checking
  their dispersion.
- The differential corpus is strong regression evidence but is not a formal equivalence proof;
  malformed-byte coverage is sampled rather than exhaustive over all byte sequences.
- The shared checkout was concurrently modified in `Emit`, `Semantic`, and `Parser` during this
  work. The pinned-snapshot AOT output gate validates this scanner patch against a clean
  committed base; once the other changes merge, rerun the native AOT output gate on the merged
  tree as usual.
