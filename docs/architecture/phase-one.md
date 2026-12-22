# Phase one architecture

## Objective and rules

Phase one is an evidence-driven exploration of the C#/.NET correctness and performance
frontier. It does not set a numeric speed target. A credible conclusion must say what was
achieved, what remains, and why further progress would require a different tradeoff or
more work than is justified.

The behavioral oracle is a pinned `microsoft/typescript-go` commit and its pinned
TypeScript submodule, recorded in `upstream.lock.json`. Upstream is not updated during this
phase. The compiler source is authored in this repository; existing C# implementations are
reference reading only.

Correctness is a hard gate for every performance claim. Timing output is rejected unless
exit code, normalized diagnostics, and emitted bytes match the pinned oracle for that
workload.

## Realized structure

| Area | Current location | Responsibility |
| --- | --- | --- |
| Text | `Core/Text` | Immutable UTF-8 source bytes, byte offsets, spans, line/UTF-16 column conversion |
| Diagnostics | `Core/Diagnostics` | Shared diagnostic bag; oracle codes are retained where implemented |
| Scanning | `Core/Syntax/Scanner.cs` | Unicode identifiers, keywords, literals, trivia, comments, operators |
| Syntax | `Core/Syntax/SyntaxNodes.cs`, `Parser.cs` | Compact span-based nodes owned by one source text; recursive-descent parser |
| Semantics | `Core/Semantic` | Type symbols, value symbols, lazy structural object types, assignability and checking |
| Emit | `Core/Emit` | Deterministic LF output for JavaScript and declaration files |
| Project | `Core/Project` | JSONC config parsing, file discovery, root/output path behavior |
| Driver | `Core/Compilation`, `Cli` | Multi-file compile, diagnostics, output writes, CLI |
| Evidence | `tools/Harness` | Paired differential runs, output gates, timing and memory capture, JSON report |

Source nodes store byte spans rather than token strings. Object and interface properties
are resolved lazily so recursive declarations do not require eager expansion. The emitters
write directly to a single reusable buffer and always use LF.

The current AST still uses one managed object per node and some initial checker paths use
LINQ. Those are acceptable for the bootstrap slice and are explicit profiling candidates;
they are not the final hot-path representation.

## Upstream map

The pinned upstream has roughly 313,000 non-test Go lines across 538 files. Its relevant
production packages map to the following C# ownership areas:

| Upstream packages | C# owner | Status |
| --- | --- | --- |
| `scanner`, `ast`, `parser` | `Core/Syntax` | Partial working slice; the upstream contract is much larger (JSX, regex, full templates, exact recovery, generated node set) |
| `diagnostics`, `repr`, `locale` | `Core/Diagnostics` | Initial subset; generated upstream diagnostic catalog is planned |
| `binder`, `checker`, `evaluator`, `nodebuilder` | `Core/Semantic` | Initial structural checker; full control flow, generics, narrowing, conditional evaluation, symbols/flags are not implemented |
| `transformers`, `printer` | `Core/Emit` | Supports the covered slice; complete transform and printer equivalence is future work |
| `compiler`, `program`, `module`, `modulespecifiers`, `tsoptions`, `execute` | `Core/Project`, `Core/Compilation`, `Cli` | Basic project/config/emit path; module resolution, libs, build/watch/incremental are future work |
| `bundled` | planned `Core/Bundled` | Standard-library declarations are not embedded yet |
| `sourcemap`, `spanmap`, `outputpaths` | planned `Core/Emit` | Not implemented |
| `ls`, `lsp`, `project`, `api`, `jsonrpc`, `format`, `fswatch` | later phase | Outside the initial compiler claim |

## Build order

Work proceeds in complete ownership paths instead of isolated benchmark special cases.

1. **Syntax contract.** Complete scanner/parser fidelity and exact recovery/diagnostic
   positions; generate immutable tables from the pinned upstream metadata.
2. **Libraries, modules, and project graph.** Embed the pinned standard library set, resolve
   real imports and configs, and test project references and output layout.
3. **Binding and checker.** Port coherent checker domains with symbol/flow invariants and
   official conformance cases before adding optimization shortcuts.
4. **Transforms, printer, source maps.** Reach byte-for-byte output on the declared surface.
5. **Performance frontier.** Profile complete paths, then test storage, GC, AOT, PGO, and
   parallelism changes only against the correctness gate.

This order avoids building hacks that make one synthetic fixture pass while breaking the
real semantic architecture. Small vertical slices are useful only when each expands a
complete upstream contract rather than a fixture-specific condition.

## Hot-path direction

- UTF-8 stays as bytes through file loading, scanning, names, and output boundaries;
  materialize text only at diagnostic and external API boundaries.
- Store spans and compact indexes in the AST; the final layout should be profiled against
  parallel-array/arena storage rather than assumed from object-oriented ergonomics.
- Pool scratch collections whose lifetime is parser/checker-call scoped; never return
  retained syntax or symbol storage to a pool.
- Keep checker work independent of parsing storage so source files can be parsed in
  parallel and checker tasks can be scheduled explicitly.
- Evaluate Native AOT and CoreCLR as different products. Server GC, dynamic PGO, and tuned
  parallelism may win throughput while Native AOT wins startup, memory, and deployment.
- Treat memory and binary size as first-class output metrics. A win requiring an
  unacceptable tradeoff is a frontier result, not an automatic success.

## Stop condition

The phase does not end because one number was reached. It ends when:

- the declared surface passes correctness gates with no unexplained differences;
- profiles account for the remaining cost on startup, medium, large, and held-out work;
- the major structural options have been tried as coherent experiments, including negative
  results;
- further gains require materially worse memory, complexity, compatibility, or return on
  effort;
- an independent verification path confirms the published measurements and outputs.

The final result may show parity, a lead, or a remaining gap. Each is acceptable if the
evidence explains it.
