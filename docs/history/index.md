# tsc# (tscs) history and documentation map

This is the chronological entry point for tsc# (`tscs`) work records. It is intended for
people and AI agents who want to understand what happened in what order and which document
to read next.

- **Current state:** [`README.md`](../../README.md) and [`STATE.md`](../../STATE.md)
- **Current remaining gaps:** [`feature-audit-status.md`](../research/feature-audit-status.md)
- **Latest wave record:** [`Experiment 0021`](experiments/0021-full-repository-correctness-audit-wave.md)
- **Contributor / agent rules:** [`AGENTS.md`](../../AGENTS.md)

Hourly checkpoint reports were delivered as session messages and are not committed as
separate files. Committed history consists of numbered experiment records, three wave logs,
architecture decisions, and research notes. Experiment numbers are chronological; all dates
are Asia/Shanghai.

## Timeline at a glance

| Order | Date | Phase | Primary records | Outcome |
| ---: | --- | --- | --- | --- |
| 1 | 2026-12-22 → 12-23 | Phase 1 overnight: first executable compiler slice | [Overnight log 2026-12-22](logs/20261222-overnight-goal.md); [Experiments 0001–0004](experiments/0001-first-slice.md) | First real compile path passing byte-level output gates; Native AOT chosen over CoreCLR; first curated conformance wave |
| 2 | 2026-12-23 | Six-hour continuation: conformance expansion and hot-path work | [Six-hour log 2026-12-23](logs/20261223-six-hour-continuation.md); [Experiments 0005–0012](experiments/0005-official-conformance-wave2.md) | Curated conformance grew to 209 configurations; regression gate introduced; parser/scanner and Text/StringUtil hot paths optimized |
| 3 | 2026-12-24 00:00–09:00 | TypeScript-Go alignment overnight wave and clean acceptance | [Alignment inventory 2026-12-24](../architecture/tsgo-alignment-20261224.md); [Experiments 0013–0014](experiments/0013-overnight-alignment-rejections.md) | Staged semantic alignment with rejected experiments recorded; clean acceptance snapshot [`9caa13a`](https://github.com/sdcb/tscs/commit/9caa13a) and v0.1.0 release preparation |
| 4 | 2026-12-24 afternoon–20:17 | v0.1.0 post-release correctness and performance wave | [Experiment 0015](experiments/0015-official-heldout-v6-and-performance-wave.md); [Experiment 0016](experiments/0016-v010-postrelease-correctness-wave.md); [Remaining gaps](../research/remaining-gaps-20261224.md) | Held-out v1–v6 reached 336/336 executed candidate-clean; 11 real projects pass check; 520 emitted files byte-identical; Native AOT `medium` 1.129× and `declarations` 1.104× Go |
| 5 | 2026-12-24 evening → 12-25 09:00 | tscs 11-hour correctness, verification, and Rust/Go parity wave | [Experiment 0017](experiments/0017-tscs-overnight-correctness-verification-and-performance.md); [Overnight log 2026-12-25](logs/20261225-nightly-tscs-goal.md) | 2,096 tests; held-out v1–v8 522/522 executed candidate-clean; 16/16 real projects check PASS; 1,242 emitted files byte-identical; robustness 432/432 across 16 seeds; AOT `version` 0.952×, `medium` 1.203×, `declarations` 1.156×, `huge-file` 0.634× Go; exploratory re-sample exposed 25/91 candidate mismatches |
| 6 | 2026-12-25 | Structural performance sprint and quiet-host four-tool comparison | [Experiment 0018](experiments/0018-tscs-structural-performance-sprint.md) | 2,122 tests; all frozen gates unchanged and passing; final `v0.3.0`→`73f5ca6` wall improved ~33% medium, ~39–41% declarations, ~41–42% huge-file on 3800X; final tscs beats Go default on all four gated workloads and reaches Rust default territory on medium/declarations |
| 7 | 2026-12-25 | Correctness-first expansion against pinned oracle, held-out, robustness, VSCode and real-project batches | [Experiment 0019](experiments/0019-tscs-correctness-wave.md); [Experiment 0020](experiments/0020-tscs-incremental-watch-lsp.md); [Wave log](logs/20261225-correctness-goal.md) | 2,413 tests; curated 179/27/3 PASS with 0 candidate regressions; held-out v1–v8 484/38/113 with 0 candidate mismatches; robustness 432/432; VSCode subset 5/5 exact; r6 Vue 33 extras and Hono 90 s timeout remain exploratory |
| 8 | 2026-12-25/26 | Full-repository first-wave correctness audit against frozen `74cf97b` | [Experiment 0021](experiments/0021-full-repository-correctness-audit-wave.md); [Wave log](logs/20261226-correctness-audit-goal.md); [Audit matrix](../research/feature-audit-status.md) | 136/136 files registered and 40 functional units mapped; broad targeted fixes and independent findings; full line-by-line audit remains incomplete and is tracked as the next wave |

The public `v0.1.0` release itself (repository rename/open-source preparation, README,
CONTRIBUTING, SECURITY, icon, package metadata and tag-driven release workflow) is documented
in the repository root and [`STATE.md`](../../STATE.md), not as a numbered experiment.
The public `v0.2.0` release (`dd18e6e`, 2026-12-24) packaged the wave 0016 snapshot and
introduced the tsc# / `tscs` branding; its assets retain the historical `tsc-cs` names.
The public `v0.3.0` release packages the wave 0017 snapshot (`e19b8cf`) and moves release
archives, executables and the .NET tool command to `tscs` while keeping the package IDs
unchanged.
The public `v0.3.1` release packages the wave 0018 performance snapshot (`73f5ca6`) and keeps
the `tscs` naming and package IDs unchanged.
The public `v0.4.0` pre-release milestone packages the audit wave snapshot (`a7508c5`), adds
the six P0 LINQPad samples and package checks, and explicitly records the remaining blockers,
partial audit coverage and declarations/huge-file performance hold in its release notes.

## Experiment records (chronological)

| # | Record | Date | Status | One-line result |
| ---: | --- | --- | --- | --- |
| 0001 | [Experiment 0001: first executable slice](experiments/0001-first-slice.md) | 2026-12-22 | Historical | First compiler slice passes all four output-gated workloads; AOT binary 7.16 MiB vs Go 28.10 MiB |
| 0002 | [Experiment 0002: Native AOT versus managed CoreCLR](experiments/0002-runtime-modes.md) | 2026-12-22 | Historical (decision) | Native AOT materially faster and lower-memory than both CoreCLR modes; AOT chosen for the CLI |
| 0003 | [Experiment 0003: emission buffer pre-sizing](experiments/0003-emitter-buffer-profile.md) | 2026-12-22 | Historical | Profile-driven output-buffer pre-sizing; timing directional under noise, peak working set monitored |
| 0004 | [Experiment 0004: curated official conformance — wave 1](experiments/0004-official-conformance-wave1.md) | 2026-12-22 | Historical | Initial curated conformance run and first syntax/module/checker/emit integration wave |
| 0005 | [Experiment 0005: curated official conformance — wave 2](experiments/0005-official-conformance-wave2.md) | 2026-12-22/23 | Historical | Expanded manifest; retained oracle-vs-historical-baseline discrepancies explicitly |
| 0006 | [Experiment 0006: curated official conformance — wave 3](experiments/0006-official-conformance-wave3.md) | 2026-12-23 | Historical | 83 executed: 69 passed / 14 failed / 4 skipped; 24 newly fixed, zero regressions |
| 0007 | [Experiment 0007: curated candidate-oracle parity](experiments/0007-official-conformance-wave4.md) | 2026-12-23 | Historical | 83/83 executed configurations match pinned oracle; 9 failures retained as baseline-only |
| 0008 | [Experiment 0008: wave-5 conformance expansion](experiments/0008-official-conformance-wave5.md) | 2026-12-23 | Historical | Curated set grows to 159 sources / 209 configurations; regression gate and scope boundary documented |
| 0009 | [Experiment 0009: compact scanner/parser wave](experiments/0009-syntax-performance-wave4.md) | 2026-12-23 | Historical | AOT declarations −8.1%, huge-file −8.7%; parser allocations reduced |
| 0010 | [Experiment 0010: final overnight expanded conformance checkpoint](experiments/0010-official-conformance-final-expanded.md) | 2026-12-23 | Historical | Expanded run exposes 206 executed configurations and distribution-shift gaps while old cohort stays clean |
| 0011 | [Experiment 0011: Text and StringUtil hot-path fast paths](experiments/0011-text-stringutil-hotpaths.md) | 2026-12-23 | Historical | Codec microbenchmarks 30–91% faster with fewer allocations; output fingerprint unchanged |
| 0012 | [Experiment 0012: scanner hot-path fast paths](experiments/0012-scanner-hotpaths.md) | 2026-12-23 | Historical | Scanner dispatch gains 9–20% per token (JSX text ~62%) with unchanged allocations |
| 0013 | [Experiment 0013: overnight alignment experiments and rejections](experiments/0013-overnight-alignment-rejections.md) | 2026-12-24 | Historical (rejections) | Broad polymorphic-`this` relaxation and all-arrow inference rejected; narrower fixes accepted |
| 0014 | [Experiment 0014: overload relation alignment and existing-test boundary](experiments/0014-overload-relation-existing-test-conflict.md) | 2026-12-24 | Historical (rejections) | Overload-relation alignment accepted for object/intersection cases; wider rule rejected at existing-test boundary |
| 0015 | [Experiment 0015: held-out v6 and performance parity wave](experiments/0015-official-heldout-v6-and-performance-wave.md) | 2026-12-24 | Historical snapshot | New held-out v6; 1,564 tests; AOT `medium` 1.129× / `declarations` 1.104× / `huge-file` 0.596× Go; CoreCLR slower |
| 0016 | [Experiment 0016: v0.1.0 post-release correctness wave and performance probes](experiments/0016-v010-postrelease-correctness-wave.md) | 2026-12-24 | Historical snapshot | 1,583 tests; held-out v1–v6 336/336 executed candidate-clean; 11 real projects check PASS; floating-ui emit 97/97 but 65 extra check diagnostics; AOT `version` 0.951×, `medium` 1.129×, `declarations` 1.104×, `huge-file` 0.644× Go |
| 0017 | [Experiment 0017: tscs 11-hour correctness, verification and performance wave](experiments/0017-tscs-overnight-correctness-verification-and-performance.md) | 2026-12-24/25 | Historical snapshot | 2,096 tests; held-out v1–v8 522/522 executed candidate-clean; 16 real projects check PASS and 1,242 emitted files byte-identical; robustness 432/432 across 16 seeds; AOT `version` 0.952×, `medium` 1.203×, `declarations` 1.156×, `huge-file` 0.634× Go; exploratory re-sample exposed 25/91 candidate mismatches |
| 0018 | [Experiment 0018: tscs structural performance sprint](experiments/0018-tscs-structural-performance-sprint.md) | 2026-12-25 | Historical | 2,122 tests; frozen gates unchanged and passing; quiet 3800X A/B `0.669× / 0.610× / 0.577×` vs `v0.3.0` (medium/declarations/huge-file); final vs Go `0.936× / 0.749× / 0.643× / 0.344×`; four-tool run PASS, 252 samples |
| 0019 | [Experiment 0019: tscs correctness-first wave](experiments/0019-tscs-correctness-wave.md) | 2026-12-25 | Historical | 63 commits after `v0.3.1`; 2,413 tests; curated 179/27/3 PASS; held-out v1–v8 0 candidate mismatches; robustness 432/432; VSCode subset 5/5; core real-project checks green; r6 Vue/Hono residual recorded |
| 0020 | [Experiment 0020: incremental, watch, and LSP bootstrap design](experiments/0020-tscs-incremental-watch-lsp.md) | 2026-12-25 | Design only | Syntax-tree reuse boundary, invalidation model, LSP diagnostics loop, differential validation, and kill criteria; no incremental/LSP code merged |
| 0021 | [Experiment 0021: full-repository correctness audit wave](experiments/0021-full-repository-correctness-audit-wave.md) | 2026-12-25/26 | **Latest** — final freeze verified; `v0.4.0` published as a preview milestone | Final AOT `a7508c5` (SHA-256 `9C771191…943B`): xUnit 2,902/2,902, curated 179/27/3 PASS, held-out v1–v9 574/39/127 with 0 candidate mismatches, robustness 432/432, VSCode 5/5, real projects 4/4; 3800X declarations 1.049×/1.039×, huge-file 1.041×/1.049×; 167-entry ledger, open blockers, partial coverage and performance hold documented in `v0.4.0` preview notes |

## Wave logs

| Record | Date | What it covers |
| --- | --- | --- |
| [Overnight implementation log — 2026-12-22](logs/20261222-overnight-goal.md) | 2026-12-22/23 | First eight-hour continuously verified implementation and optimization session |
| [Six-hour continuation — 2026-12-23](logs/20261223-six-hour-continuation.md) | 2026-12-23 | Continuation after provider gateway recovery; source maps, modules, JSX and semantic work |
| [tscs 11-hour overnight wave — 2026-12-24/25](logs/20261225-nightly-tscs-goal.md) | 2026-12-24/25 | Frozen v7/v8 and real-project r5 coverage, harness upgrades, real-project correctness closure, subagent record, final verification and four-tool performance position |
| [Structural performance sprint — 2026-12-25](logs/20261225-performance-sprint.md) | 2026-12-25 | Profile-guided sprint, subagent dispositions, 3800X quiet-host benchmark migration, sequential emit-write follow-up, final gates and evidence index |
| [Correctness-first goal — 2026-12-25](logs/20261225-correctness-goal.md) | 2026-12-25 | Hourly checkpoints, subagent ledger, real-project/VSCode coverage, rejected probes, final frozen gates and residual gaps |
| [Full-repository correctness audit goal — 2026-12-25/26](logs/20261226-correctness-audit-goal.md) | 2026-12-25/26 | First wave plus continuation recovery commits, AOT/managed provenance reconciliation, 3800X A/B isolation, gate evidence, audit coverage and remaining queues |

## Architecture and decisions

| Record | Date | Status | What it covers |
| --- | --- | --- | --- |
| [Phase one architecture](../architecture/phase-one.md) | 2026-12-22 | Reference | Phase-one objective, oracle rules and architecture |
| [Text representation decision](../architecture/text-model-decision.md) | 2026-12-22 | Accepted decision | UTF-8 storage with explicit UTF-16 semantics and position mapping |
| [TypeScript-Go alignment gap inventory](../architecture/tsgo-alignment-20261224.md) | 2026-12-24 | Historical snapshot | First-hour architecture audit and staged alignment domains for the 09:00 wave |

## Research and reference notes

| Record | Date | Status | What it covers |
| --- | --- | --- | --- |
| [Differential benchmark design](../research/benchmark-design.md) | 2026-12-22 | Reference | Paired verifier-first benchmark protocol, output gates and noise controls |
| [Manifest-driven conformance runner](../research/conformance-runner.md) | 2026-12-23 | Historical snapshot | Curated conformance runner design, baselines and scope limits |
| [Conformance regression gate](../research/conformance-regression-gate.md) | 2026-12-23 | Historical snapshot | Normalized-outcome regression gate against pinned baselines |
| [Wave-2 checker gap map](../research/checker-gap-map.md) | 2026-12-23 | Historical snapshot | Analysis of the 70 failing wave-2 curated configurations |
| [Extra conformance probes](../research/extra-probes.md) | 2026-12-23 | Historical snapshot | Exploratory probes beyond the pinned wave-6 manifest; frozen manifest unchanged |
| [Remaining coverage and performance gaps](../research/remaining-gaps-20261224.md) | 2026-12-24 | Historical snapshot | Reproducible remaining gaps after wave 0016; superseded by [Experiment 0017](experiments/0017-tscs-overnight-correctness-verification-and-performance.md) |
| [Remaining correctness and performance gaps](../research/remaining-gaps-20261225.md) | 2026-12-25 | Historical snapshot (superseded by [Experiment 0021](experiments/0021-full-repository-correctness-audit-wave.md)) | Frozen-gate baseline, 25-config exploratory held-out mismatch clusters, object-literal probe gaps, and profile-guided next performance experiments |

## Recommended reading paths

- **Quick overview:** [`README.md`](../../README.md) → [`STATE.md`](../../STATE.md) → [`Experiment 0021`](experiments/0021-full-repository-correctness-audit-wave.md)
- **Next-wave backlog:** [`feature-audit-status.md`](../research/feature-audit-status.md)
- **How the project evolved:** follow the timeline table from order 1 to 5, then read experiments in numeric order.
- **Methodology and verification model:** [`phase-one.md`](../architecture/phase-one.md) → [`benchmark-design.md`](../research/benchmark-design.md) → [`conformance-runner.md`](../research/conformance-runner.md) → [`conformance-regression-gate.md`](../research/conformance-regression-gate.md)
- **AI agents / contributors:** read [`AGENTS.md`](../../AGENTS.md) first, then this index and the latest gap note before editing.
