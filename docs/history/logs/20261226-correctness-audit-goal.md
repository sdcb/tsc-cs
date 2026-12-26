# Full-repository correctness audit goal — 2026-12-25/26

This log records the first-wave full-repository audit goal run against frozen `main`
`74cf97b` and pinned typescript-go `89d5d5b`. All times are Asia/Shanghai.

## Coverage and process

- The complete 136-file registry and 40-row functional matrix live in
  `docs/research/feature-audit-status.md`.
- Read-only auditors and independent verifiers produced reports under
  `artifacts/review-audit/findings/`; reproducible probes live under
  `artifacts/review-audit/repros/`.
- Findings were centralized in `artifacts/review-audit/ledger.jsonl` and triaged by root cause.
- The candidate was built repeatedly from authored C# only; frozen oracle inputs, manifests,
  baselines, release metadata, tags and releases were not modified.

## Late continuation fixes

- Deferred self-referential constraint indexed access to avoid premature `TS2536`.
- Resolved namespace import aliases before projecting members (`export import M = Z.M`).
- Matched unique-symbol computed destructuring keys to bracketed member names.
- Repaired generic rest tuple inference when the declared array constraint contains `any`.
- Retained prior wave fixes for grammar diagnostics, const assertions, switch/flow state,
  JSX attribute widening, deferred string mapping, enum/alias narrowing, JSON layout,
  declaration emit, decorators, parser recovery and module resolution.
- Added focused regression coverage in `AuditWave6RegressionTests.cs`.

## Final verification

Final candidate snapshot: `%TEMP%\tscs-candidate-final-20261226`.

- `tscs.exe` SHA-256: `6E851195597DA0B0F1658DF688C62718CEF9A9945E4CBB5FCCC09B8CC3CFF379`
- `TypeScriptCS.Core.dll` SHA-256: `B4BBCD382B404DFB8BB5611314ADF6CD43F90BD07CEC90159CC44DDA51E64635`

Serialized final gates:

- Full xUnit suite: **2,637 passed, 0 failed, 0 skipped**.
- Conformance self-check: **30/30 passed**.
- Curated gate: **179 passed / 27 retained oracle-baseline discrepancies / 3 skipped**;
  regression gate **PASS**, 0 candidate regressions, 0 new skips, 0 missing cases.
- Held-out v1–v9: **740 configurations — 572 passed / 41 failed / 127 skipped**.
  Two failures were candidate mismatches: nested contextual callback inference in v1 and
  class-expression generic inference in v4. The other 39 failures were retained
  oracle-vs-official-baseline discrepancies.
- Robustness (16 seeds, full profile): **432/432 cases passed**, **864/864 normal backend
  exits**, 0 timeouts, 0 abnormal exits.
- Late repair: inferred class-method return types now honor `if (!this.member) { this.member = ...; }`
  member-guard narrowing. This removed both `TextDocument | undefined` errors in VSCode
  `references-view`.
- VSCode subset: **3/5 raw exact**, 3 extra candidate diagnostics (`references-view` 2,
  `configuration-editing` 1).
- Available real-project checkouts (`20261223` check): **0/4 pass**. `ts-pattern` had 3 extra
  diagnostics, `type-fest` 10 extra, `fp-ts` 1 extra, and `zod` timed out at 90 s. Other
  frozen batches could not run because their checkouts are absent locally. This batch was
  rerun on the final source build with the same results.

The delivery report separates verified results from stale or unavailable snapshots. Coverage
remains partial: this run is a first wave, not a claim that the full 156,000+ line repository
was reviewed line by line.

## Continuation: 09:16–14:00 Asia/Shanghai

### Starting state and correction commits

- Continuation start was clean `4b79324`, synchronized with `origin/main`; `v0.3.1` remains
  `c478963` and the pre-audit snapshot remains `74cf97b`.
- `01e9587` restored semantic baseline behavior and `zod` termination. Root causes fixed
  there included lost generic object identity, positional reads of `ImmutableDictionary`
  type arguments, uncached variance work on recursive generic relations, missing conditional
  true-branch constraints and recursive alias reentry, plus contextual inference/default
  parameter/class-expression/`this` divergences.
- `3a149fb` stabilized generic variance and recursive conditionals (nested interface/class
  polarity, callable/constructable relation authority, recursive conditional alias slots).
  All final source-bound evidence is anchored to `3a149fb`; no source edit followed it.
