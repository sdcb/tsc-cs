# Experiment 0021: full-repository correctness audit wave

Date: 2026-12-25/26 (Asia/Shanghai)

Status: **continuation incomplete; baseline restored, release held; no complete line-by-line audit claim**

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

## Continuation: 2026-12-26 09:16–14:00 Asia/Shanghai

The continuation started from clean, synchronized `4b79324` and added two correctness
commits: `01e9587` (`Restore semantic baseline and zod termination`) and `3a149fb`
(`Stabilize generic variance and recursive conditionals`). The latter is the frozen source
anchor for all final evidence in this section. `v0.3.1` remains `c478963`; no release, tag,
version bump, frozen manifest/oracle update or public release document changed.

### Baseline restoration and root causes

- Restored generic object identity and declaration-order type arguments, replaced the
  uncached variance walk on the relation hot path with declaration-level variance caching,
  retained signature/structural fallback, and fixed recursive conditional/alias reentry.
  Full `zod` check now terminates in about 11–15 s with exit 2 and exactly the two oracle
  `TS2339 captureStackTrace` diagnostics; the 90 s timeout is gone.
- Restored the two held-out candidate mismatches (default-parameter/class-expression
  inference and contextual `this`), removed the three VSCode extra diagnostics, and restored
  the available `20261223` real-project batch to 4/4 semantic/diagnostic PASS.
- Added 12 focused regression tests in `RestoreBaselineWave0916Tests.cs`; xUnit is
  **2,649/2,649 passed, 0 failed, 0 skipped**.

### Final correctness gates

The first full conformance/robustness artifacts were produced from the framework-dependent
Release build (`tscs.exe` SHA-256 `58839103…`). Independent verification then identified that
provenance distinction. The frozen Native AOT candidate (`43044E7D…`, 16,387,072 bytes) was
subsequently rerun serially over the complete cleaned gate set in
`artifacts/conformance/final-aot-3a149fb-*` and
`artifacts/robustness/final-aot-3a149fb-seed-*`:

| Gate | Frozen AOT result |
| --- | --- |
| Curated | **179 passed / 27 retained oracle-baseline discrepancies / 3 skipped**; regression gate **PASS**, 0 candidate regressions, 0 new skips |
| Held-out v1–v8 | **484 passed / 38 failed / 113 skipped**, 0 candidate mismatches (v1 50/2/12, v2 49/5/27, v3 53/3/20, v4 58/5/21, v5 48/7/5, v6 54/3/3, v7 90/9/16, v8 82/4/9) |
| Held-out v9 exploratory | **90 passed / 1 failed / 14 skipped**, 0 candidate mismatches |
| Robustness | 16 seeds: **432/432 cases passed**, **864/864 normal backend exits**, 0 timeouts/abnormal exits |
| VSCode subset | **5/5 raw exact**, 0 missing / 0 extra (check-only subset, frozen AOT independent rerun) |
| Real projects `20261223` check | **4/4 semantic/diagnostic PASS** (`ts-pattern`, `type-fest`, `zod`, `fp-ts`); raw byte exact 1/4 because three non-empty outputs differ only by CRLF |
| Real projects r6 exploratory | **0/4 pass**, not counted as a gate: `routing-controllers` unhandled stack exhaustion, `ts-essentials` extra TS2536, `vue` 119 extra diagnostics, `hono` 90 s timeout |

At that checkpoint r3/r4/r5 formal evidence was missing and not counted as passes. A later
20:54 audit confirmed the 20 strict/r3/r4/r5/r6 batch checkouts exist clean in scratch batch
roots with matching source hashes; what remains outstanding is their formal rerun evidence on
the current frozen AOT.

### Performance regression check

On quiet 3800X, detached bidirectional A/B (7 warmups, 15 samples) compared frozen AOT
`3a149fb` with clean `74cf97b` using matching output digests and work-metric gates. The
forward/reverse candidate-vs-baseline ratios were: `version` 1.012×/0.996×, `medium`
1.030×/1.034×, `declarations` **1.221×/1.232×**, `huge-file` **1.095×/1.084×**; declarations
sample ranges were disjoint and RSS increased about 4.8 MiB. This is a visible performance
regression, not noise.

