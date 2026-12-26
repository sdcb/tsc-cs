# Experiment 0021: full-repository correctness audit wave

Date: 2026-12-25/26 (Asia/Shanghai)

Status: **first wave incomplete; no complete line-by-line audit claim**

## Fixed snapshot and boundaries

- Repository snapshot and final candidate base: `74cf97b` (`41ebb25` code snapshot, `v0.3.1` / `c478963` baseline).
- Pinned oracle: `microsoft/typescript-go@89d5d5b` with TypeScript submodule `5848bc5`.
- Oracle inputs, manifests, baselines, release metadata, `README.md`, `STATE.md`, tags and releases were treated as frozen and were not edited or published.

## Work performed

The wave registered all 136 authored product, correctness-tool and build/configuration files in
`docs/research/feature-audit-status.md`, exposing syntax, compilation/project, semantic,
emit, diagnostics/CLI and tooling domains in a 40-row functional matrix. Independent auditors
and verifiers produced reproducible findings and adversarial/held-out retests. The main thread
triaged findings, repaired isolated semantic, parser, module and emit roots, added regression
tests, and reran differential checks against the pinned oracle.

Major repaired roots included deferred grammar diagnostics, const-assertion operand checks,
flow-state preservation across switch/unreachable paths, JSX library-managed literal widening,
deferred generic string mapping, generic indexed-access validation, enum and alias narrowing,
namespace alias/instantiation behavior, unique-symbol binding keys, generic rest inference
through `any` variance, JSON module byte layout, declaration serialization, decorators,
parser recovery and JavaScript emission edge cases.

## Coverage statement

- File inventory: **136/136 files assigned**.
- Functional matrix: **40/40 units registered**; many were audited with findings, while the
  registry intentionally retains `in-progress`/`not-reviewed` cells where no exhaustive range
  was recorded.
- Authored compiler source at the frozen snapshot was about 98 files / 156,000+ lines.
- This wave did **not** complete line-by-line review of the full repository. Recorded audit
  reports cover selected whole files and targeted function/line ranges; the remaining files
  and functions stay in the next-wave queue.
- Residual held-out mismatches remained at the candidate freeze, including nested contextual
  callback inference and class-expression generic inference. Exploratory VSCode and several
  real-project checkouts also remained incomplete.

## Verification policy

Focused oracle/candidate differential runs were used while repairing findings. Final
correctness results (unit tests, conformance self-check/curated gate, held-out manifests,
robustness and available exploratory suites) are recorded in the companion wave log and the
generated `artifacts/` summaries. No performance claim is made by this experiment.