- `RestoreBaselineWave0916Tests.cs` added 12 focused regression tests. xUnit finished at
  **2,649/2,649 passed**, 0 failed, 0 skipped.

### Gate provenance and final results

The first full gate artifacts were created from the framework-dependent Release build
(`tscs.exe` SHA-256 `58839103…`). The independent verifier flagged that the frozen Native
AOT (`43044E7D…`, 16,387,072 bytes) postdated those artifacts. The AOT was then rerun
serially over the complete curated, held-out v1–v9 and 16-seed robustness set into fresh
`final-aot-3a149fb-*` output paths, eliminating the provenance discrepancy.

| Gate | Frozen AOT result |
| --- | --- |
| Curated | 179 passed / 27 retained oracle-baseline discrepancies / 3 skipped; gate PASS, 0 candidate regressions, 0 new skips |
| Held-out v1–v8 | 484 passed / 38 failed / 113 skipped; 0 candidate mismatches |
| Held-out v9 exploratory | 90 passed / 1 failed / 14 skipped; 0 candidate mismatches |
| Robustness | 16 seeds: 432/432 cases passed, 864/864 normal backend exits, 0 timeouts/abnormal exits |
| VSCode subset | 5/5 raw exact, 0 missing/0 extra on frozen AOT |
| Real projects `20261223` | 4/4 semantic/diagnostic PASS on frozen AOT; raw byte exact 1/4 (three outputs differ only by CRLF) |
| Real projects r6 exploratory | 0/4 pass; `routing-controllers` stack exhaustion, `ts-essentials` +1 TS2536, `vue` +119 diagnostics, `hono` 90 s timeout |

`zod` check now exits 2 with exactly the two oracle `captureStackTrace` `TS2339`
diagnostics in roughly 11–15 s; the 90 s timeout is gone. At that checkpoint r3/r4/r5 formal
frozen-AOT evidence was missing, not counted as passes; a later 20:54 audit confirmed the 20
strict/r3/r4/r5/r6 batch checkouts exist clean in scratch batch roots, leaving only their
current-frozen-AOT rerun evidence outstanding.

### 3800X performance regression validation

- Frozen baseline: clean `74cf97b` AOT SHA-256 `8B87FEA3…`; frozen candidate:
  `3a149fb` AOT SHA-256 `43044E7D…`; harness SHA-256 `AFE09879…`.
- Detached WMI runner completed at 12:33:59 after hash checks and a 5% start CPU load.
  Forward/reverse candidate-vs-baseline medians: `version` 1.012×/0.996×, `medium`
  1.030×/1.034×, `declarations` **1.221×/1.232×**, `huge-file` **1.095×/1.084×**.
  Output digests and work-metric gates matched; declarations sample ranges were disjoint.
- A same-SDK AOT built from `4b79324` isolated the change: `3a149fb` vs `4b79324` was
  neutral (declarations 1.006×/0.998×), while `4b79324` vs `74cf97b` already showed
  declarations 1.223×/1.210× and huge-file 1.098×/1.167×. The regression predates the two
  continuation commits and lies in `129e523`/`833ac5e`. It was not rolled back because that
  would discard the correctness restoration; it remains a hold/backlog item.

### Continued audit and verification

- Revalidated stale first-wave ledger entries with a separate verifier: AUD-0001/0002/0006/
  AUD-0053/0054 and AUD-48/49/50, plus the original AUD-0007 blocker, are fixed on the
  frozen AOT. AUD-51, AUD-45/46/47 and split residuals remain confirmed should-fix.
- Confirmed residual variance-soundness gaps V-01–V-09, plus two contextual false-positive
  regressions (`heldout_zod_core`, `typepredicate_keep_t`). Confirmed r6 exploratory 0/4
  including an unhandled stack exhaustion.
- Added full current-file reviews of `Checker.Helpers.cs` (1–13025), `Symbols.cs` (1–1820),
  `TemplateLiteralType.cs` (1–1458), TypeResolver tail (16500–16971), 15 Harness/held-out/
  `eng` files (7,916 lines), five Conformance core files (5,029 lines), current `Scanner.cs`
  (2,468), `ModuleResolver.cs` (1,920), `StandardDecorators.cs` (5,062), `Using.cs` (407),
  `ClassFeatures.cs` (4,048), `Modules.cs` (2,361), `OptionalChains.cs` (2,265) and the
  three ObjectRest files (3,761). `Parser.cs` has explicit partial ranges (2,384/8,311); the
  Checker delta review covered 501 net hunks (+4,915/−651) without claiming full-file
  coverage. Remaining slots verify new findings and JSX coverage.