An intermediate AOT built from `4b79324` isolated the source: `3a149fb` versus `4b79324`
was neutral (`declarations` 1.006×/0.998×), while `4b79324` versus `74cf97b` already carried
`declarations` 1.223×/1.210× and `huge-file` 1.098×/1.167×. The regression therefore
predates `01e9587`/`3a149fb` and lies in the `129e523`/`833ac5e` range. Rolling back that
range would discard the full-audit correctness repairs, so the candidate keeps correctness
first and remains held; performance regression is recorded as an open should-fix item.

### Continued audit and release decision

Read-only auditors and independent verifiers continued across the remaining Core, CLI,
emit and tooling domains, including full current-file reviews of `Checker.Helpers.cs`
(13,025 lines), `Symbols.cs` (1,820), `TemplateLiteralType.cs` (1,458), 15 Harness/held-out/
`eng` files (7,916 lines), five Conformance core files (5,029 lines), current `Scanner.cs`
(2,468), `ModuleResolver.cs` (1,920), `StandardDecorators.cs` (5,062), `Using.cs` (407),
`ClassFeatures.cs` (4,048), `Modules.cs` (2,361), `OptionalChains.cs` (2,265), and the three
ObjectRest files (3,761). `Parser.cs` has 2,384/8,311 lines explicitly covered (partial);
the `Checker.cs` delta audit covered all 501 net hunks (+4,915/−651) without claiming the
whole 29,760-line file. Independent verifiers confirmed the core2 (8/8), harness/eng (12/12),
Conformance (6/6), text/string (5/5), StandardDecorators (6/6), ClassFeatures (3 new High
plus one overlap), ModuleResolver (8/8), Modules/OptionalChains (5/5), emit (13/13),
private/static (7/7), checker delta (8/8, with dedup corrections), residual semantics (5/5),
semantic2 (11/11), ObjectRest (7/7) and compilation-residual audits. The JSX pass reviewed
`Jsx.Helpers.cs` 1–751 in full and completed combined current coverage of
`LogicalAssignments.cs` 1–785; both High findings were confirmed by a separate verifier
(AJ1230-02 is an extension linked to JSE4-06). A final bounded pass read
`Checker.Classes.Heritage.cs` 1–1024 and all 70 changed `JavaScriptEmitter.cs` hunks; its
two heritage and four enum-emitter findings were independently confirmed (2/2 and 4/4).
The independent final-AOT artifact check
verified all 10 conformance summaries and 16 robustness reports bind the frozen AOT. New
report coverage, confirmed residuals and ledger counts are kept live in
`docs/research/feature-audit-status.md` and
`artifacts/review-audit/ledger.jsonl`; the completed legacy repudiation of stale
confirmed-blocker entries (including AUD-0007/AUD-48) is recorded there rather than claimed
without a separate verifier. Residual variance soundness gaps V-01–V-09, two contextual
false positives, the r6 exploratory failures (0/4 including stack exhaustion and a 90 s
timeout), one confirmed blocker (AUD-0087), open should-fix items and incomplete
line-by-line union all remain. **Recommendation: hold `0.4.0` and release/tag activity.**
No further source edit was made after the frozen AOT and A/B evidence were captured.
At the 13:33 final audit checkpoint the ledger has 77 unique entries: 18 fixed-pending,
29 confirmed should-fix, one confirmed blocker (AUD-0087), 25 pending independent verification, and the
wave-meta/rejected/accepted bookkeeping rows.

## Continuation: 2026-12-26 14:00–21:00 Asia/Shanghai

At the 15:00 checkpoint `HEAD` is `ca7fa08` (clean, 28 commits after `4b79324`). The
continuation keeps correctness first, holds `0.4.0`, and changes no frozen input, release
document, tag or version. New commits since `b8aaf10`: `f00ebd9` closes the verified
checker-delta residual diagnostics; `b305f9c` fixes the VSCode check candidate-publish
provenance label; `5a366c4` preserves the combined flow type after flat destructuring
defaults; `ba26fa7` aligns decorator effective arity with fixed/variable tuple rest;
`96cc7ac` restores the serialized pre-warm of shared relation caches before parallel
module checking; `ca7fa08` restores the Go direct-non-null-parent flow fallback so property
access on flow-narrowed nullish identifiers does not cascade.

