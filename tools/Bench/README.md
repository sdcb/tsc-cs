# Competitor benchmark runner

`eng/competitor-bench.ps1` runs the four local black-box compilers through a fixed,
interleaved schedule and writes a self-contained JSON + Markdown bundle.

The runner never downloads, builds, reads, or copies competitor source. It only
executes the selected binaries, hashes the executable files, and snapshots their
stdout, stderr, and emitted files.

## Tools and pinned identities

The default paths are relative to the repository root and all live in the ignored
`artifacts/` tree:

| Tool | Identity | Default path |
| --- | --- | --- |
| tscs | tscs AOT | `artifacts/publish/win-x64-aot/tsc-cs.exe` |
| tsgo | tsgo | `artifacts/tools/tsgo.exe` |
| tsc-rs | tsc-rs 0.9.0 | `artifacts/competitors/ts-rust-0.9.0/tsc-rs-0.9.0-win32-x64/tsc.exe` |
| tsrs | tsrs 7.1.0 | `artifacts/competitors/tsrs-7.1.0/package/tsrs.exe` |

Override any path with `-Tscs`, `-Tsgo`, `-TscRs`, or `-Tsrs`. Every bundle records
the resolved absolute path, `--version` output, byte size, pre-run SHA-256, post-run
SHA-256, and whether the binary changed during the run.

## Commands

Run the built-in helper checks (no compiler binaries required):

```powershell
pwsh -NoProfile -File eng/competitor-bench.ps1 -SelfTest
```

Run a quick function-only smoke against binaries already present in an existing
checkout (set `$main` to that checkout). This uses one warmup and one measured
sample, a relaxed quiet window, and marks the bundle as preliminary; it is not a
final performance measurement:

```powershell
$main = 'C:\path\to\tsc-cs'
pwsh -NoProfile -File eng/competitor-bench.ps1 `
  -Tscs "$main\artifacts\publish\win-x64-aot\tsc-cs.exe" `
  -Tsgo "$main\artifacts\tools\tsgo.exe" `
  -TscRs "$main\artifacts\competitors\ts-rust-0.9.0\tsc-rs-0.9.0-win32-x64\tsc.exe" `
  -Tsrs "$main\artifacts\competitors\tsrs-7.1.0\package\tsrs.exe" `
  -Workloads smoke-emit,smoke-check `
  -Warmups 1 -Samples 1 -NoiseControlPairs 1 `
  -QuietWaitMilliseconds 0 -QuietCpuPercent 100 -QuietProbeMilliseconds 50 `
  -QuietConsecutiveWindows 1 -QuietTimeoutSeconds 0 `
  -Preliminary -Label smoke
```

Run a quiet benchmark with the default smoke workloads once the binaries are in the
worktree's own `artifacts/` tree (default bundle path:
`artifacts/competitors/results/competitors-<timestamp>/`):

```powershell
pwsh -NoProfile -File eng/competitor-bench.ps1 `
  -Warmups 3 -Samples 5 -NoiseControlPairs 2 -FailIfBusy
```

The longer existing Harness workloads can be selected when their fixture templates
have already been generated (for example by `eng/benchmark.ps1`) under
`artifacts/benchmarks/latest/<workload>/oracle`:

```powershell
pwsh -NoProfile -File eng/competitor-bench.ps1 `
  -Workloads medium,declarations,huge-file `
  -Warmups 3 -Samples 5 -NoiseControlPairs 2 -FailIfBusy
```

Use `-HarnessFixtureRoot <dir>` if those fixtures live elsewhere. The runner copies
only `tsconfig.json`, optional `package.json`, and `src/` into fresh work directories;
it never modifies the frozen source fixture or manifests.

## Modes and explicit N/A

Every tool is probed black-box on the checked-in smoke fixture for `default`,
`--fast`, and `--singleThreaded` before sampling. The declared matrix is:

| Tool | default | `--fast` | `--singleThreaded` |
| --- | --- | --- | --- |
| tscs AOT | supported | N/A | N/A |
| tsgo | supported | N/A | supported |
| tsc-rs 0.9.0 | supported | supported | supported |
| tsrs 7.1.0 | supported | supported | supported |

Unsupported combinations are executed once during the probe, recorded with exit
code and rejection text, and marked `n/a` in both JSON and Markdown. They are never
silently converted into a supported run or given fabricated timings.

## Schedule, quiet wait, and noise control

For each workload, every measured round runs all supported tool/mode combinations
once in an isolated working copy. The order is rotated by the round index and
reversed on odd rounds, so all tools run under the same round conditions and no
tool always runs first. Warmup rounds use the same interleaved schedule and are not
included in summaries.

Before each round, the runner waits `-QuietWaitMilliseconds` (default 1500 ms) and
then samples machine-wide CPU utilization through Win32 `GetSystemTimes` until the
utilization is at most `-QuietCpuPercent` for `-QuietConsecutiveWindows` consecutive
windows, or `-QuietTimeoutSeconds` expires. Each round records the observed probe
values and whether the quiet window was met. `-FailIfBusy` turns a missed quiet
measured window into a failed run; otherwise it marks the bundle preliminary.

Before measured rounds, `-NoiseControlPairs` pairs (default 2) run `tsgo default`
twice back-to-back in the same cleared fixture and record median/p95/max relative
and absolute wall-time differences. Set `-NoiseControlPairs 0` to disable this
check.

## Output gate

Each workload has an explicit gate against the `tscs/default` reference observation:

- `emit` (`smoke-emit`, `medium`, `declarations`, `huge-file`): expected exit code,
  no timeout, non-empty emitted file set, and identical emitted file count plus
  SHA-256 tree digest (path + file hash for every file under `out/`).
- `check` (`smoke-check`): expected exit code, no timeout, zero emitted files, and
  identical normalized stdout and stderr digests.
- `version`: expected exit code and a non-empty `Version ...` line.

Every warmup and measured run is checked. Any mismatch fails the bundle and makes
the script exit with code 1; `bundle.json` records the failing sample and checks.

## Bundle format

The output directory contains:

- `bundle.json`: schema version, bundle id, timestamp, label/preliminary flag,
  runner SHA-256, repository HEAD/branch/dirty state, invocation/reproduce command,
  machine metadata, settings, tool provenance, black-box mode matrix with evidence,
  per-workload input digests, reference output, noise-control pairs, round quiet
  observations and orders, raw measured samples, per-combination summaries, and
  all gate failures.
- `report.md`: human-readable report with the same tool provenance, mode matrix,
  N/A reasons, output gate status, per-workload results, median/min/max/count for
  wall time, CPU time, and peak RSS, plus the reproduction command.

Peak RSS is read with Win32 `GetProcessMemoryInfo` (`PeakWorkingSetSize`) before
the process handle is released. CPU time is `Process.TotalProcessorTime`. Wall time
is measured around process lifetime with a high-resolution stopwatch. Working
copies under the bundle's `work/` directory are removed after the bundle is written
unless `-KeepWork` is passed.

## Known limits

- Process CPU, peak working set, and machine quiet probes are Windows-only.
- The checked-in smoke fixture and Harness-generated workloads are the only catalog
  entries; `tools/Bench/workloads.json` is the single place to add another pinned
  fixture without touching frozen manifests.
- Results are preliminary whenever requested (`-Preliminary`), sample counts are
  small, the quiet threshold/wait is relaxed, or a measured quiet window was missed.
- Recording tool hashes proves which binary produced a bundle; it does not make a
  noisy machine quiet or replace a final quiet-machine run.