- Independent verifiers confirmed core2 8/8 (2 High), harness/eng 12/12, Conformance 6/6,
  text/string 5/5 (2 High), standard decorators 6/6 (5 High), ClassFeatures 3 new High
  plus one overlap, ModuleResolver 8/8, Modules/OptionalChains 5/5, emit 13/13,
  private/static 7/7, checker delta 8/8, residual semantics 5/5, semantic2 11/11 and
  ObjectRest 7/7; compilation-residual and JSX audits were added as 13:20 work continued
  (`Jsx.Helpers` 1–751 full, `LogicalAssignments` 1–785 combined full, 2 High findings
  confirmed by verifier-jsx-1230, with AJ1230-02 linked to JSE4-06). A final bounded pass
  covered `Checker.Classes.Heritage.cs` 1–1024 and all 70 changed `JavaScriptEmitter.cs`
  hunks; verifiers confirmed its 2 heritage and 4 enum-emitter findings. The live ledger at
  13:33 has 77 entries (18 fixed-pending, 29 confirmed should-fix, 25 pending independent
  verification, 1 confirmed-blocker). A separate verifier
  checked all 10 frozen-AOT conformance summaries and 16 robustness reports: candidate hash,
  counts, logs and post-AOT timestamps are consistent.
- Final ledger and matrix counts are in `docs/research/feature-audit-status.md` and
  `artifacts/review-audit/ledger.jsonl`. Coverage remains partial and is not a 100% line-by-line
  claim. Recommendation remains **hold `0.4.0`**; no tag, release, version bump or frozen-input
  edit is included in this wave.

## Continuation: 14:00–21:00 Asia/Shanghai (15:00 checkpoint)

- `HEAD` is `ca7fa08`, clean and synchronized with `origin/main`; 28 commits after
  `4b79324`. New commits: `f00ebd9` checker-delta residual diagnostics, `b305f9c` VSCode
  candidate provenance label, `5a366c4` flat destructuring-default flow, `ba26fa7`
  decorator tuple-rest arity, `96cc7ac` serialized relation-cache warmup and `ca7fa08`
  direct-non-null-parent flow fallback.
- Checker-delta residual replay: 217 directories (214 valid + 3 documented malformed
  CD05 probes), valid semantic mismatches 53 → 18. Target CD1229-01/04/05 are exact;
  CD1229-03 retains four object-substitution cases pending an independent prototype;
  CD1229-08 retains W3E-14 and one tuple-display residual. `CheckerDeltaRegressionTests`
  passes 8/8; new DSA/GDR/concurrency classes pass targeted runs; full Release xUnit is
  **2,662/2,662 passed** at `ca7fa08`.
- Independent verifiers confirmed `CDR2-1346-01` (High, AUD-0103) and `DSA-1346-01`
  (High, AUD-0104). DSA fix `5a366c4` replays 13/14 exact with only documented nested
  `v12` left. GDR-01 fix `ba26fa7` clears all targeted tuple-rest standard/legacy cases;
  GDR-02 remains a REL-05 residual. `96cc7ac` replaces the racy b8aaf10 direct cache warm
  with prototype A after cold-process stress reproduced 6/12 dictionary races.
- `eng/vscode-check.ps1` now records the actual candidate payload mode; frozen-AOT subset
  preview reports the corrected label and 5/5 raw exact. Independent `b8aaf10` gate replay
  confirms curated 179/27/3 PASS, held-out v1–v9 zero candidate mismatches, VSCode 5/5,
  real projects 4/4 and robustness 432/432. The frozen b8aaf10 3800X A/B still shows a
  visible declarations regression (~1.22×); source has changed since, so the final freeze
  and detached A/B must be repeated. Ledger: 89 entries, 5 blockers, 37 should-fix,
  25 pending verification, 20 resolved, 1 active, 1 accepted-gap. Six subagents remain
  active on declarations performance, CD1229-03 prototype, residual audits and independent
  fix verification. `0.4.0` remains held; no release/tag/version/frozen-input change.

## 15:45 final-candidate gate and 3800X A/B

- Product-source freeze: `98d7dfb`, AOT SHA-256 `738777A7B02D5A32B78758D74E22D266FB23B41CD32A5440830A7990FFA2B25B`.
  Full xUnit 2,681/2,681; curated 179/27/3 PASS (0 candidate regressions); held-out v1–v9
  574/39/127 (0 candidate-vs-oracle mismatches); robustness 16 seeds 432/432 cases and
  864/864 normal exits; VSCode subset 5/5 raw exact; real projects `20261223` check 4/4 PASS.