The 217-directory checker-delta replay (214 valid fixtures plus three previously
documented malformed CD05 probes) reduced valid semantic mismatches from 53 to 18.
CD1229-04 and valid CD1229-05 are exact, target CD1229-01 cases pass, and CD1229-08 keeps
only its documented W3E-14 and tuple-display residuals; the four CD1229-03 object
substitution cases are queued behind an independent prototype. Independent audits added
CDR2-1346-01 (High, AUD-0103) and DSA-1346-01 (High, AUD-0104), both confirmed by fresh
serial verifier fixtures. DSA fix `5a366c4` matches 13/14 fixtures with only the documented
nested `v12` boundary left; GDR-01 fix `ba26fa7` matches all targeted standard/legacy
tuple-rest cases and all 94 decorator xUnit tests. Parallel warmup stress reproduced a real
`GetRelationPropertyType` dictionary race in `b8aaf10` (6/12 cold-process failures); the
adopted prototype A passes 15/15 spread stress, repeat pressure and 4/4 concurrency tests.
Full Release xUnit at `ca7fa08` passes **2,662/2,662**.

Independent replay of frozen `b8aaf10` gates confirmed curated 179/27/3 PASS, held-out
v1–v9 zero candidate mismatches, VSCode 5/5, real projects `20261223` 4/4 and robustness
432/432. The frozen `b8aaf10` 3800X A/B still shows a visible declarations regression
(~1.22×), and source has advanced; a fresh freeze, complete gate rerun and detached
3800X bidirectional A/B are required before any performance claim. At 15:00 the ledger has
89 entries (5 confirmed-blocker, 37 confirmed-should-fix, 25 pending-independent-verification,
20 rejected-resolved, 1 active, 1 accepted-gap). Coverage remains partial; no full-repository
line-by-line completion or release recommendation is claimed.

### 15:45 final-candidate freeze and verification

The final tested candidate is `98d7dfb` (42 commits after `4b79324`; product source frozen for
the AOT). Its AOT is `artifacts/publish/wave1226-candidate-98d7dfb/tscs.exe`, 16,412,672 bytes,
SHA-256 `738777A7B02D5A32B78758D74E22D266FB23B41CD32A5440830A7990FFA2B25B`. Full Release
xUnit passes **2,681/2,681**; curated passes **179/27/3** with gate PASS and zero regressions;
held-out v1–v9 is **574/39/127** (zero candidate-vs-oracle mismatch); 16-seed robustness is
**432/432 cases and 864/864 normal exits**; VSCode subset is **5/5 raw exact**; real-project
`20261223` check is **4/4 PASS**. Independent final-AOT verifiers confirm conformance,
VSCode, real projects, TRR, ER emit, and xUnit evidence.

The final A/B on 3800X used 7 warmups and 15 samples in both directions, starting at 2% CPU,
with matching output fingerprints and work metrics. Candidate `98d7dfb` versus baseline
`74cf97b`: forward `version 1.010× / medium 1.001× / declarations 1.194× / huge-file 1.049×`;
reverse folded `version 1.037× / medium 0.979× / declarations 1.179× / huge-file 1.079×`.
The declarations allocation fix reduced the worst check-path allocation and eliminated the
local check Gen0 trigger, but the quiet-host wall time still shows a visible declarations
regression; huge-file also remains mildly slower. The candidate therefore remains held.

Two additional prototypes were rejected and reverted after independent review: the CD03
tagged-template object-candidate merge introduced `as const`/constrained-tag fail-open cases,
and the simplified static method/getter inference introduced four flow-sensitive false
positives. The first MBR-01 export-owner fix likewise introduced cross-file merge regressions
and was reverted; all rejected fixes and their verifier reports are retained for the next wave.

### Interim continuation freeze — 19:14 (superseded by a7508c5)

