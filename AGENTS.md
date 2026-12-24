# TypeScriptCS engineering rules

The project is an independent C# implementation of the TypeScript compiler. The pinned
`microsoft/typescript-go` checkout in `.reference/typescript-go` is the behavioral oracle
for this phase. Do not silently update it or weaken expected results to make a test pass.

- Keep oracle inputs, generated baselines, and product output under separate paths.
- Compiler code must be authored in this repository. Existing C# ports may be studied, but
  do not copy compiler implementation from them.
- Do not run builds, tests, or profiling while recording performance samples. Performance
  runs are serialized on a quiet machine.
- Preserve provenance in source comments when translating a specific upstream algorithm.
- Use `apply_patch` for source and documentation edits. Never use shell redirection to write
  source files.
- Run the smallest relevant test while iterating; run the full correctness gate before a
  performance claim.
- Record rejected experiments as well as accepted ones under `docs/history/experiments/`.
- New contributors work in disjoint paths or separate worktrees. Do not overwrite another
  contributor's changes; inspect the worktree before editing shared files.
- For the chronological history and document map, read [`docs/history/index.md`](docs/history/index.md).