- Detached 3800X bidirectional A/B vs `74cf97b` baseline `8B87FEA3...DCF4` completed in 39 s
  from 2% start CPU, 7 warmups/15 samples. Forward candidate/baseline: `version 1.010×`,
  `medium 1.001×`, `declarations 1.194×`, `huge-file 1.049×`; reverse folded: `1.037×`,
  `0.979×`, `1.179×`, `1.079×`. Output fingerprints and work metrics matched. Declarations
  still shows a visible ~18–19% regression and huge-file ~5–8%; `0.4.0` remains held.
- Rejected/reverted experiments retained in reports: CD03 prototype (fail-open object/const
  cases), ER1346-02/03 simplified static inference (four flow false positives), and the first
  MBR-01 owner fix (cross-file export merge regressions). All remain next-wave work, not
  release claims. Ledger at this freeze has 95 entries; coverage remains partial.

## 19:14 interim source freeze, correctness gates and 3800X A/B (superseded by a7508c5)

- Final frozen source: `HEAD == origin/main == bdae2db` (clean; 106 commits after `3a149fb`).
  Native AOT candidate: `artifacts/publish/wave1226-candidate-bdae2db/tscs.exe`,
  16,637,440 bytes, SHA-256 `E17D52C0DDD57252B04A9CB23381B1175A07709793371073CAFB975E8EF8DBA9`,
  `Version 0.3.1`; oracle remains
  `28FF1FEF62635E80A4F9FBDDFFDBE90904F703DB3447215F137BCDD9710936E5`.
- Final gate results on that frozen AOT: Release xUnit **2,898/2,898**; curated
  **179 passed / 27 failed / 3 skipped**, gate **PASS**, 0 candidate regressions,
  `check/mapped-type-any` PASS; held-out v1–v9 **574 passed / 39 failed / 127 skipped**
  (v1–v8 484/38/113, v9 90/1/14), **0 candidate-vs-oracle mismatches**; robustness
  16 seeds **432/432 cases, 864/864 normal backend exits**, 0 timeouts/abnormal exits;
  VSCode subset **5/5 raw exact**; real projects `20261223` check **4/4 PASS**.
- Real-project zod check ran at **9.38 s / ~590 MiB** with the two exact TS2339 diagnostics;
  two additional repeats were also exact (9.32 s and 10.68 s), with no intermittent TS2322.
- A final held-out v8 check caught one candidate-only TS2339 regression in
  `privateNameStaticMethodAsync`; bisect isolated `d9ae302`, whose class-expression static
  `this` fix used a constructor-value type that omitted static methods. `bdae2db` exposed
  static method signatures on `ResolveClassExpressionStaticProperties`, added a regression
  test, and restored exact output; all v1–v9 gates were then rerun at the final freeze.
- Final quiet-host 3800X A/B (7 warmups, 15 samples, both directions, start load 0%, 39 s,
  output fingerprints identical): forward / reverse-folded candidate-vs-baseline
  `version 0.997× / 1.001×`, `medium 1.019× / 1.014×`, `declarations 1.027× / 1.045×`,
  `huge-file 1.035× / 1.060×`. Declarations regression is much smaller than the earlier
  ~1.18–1.19× result; huge-file remains consistently ~3.5–6% slower, so the performance
  hold remains.
- Independent verifier approvals in this final round: Hooke on `76eac0c` (PRR-02 correction),
  Celsius on `db47021` (AFR flow chain, 185/211 exact, 0 regressions), Heisenberg on
  `740d496` (parser decorator short-circuit, 185/194, 0 new regressions), Hume scoped on
  `2201d33` (CR2/Ampere regressions closed; full residual parity open), and Hegel on
  `c9adee9` (TS6059 semantic continuation, 93/112, 0 regressions). Earlier counterexamples
  and rejected prototypes (MBR2 `9184718`, EMR residual prototype, CFJ residual prototype,
  81e32d3 unsafe generator/keyword scan, CD03, ER1346 simplified inference, first MBR-01
  owner fix) remain in findings and are not merged as claims of closure.