The frozen candidate advanced to `bdae2db` (106 commits after `3a149fb`; clean and synchronized
with `origin/main`). Its Native AOT is
`artifacts/publish/wave1226-candidate-bdae2db/tscs.exe`, 16,637,440 bytes, SHA-256
`E17D52C0DDD57252B04A9CB23381B1175A07709793371073CAFB975E8EF8DBA9`, `Version 0.3.1`.
The complete final-AOT gates are: Release xUnit **2,898/2,898**; curated **179/27/3 PASS**
(0 candidate regressions, mapped-type-any PASS); held-out v1–v9 **574/39/127** with
**0 candidate mismatches**; 16-seed robustness **432/432 cases, 864/864 normal exits**;
VSCode subset **5/5 raw exact**; real-project `20261223` check **4/4 PASS** (zod ~9.38 s,
~590 MiB, two exact TS2339, two exact repeats). A held-out v8 candidate-only regression in
class-expression static private methods was traced to `d9ae302`, fixed in `bdae2db` by adding
static method signatures to `ResolveClassExpressionStaticProperties`, and all gates were
rerun after the fix.

Final detached 3800X bidirectional A/B versus `74cf97b` (7 warmups/15 samples, start CPU 0%,
identical output fingerprints): forward / reverse-folded ratios `version 0.997× / 1.001×`,
`medium 1.019× / 1.014×`, `declarations 1.027× / 1.045×`, `huge-file 1.035× / 1.060×`.
Declarations improved from the earlier ~1.18–1.19× slowdown; huge-file retains a consistent
~3.5–6% slowdown. Independent reviews accepted the final PRR-02, AFR default-flow, parser
decorator, computed-name narrowing and TS6059 continuation corrections within their stated
scopes, while the rejected MBR2/EMR/CFJ/CD03/ER1346/prototype experiments remain documented
and unmerged. Ledger: 103 entries; coverage remains partial; open correctness blockers and
the residual huge-file performance gap keep **0.4.0 held** with no release/tag/version or
frozen-input changes.

### Rejected and superseded experiments retained for the next wave

- **EMR residual prototype** (`E565B733...`: 157 fixtures, 123/157 exact): Galileo rejected it
  with 25 semantic blocks among 60 new controls (7 fail-open, 18 false-reject/invalid
  declarations) and 3 output differences. Not merged; `0775728` remains the highest verified
  EMR repair and `AUD-0111` stays open.
- **CFJ optional-access residual prototype**: Hubble found 17 new regressions in 319 fixtures
  (required-prefix rest tuples and parenthesized element indices), so the prototype remains
  unmerged; `AUD-0114` stays open on the original `c4d65d4` base.
- **CMP-07 namespace control-flow traversal**: the attempted traversal was reverted after 12
  class-expression static-method regressions; `d9ae302`/`88d1f63` retain only the verified
  lookup-shadowing and class-expression coverage parts. CMP-07 stays partial.
- **CR2 generator/keyword scanner `81e32d3`**: Ampere found 7 regressions (decorated generator
  short-circuit, Unicode whitespace and regex-comment span). Reverted in `2201d33` after Hume
  confirmed the rollback returned to the `d31b69c` baseline with no new differences; CR2-03/04
  boundary, CR2-06 and CR2-07 remain open.
- **PRR-02 iterations**: Plato's `2c7c7b2` was rejected by Kant for seven silent accepts and
  three exact regressions; `940a0ea` was rejected by Harvey for inactive-root field fallthrough
  and stopping ancestor `node_modules` search. `76eac0c` was approved by Hooke as the
  no-regression correction (206 fixtures, 43 fixes, zero new regressions) while PRR wildcard/
  trailer/typesVersions residuals remain open.
- **Parser/decorator and accessor iterations**: Sagan rejected `dd853db`/`067a808` for extra
  decorated-parameter modifiers and TS1031/18010 checkpoint leakage; Heisenberg approved the
  `740d496` short-circuit/delayed-diagnostic correction. Darwin rejected `dda39ee` for 331
  accessor regressions; Copernicus approved `ba6a80a` (1,020/1,020 exhaustive G/S, 0 new
  regressions).
- **Circular-heritage and AFR default-flow iterations**: Anscombe found neighboring residuals
  in `207ef3a`/`55d4757` (no new regressions), keeping `AUD-0097`/`AUD-0103` open. Feynman,
  Mill and Lorentz rejected successive AFR snapshots for one, four and three clean regressions;
  Celsius approved the final `db47021` chain (185/211 exact, zero strict regressions).
