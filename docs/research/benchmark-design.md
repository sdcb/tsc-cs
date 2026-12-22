# Differential benchmark design

The harness lives in `tools/Harness`. It is a verifier first and a timer second.

## Paired protocol

For each workload, `tscs-harness` creates identical Go and candidate directories, then runs
both executables as fresh processes. Run order alternates on every pair. Three warmup pairs
are discarded by default and five measured pairs are retained. Each measured run starts by
removing that backend's previous `out/` directory so stale artifacts cannot satisfy a check.

Before candidate groups, the harness also runs the same Go executable against itself for
`version` and `medium`. It records median and p95 absolute/relative pair differences in
`summary.json`. These controls expose scheduler noise (for example, a one-sample probe saw
8.5% version and 16.4% medium p95 noise) and prevent small unstable gaps from being treated
as established wins.

The first run of each pair is held until its counterpart finishes. Both observations must
match on:

- process exit code;
- normalized stdout and stderr (workspace paths and the explicit version header are mapped);
- the exact relative set of files emitted under `out/`;
- the SHA-256 of every emitted file (`.tsbuildinfo` is excluded because runtime-specific
  metadata is not language output).

If any gate fails, the run stops before writing a performance summary. The harness never
updates expected output from the candidate.

## Measurements

Wall time includes process creation and waits for child exit. On Windows, peak working set
is read with `GetProcessMemoryInfo` from the still-open process handle; process CPU time is
captured from the .NET process object. Results include median, mean, min, and max plus the
candidate/oracle elapsed ratio. Values are stored in `summary.json` with machine and runtime
metadata.

The current workloads reproduce the four synthetic cases from the October 2026 public
comparison: process startup (`version`), 64 generated files (`medium`), the same project
with recursive generic declarations (`declarations`), and a 16,384-line file (`huge-file`).

## Interpretation limits

- The workloads are synthetic. They are useful for fast regression loops, not for a claim
  about a large application.
- A 20–80 ms result has substantial scheduler and antivirus variance; ratios are more
  useful than sub-millisecond differences.
- An implementation that skips compiler phases will look faster. Every reported result
  must state the implemented surface and workload coverage. The first slice is intentionally
  shallow compared with the pinned Go compiler.
- The harness runs all work serially. Do not use a machine for performance sampling while
  builds, tests, agents, or other benchmarks are active.
- Add held-out real projects, conformance suites, cold-cache measurements, and per-phase
  timings before making broader claims. Keep default-runtime and tuned-runtime results
  separate.

## Next harness work

1. Import a manifest-driven upstream conformance runner and published pass/skip ledgers.
2. Add normalization and comparison for diagnostics once exact upstream message catalogs
   are generated.
3. Add large-project and cold/warm filesystem groups without mixing them into the fast
   synthetic loop.
4. Add noise controls: reference-executable pairs, detected competing activity, paired
   bootstrap confidence intervals, and p95.