- Open blockers/residuals remain: MBR2 merged controls, MBR-01 owner, circular heritage/CDR2
  neighboring cases, CR2/PRS residual groups, CMP-05/CMP-07 stage residuals, EMR/CFJ,
  variance V-01–V-09 and r6 exploratory failures. Ledger: **103 entries** (2 confirmed-blocker,
  43 confirmed-should-fix, 25 pending-independent-verification, 31 rejected-resolved, 1 active,
  1 accepted-gap). Coverage remains partial. **Recommendation: hold `0.4.0`**, with no tag,
  release, version bump, frozen-input, workflow, public-release-document or asset edits.

## 20:00 checkpoint — final post-CR2-06 freeze (`a7508c5`)

- **Source freeze:** `HEAD == origin/main == a7508c5` was clean at freeze time; **109 commits**
  after `3a149fb`. `a7508c5` closes the CR2-1346-06 declaration-binding rest/trailing-comma
  diagnostic and parser AST retention gap (4 files, +252/-48). Documentation-only follow-up
  commits do not alter product source or the frozen AOT.
- **Frozen AOT:** `artifacts/publish/wave1226-candidate-a7508c5/tscs.exe`, 16,638,976 B,
  SHA-256 `9C771191DFE37E6338AB08090D725FD25D936755FC35C8BBF69CEADEC854943B`,
  `Version 0.3.1`, payload digest
  `73EDFB13531E5C3271960BDBA6B0493AAB8A86F2C5389A61D7C56B4131E28B03`. Oracle remains
  `28FF1FEF62635E80A4F9FBDDFFDBE90904F703DB3447215F137BCDD9710936E5`; baseline A/B AOT
  `8B87FEA3C37D6C1CB6E9559F0BDBCEEC8C0FA95A0077E73588677B0229FDDCF4`; harness
  `AFE0987952A143FF8DC49B8FB8AD938E5AF7E053CC26E20729F4BA0AAD702160`.
- **Correctness gates on the frozen AOT:** Release xUnit **2,902/2,902**; curated
  **179 passed / 27 failed / 3 skipped**, gate **PASS**, 0 candidate regressions,
  `check/mapped-type-any` PASS; held-out v1–v9 **574 passed / 39 failed / 127 skipped**
  (v1–v8 484/38/113, v9 90/1/14), **0 candidate-vs-oracle mismatches**; robustness 16 seeds
  **432/432 cases and 864/864 normal backend exits** (0 timeouts/abnormal exits); VSCode
  subset **5/5 raw exact**; real projects `20261223` check **4/4 PASS** (raw exact 1/4,
  remaining differences CRLF-only; LF-normalized 4/4 exact). Isolated `check/mapped-type-any`
  and held-out v8 `privatenamestaticmethodasync-0044c8b6` spot replays both PASS.
- **zod reliability:** main check **8.60 s / 590.54 MiB**, plus repeats **8.34 s** and
  **8.96 s**; all exit 2, empty stderr, exactly two matched `TS2339` diagnostics, no `TS2322`.
- **Final 3800X bidirectional A/B:** detached runner completed in 38.86 s at 1% start CPU
  load, 7 warmups / 15 samples; all four output fingerprints match in both directions and
  WorkMetrics match for `medium`/`declarations`/`huge-file` (`version` has no WorkMetrics by
  harness design). Forward / reverse-folded candidate-vs-baseline ratios: `version 1.004× / 1.011×`,
  `medium 1.013× / 0.990×`, `declarations 1.049× / 1.039×`, `huge-file 1.041× / 1.049×`.
  Declarations and huge-file remain **~4–5% slower** than `74cf97b`; performance hold remains.