- **MBR2 and MBR-01**: Popper/James rejected `0a277c0` and `9184718` (178/205 exact overall,
  14 new declare-global/default-export/TS2383 controls); the first `f3315fb` owner fix and
  safe-owner prototype were rejected for cross-file merge regressions. Both findings remain
  open and no unsafe owner change is retained.

### Final post-CR2-06 freeze — 20:00 checkpoint

The source freeze advanced to `a7508c5` (109 commits after `3a149fb`; clean and synchronized
with `origin/main` at freeze time). The commit closes CR2-1346-06 declaration-binding rest and
trailing-comma diagnostics plus parser AST retention in 4 files (`+252/-48`). Its frozen Native
AOT is `artifacts/publish/wave1226-candidate-a7508c5/tscs.exe`, 16,638,976 bytes, SHA-256
`9C771191DFE37E6338AB08090D725FD25D936755FC35C8BBF69CEADEC854943B`, `Version 0.3.1`.

Complete gates on that AOT are: Release xUnit **2,902/2,902**; curated **179/27/3 PASS**
(0 candidate regressions, `check/mapped-type-any` PASS); held-out v1–v9 **574/39/127**
(v1–v8 484/38/113, v9 90/1/14) with **0 candidate-vs-oracle mismatches**; 16-seed robustness
**432/432 cases and 864/864 normal backend exits**; VSCode subset **5/5 raw exact**;
real-project `20261223` **4/4 PASS** (raw exact 1/4, remaining differences CRLF-only,
LF-normalized 4/4). zod runs in **8.60 s / 590.54 MiB** with two exact `TS2339`, repeated at
**8.34 s** and **8.96 s** with identical diagnostics. Both isolated `mapped-type-any` and
held-out v8 private-static-method spot replays pass.

The detached 3800X bidirectional A/B completed in 38.86 s at 1% start CPU load (7 warmups/15
samples; all four output fingerprints identical, WorkMetrics match for medium, declarations
and huge-file, while version has no WorkMetrics by harness design). Forward / reverse-folded
candidate-vs-baseline ratios are `version 1.004× / 1.011×`, `medium 1.013× / 0.990×`,
`declarations 1.049× / 1.039×`, `huge-file 1.041× / 1.049×`. Declarations and huge-file
remain ~4–5% slower than `74cf97b`; the performance hold stays.

Independent review at this freeze: Russell returned technical APPROVE after cross-checking all
10 conformance summaries (949 configurations, 819 executed, 753 pass, 66 retained
oracle-baseline failures, 130 skipped; 3,276 candidate-vs-oracle checks), 506 emitted output
objects, 4,882 backend files, 12,000 robustness input hashes, VSCode 5/5 and real-project 4/4.
Boyle II returned scoped APPROVE for CR2-06 after an independent detached rebuild: 188
fixtures / 935 calls with 0 overlap/timeout/hash drift, b01–b11 16/16 exact, 107 noemit
improvements and 0 regressions; array trailing-comma JS emit, malformed parser recovery and
declaration-emit residuals remain as follow-up findings. Planck's independent broadened-scope
verifier returned REJECT on the wider binding-rest/parameter-list/recovery/emit scope (236
fixtures, 554 frozen-tool calls + 82 Node checks; 165/236 diagnostics exact, 24/41 emit exact,
71 diagnostic and 17 emit differences, including 15 non-ambient rest-parameter outer-comma
TS1013 misses and 14 invalid sources flipped from Node-rejected to candidate Node-accepted).
This does not contradict Boyle's scoped approval of the 16 core CR2-06 fixtures, but it rules
out a full-parity claim. McClintock's three-way parent diff (`bdae2db`) found 114 diagnostic
and 5 emit improvements with **0 strict regressions**; all 71 diagnostic and 17 emit gaps are
pre-existing, while 4 missing-colon nested-name cases add recovery cascades over parent but
were already oracle mismatches. `a7508c5` is retained. Parfit independently confirmed two
automatic-`types` exports defects (prefix keys, extensionless exports targets) plus an adjacent
explicit-`null` sentinel defect. Laplace's PRS-03 constructor-recovery prototype was not merged
into the final freeze. Socrates (`Checker.Classes.cs:1000-8500`, 9 candidates) was independently
confirmed 9/9 by Arendt (27 fixtures / 54 serial calls, 0 overlap/timeout/hash drift; final
7 High/2 Medium after MID-1346-09 was downgraded to Medium to avoid double-counting
MID-1346-01); Mencius (`Checker.Helpers.cs`, 7 candidates) was independently confirmed 7/7 by
Halley (54 fixtures / 60 inputs / 218 calls, 0 overlap/timeout/hash drift; 4 High, 3 Medium).

