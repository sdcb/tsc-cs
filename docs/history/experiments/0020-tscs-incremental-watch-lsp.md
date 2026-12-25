# Experiment 0020: incremental compilation, watch, and LSP bootstrap design

Date: 2026-12-25

Status: design and boundary analysis only; no incremental or LSP code is
accepted into the main line in this wave.

## Question

The current compiler exposes a stateless full-project entry point,
Compiler.CompileProject(CompilerProject, emit). Can we add a watch loop and
an LSP diagnostic loop without risking divergence from full-compilation
results, and which reuse boundaries are safe enough to prototype next?

## Current pipeline and reuse boundary

Compiler.CompileProject runs these phases on every invocation:

1. option validation with CompilerOptionValidator;
2. module-graph construction and package/tsconfig resolution;
3. bundled-library resolution and loading;
4. ModuleBinder registration and cross-module linking;
5. per-module Checker semantic checking;
6. emit and source-map generation.

SemanticModel and the type graph retain lazy resolvers and references to
module, library, and checker instances. Reusing a SemanticModel after any
module-graph or library change would therefore require an explicit
invalidation protocol; reference-counted reuse of individual subobjects while
treating a model as independently cacheable is unsafe today.

The safe first reuse boundary is lexical: SourceText -> SourceFileSyntax and
syntax diagnostics, keyed by content hash and parser options. A cached syntax
tree is immutable with respect to later phases. Everything downstream of the
syntax tree (graph, libraries, bind, checker, emit) remains rebuilt on every
change until the differential gates described below exist.

## Proposed watch loop

Phase 0 (safe watch, no semantic cache):

- Load the project once, then watch the tsconfig chain, root files, resolved
  imports, declaration files, package.json files, and bundled-library
  fingerprints.
- Debounce filesystem events briefly and coalesce changes by path. Keep a
  polling fallback for filesystems where FileSystemWatcher is unreliable.
- On a change, invalidate the whole downstream graph, reuse only unchanged
  syntax trees by content hash, run the existing full pipeline, and compare
  the resulting diagnostics and emitted bytes with a clean full compilation
  in tests.
- Treat config, package-resolution, declaration-file, global-script, or
  library changes as full invalidation. Never suppress or truncate errors.

Phase 1 (semantic reuse, behind an experiment flag):

- Compute a stable fingerprint for options, library files, and each module's
  resolved dependency graph.
- Split checking into a shared read-only program environment and per-module
  checker work. Cache only values whose inputs are themselves fingerprinted;
  invalidate changed modules and transitive dependents. Fall back to full
  checking whenever an exported type, ambient declaration, augmentation,
  lib, option, or resolution edge changes.
- Maintain a parse/emit cache only after differential tests prove exact
  diagnostic and byte equality against a fresh Compiler.CompileProject on
  repeated edits, create/delete/rename events, config changes, and r6/curated
  projects.

## Proposed LSP bootstrap

Start with a minimal stdio JSON-RPC server rather than binding the whole
language service in one step:

- transport: Content-Length framing over stdio;
- lifecycle: initialize, initialized, shutdown, exit;
- document sync: didOpen, didChange (full text first), didSave, didClose;
- diagnostics: publishDiagnostics for every file in the last completed
  compilation snapshot, including project-level diagnostics mapped to a
  synthetic/root document when needed.

For each sync event, apply in-memory overlays to a temporary project source
map and run Phase 0 watch compilation. Publish only after the run completes;
stamp responses with a generation number so stale diagnostics cannot
overwrite newer edits. If the client stops or the project fails to load,
clear diagnostics for the affected generation and surface the load error.

Completion, hover, definition, rename, and code actions depend on reusable
semantic symbols; keep them out of the first prototype until the semantic
cache/invalidation contract is tested.

## Validation and kill criteria

- Run the same edit script twice: once through the incremental/watch API and
  once through a fresh process Compiler.CompileProject. Compare exit state,
  complete diagnostic multisets, and every emitted artifact byte-for-byte.
- Require zero differences on curated conformance, representative real
  projects, and scripts exercising rapid edits and invalidation edges.
- If a cache requires suppressing errors, skipping files, or results differ
  on any frozen gate, discard that cache rather than weakening the gate.

## Next steps

1. Implement Phase 0 syntax-tree reuse and a watch runner in an isolated
   prototype with differential tests; keep it out of main until proven.
2. Add a tiny stdio LSP shell around Phase 0 and use the fixed VSCode
   checkout as an editor-level smoke test.
3. Only then design per-module semantic invalidation and export-signature
   hashing using the existing ModuleGraph/SourceModule data structures.