- **Independent verification:** Russell gave technical **APPROVE** for the `a7508c5` frozen AOT
  and evidence chain (10 conformance summaries, 949 configurations / 819 executed / 753 pass /
  66 retained oracle-baseline failures / 130 skipped; 3,276/3,276 candidate-vs-oracle checks;
  506 output objects, 4,882 backend files, 12,000 robustness input hashes, VSCode 5/5 and
  real-project 4/4 all cross-checked). Boyle II gave a scoped **APPROVE** for CR2-06 after
  rebuilding `a7508c5` and parent in detached worktrees: 188 fixtures / 935 calls (0 overlap,
  0 timeout, 0 hash drift), b01–b11 16/16 exact, 107 noemit improvements and 0 regressions;
  existing JS trailing-comma emit / parser-recovery / declaration-emit residuals remain open
  and do not block this scoped verdict. Planck's broadened-scope verifier returned **REJECT**
  on 236 fixtures / 554 frozen-tool calls + 82 Node checks (165/236 diagnostics exact; 24/41
  emit exact; 71 diagnostic and 17 emit differences, including 15 rest-parameter outer-comma
  TS1013 misses, recovery TS1180/1181 vs TS1003 cascades, and array elision false TS2451), so
  full binding/rest/recovery/emit parity is **not** claimed. McClintock's three-way parent diff
  (`bdae2db`) found 114 diagnostic and 5 emit improvements with **0 strict regressions**, all
  71 diagnostic and 17 emit gaps pre-existing; 4 missing-colon nested-name cases add recovery
  cascades over parent but were already oracle mismatches, so `a7508c5` is retained. Parfit
  independently confirmed the two automatic
  `types` exports defects plus the adjacent explicit-`null` sentinel defect. Laplace's PRS-03
  constructor-recovery prototype remains unmerged in its detached worktree (targeted matrix
  12/13, 33/33 boundaries, fork xUnit 2901) and is retained for the next wave.
- **Audit/ledger at checkpoint:** Socrates completed the `Checker.Classes.cs:1000-8500` pass
  (9 executable candidates) and Arendt independently confirmed all 9 on frozen `a7508c5`
  (27 fixtures / 54 serial calls, 0 overlap/timeout/hash drift; final severity 7 High/2 Medium
  after downgrading MID-1346-09 to Medium to avoid double-counting MID-1346-01); Mencius
  completed `Checker.Helpers.cs` (7 executable candidates, 4 High/3 Medium), and Halley
  independently confirmed all 7 (54 fixtures / 60 inputs / 218 calls, 0 overlap/timeout/hash
  drift). Dalton completed full `DeferredTypes.cs` (1–4024) and `TypeMapper.cs` (1–770) audit with 5 executable High candidates and later Pasteur confirmed DTM-1346-01..04 High while rejecting DTM-1346-05 as BTW3-04 duplicate; Bohr completed `Checker.Flow.cs:1–5000` with 8 executable candidates (4 High/4 Medium) and left `5001–10056` unfinished, later Peirce confirmed AFH-1346-01..07 (AFH-04 High, AFH-03 Medium) and merged AFH-1346-08 to H06 duplicate; Beauvoir completed full `ModuleBinder.StrictMode.cs` / `ModuleBinder.Diagnostics.cs` with 6 candidates (4 Medium/2 Low) confirmed 6/6 by Huygens; Kirk localized AUD-0138 residuals without a new owner; Carver added UPM-1346-01 High, confirmed by Nietzsche 18/18 serial calls. Hypatia completed `TypeResolver.cs:1–5000` and Nash confirmed TRF-1346-01 High (7 fixtures/14 calls); Goodall completed `Checker.Flow.cs:5001–10056` and Pauli confirmed AFS-1346-01..04 4/4 (23 fixtures/46 calls), so Flow 1–10056 is fully read; Godel completed `Checker.cs:8085–14000` with ACM-1346-01..03 (Tesla confirmed 3/3, 48 calls); Dirac completed `14001–19000` with CM2-1346-01..02 confirmed 2/2 by Jason (22 calls); Helmholtz completed `TypeResolver.cs:5001–10000` with TR2-1346-01..03 (Aristotle confirmed 3/3, 26 calls); Carson completed `Checker.cs:19001–24000` with ACM3-1346-01..04 confirmed 4/4 by Hooke (16 calls); Aquinas completed the 24001–31113 tail with AUCT-1346-01..03 (3 Medium), later independently confirmed 3/3 by Epicurus. A 20:30–20:40 pending sweep replayed every remaining pending item on frozen a7508c5: 15 older findings are now fixed/closed (AUD-0003/0004/0005, 0009/0015, 0013/0014, 0033/0034/0038/0039/0040/0042/0043/0044), 12 narrowed residuals were confirmed (AUD-0008/0010/0011/0012/0035/0036/0037/0041/0066 and AUD-0180..0182), and AUD-0065 became a third confirmed blocker; pending count is now **0**. Ledger: **167 entries** — 3 `confirmed-blocker`, 114
  `confirmed-should-fix`, 0 `pending-independent-verification`, 48 `rejected-resolved`,
  1 `active`, 1 `accepted-gap`.
  Coverage remains **partial**; no complete line-by-line claim is made. **Recommendation:
  hold `0.4.0`**, with no release, tag, version bump, frozen-input, workflow, public-release
  document or asset change.