Dalton completed full `DeferredTypes.cs` (1–4024) and `TypeMapper.cs` (1–770) audit with 5 High candidates, later confirmed DTM-1346-01..04 by Pasteur while DTM-1346-05 was rejected as BTW3-04 duplicate; Bohr completed `Checker.Flow.cs:1–5000` with 8 candidates (4 High/4 Medium) and left `5001–10056` unfinished, later Peirce confirmed 7 and merged AFH-1346-08 to H06 duplicate; Beauvoir completed full `ModuleBinder.StrictMode.cs` / `Diagnostics.cs` with 6 candidates (4 Medium/2 Low) confirmed 6/6 by Huygens; Kirk localized AUD-0138 residuals with no new owner; Nietzsche confirmed UPM-1346-01 18/18 serial calls; Hypatia added TRF-1346-01, confirmed by Nash (7 fixtures/14 calls); Goodall completed Checker.Flow.cs:5001–10056 and Pauli confirmed AFS-1346-01..04 4/4 (23 fixtures/46 calls, Flow 1–10056 fully read); Godel completed Checker.cs:8085–14000, with Tesla confirming ACM-1346-01..03 3/3 (48 calls); Dirac completed 14001–19000 with CM2-1346-01..02 confirmed 2/2 by Jason (22 calls); Helmholtz completed TypeResolver.cs:5001–10000 with TR2-1346-01..03 confirmed by Aristotle 3/3 (26 calls); Carson completed Checker.cs:19001–24000 with ACM3-1346-01..04 confirmed 4/4 by Hooke (16 calls); Aquinas completed 24001–31113 with AUCT-1346-01..03 (3 Medium), independently confirmed 3/3 by Epicurus. The 20:30–20:40 pending sweep replayed all remaining pending items on frozen a7508c5: 15 were fixed/closed (AUD-0003..0005, 0009/0015, 0013/0014, 0033/0034/0038..0040/0042..0044), 12 narrowed residuals were confirmed (AUD-0008/0010/0011/0012/0035/0036/0037/0041/0066 and AUD-0180..0182), and AUD-0065 remains as a third confirmed blocker; pending is **0**. Ledger at this checkpoint: **167 entries** — 3 `confirmed-blocker`, 114
`confirmed-should-fix`, 0 `pending-independent-verification`, 48 `rejected-resolved`, 1
`active`, 1 `accepted-gap`. Coverage remains partial; open correctness residuals plus the
declarations/huge-file performance gap keep **0.4.0 held** with no release, tag, version,
frozen-input, workflow or public-release-asset change.

### Post-audit release disposition — 2026-12-26

The maintainer selected `v0.4.0` as an explicit **pre-release milestone on the 0.x preview line**
(GitHub `--prerelease`, tag and version remain `0.4.0`). The release notes record the 3 confirmed
blockers, 114 confirmed should-fix entries, partial audit coverage, outstanding r3-r6 formal
reruns, r6 exploratory 0/4 results and the declarations/huge-file 4-5% performance hold. The
release adds version metadata, the six P0 LINQPad samples, packaging checks and documentation;
it does not claim that the audit gap or performance hold has been closed.

The final `Version 0.4.0` win-x64 AOT built from `ed88c6a` has SHA-256
`C1384289E7497DC14A592DBFCC3F310B9B602526DF3C692C89E0355A36EA2C94`. A detached 38.78 s
3800X bidirectional A/B vs `74cf97b` matched all four output fingerprints and produced
forward/reverse-folded ratios `version` 1.025x/0.999x, `medium` 1.014x/1.027x,
`declarations` 1.037x/1.032x, `huge-file` 1.043x/1.096x (bidirectional geometric means 1.012x,
1.021x, 1.034x, 1.070x). The medium/declarations/huge-file regressions reinforce the open
performance hold; releasing 0.4.0 as a preview does not waive it.

