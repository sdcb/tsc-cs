# Experiment 0002: Native AOT versus managed CoreCLR

Date: 2026-12-22

## Question

For fresh-process compiler invocations on the bootstrap workload, does managed CoreCLR with
Server GC or tiering win enough work back to justify its startup cost?

## Setup

- Same pinned Go oracle and four synthetic workloads as experiment 0001.
- Candidate code identical; frameworks/runtime identical .NET 11.0.1.
- Native AOT candidate from experiment 0001.
- Framework-dependent `win-x64` DLL executed through the `dotnet` host.
- 2 warmup pairs, 5 measured pairs, alternating order, exact output gate on every run.
- Same-executable Go noise control precedes each run; no other agent workload was launched
  on this CPU during measurement, though ordinary Windows background activity remains.

## Results

Median wall time:

| Workload | Native AOT | CoreCLR workstation | CoreCLR Server GC |
| --- | ---: | ---: | ---: |
| `version` | 20.13 ms | 53.48 ms | 73.64 ms |
| `medium` | 84.21 ms | 181.40 ms | 188.32 ms |
| `declarations` | 64.22 ms | 153.61 ms | 158.19 ms |
| `huge-file` | 161.86 ms | 381.18 ms | 357.76 ms |

Peak working set, AOT / CoreCLR workstation / Server GC:

| Workload | AOT | Workstation | Server GC |
| --- | ---: | ---: | ---: |
| `version` | 7.9 MiB | 22.0 MiB | 23.2 MiB |
| `medium` | 20.8 MiB | 37.4 MiB | 38.5 MiB |
| `declarations` | 19.9 MiB | 36.5 MiB | 35.9 MiB |
| `huge-file` | 72.6 MiB | 86.4 MiB | 90.3 MiB |

The CoreCLR workstation run's Go-vs-Go version control reached 62% p95 relative noise, so
the `version` row from that group should be treated as unstable rather than a precise
regression. AOT numbers above are from experiment 0001, not a same-process rerun; they are
used as a directional baseline until a combined three-way harness run is added.

## Conclusion

On this bootstrap compiler and these short-lived CLI workloads, Native AOT is the clear
default: it starts much faster, compiles the small/medium fixtures faster, and uses less
peak working set. Server GC recovers some throughput on the large file (381.18 to
357.76 ms) while increasing startup and memory, but does not approach AOT in this process
shape.

This does not settle long-lived LSP or large-project compilation, where a warmed tiered
CoreCLR process can amortize startup and JIT. Those modes should be evaluated separately
once the corresponding compiler surface exists. The 20 KiB DLL size is not comparable to
the standalone AOT executable because the shared runtime and BCL are external.

## Rejected route for now

Do not add CoreCLR as a second shipped default based on this result. Keep it as a measured
experiment mode for long-lived workloads.
