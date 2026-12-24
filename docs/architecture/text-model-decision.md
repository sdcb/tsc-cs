# Text representation decision: UTF-8 storage with explicit UTF-16 semantics

Status: accepted architecture decision for phase one. The first position-map implementation
landed after this research; the implementation notes below distinguish landed pieces from
remaining boundary debt.

Date: 2026-12-22

Oracle: `microsoft/typescript-go` at `89d5d5b2849a0db0957065889ca58536fa6d2e4a`, with the
TypeScript submodule at `5848bc5157b22ff7f4e3369f4645a514a433b15f`.

## Decision

Keep immutable UTF-8 bytes as the canonical storage for source files, raw token and node
slices, line starts, and compiler spans. Keep JavaScript-visible positions in UTF-16 code
units at the diagnostic, source-map, LSP, and public API boundaries. Treat these as two
coordinate systems joined by explicit conversions.

The default engineering rule for this repository is to migrate the pinned Go implementation
line by line unless measured evidence justifies a deviation. The oracle already uses UTF-8
byte storage and byte offsets internally, with UTF-16 conversion at JavaScript-facing
boundaries. No measurement from this repository or the three reference repositories shows
that replacing that model with UTF-16 storage would produce a better correctness and
performance frontier for TypeScriptCS. A full UTF-16 switch is therefore not justified now.

This decision does not make UTF-16 optional at the edges. JavaScript string length,
indexing, diagnostics, and source-map columns are defined in UTF-16 code units. Text that is
lexed as Unicode code points and text that is evaluated as a JavaScript string need separate,
explicit decoding paths. In particular:

- Raw source text stays as UTF-8/WTF-8-compatible bytes and is sliced without copying.
- Internal parser and AST positions stay UTF-8 byte offsets, matching the pinned oracle.
- Decoded identifier names, string values, and template values use a lossless owned byte
  string representation, including the upstream encoding for unpaired surrogates. A .NET
  `string` is produced only at a presentation or host boundary.
- Line and column output remains UTF-16 code units. A byte length is never reported as a
  JavaScript column or string length.

The rest of this document records the evidence, the costs of both choices, and the clean
boundary and experiment plan for reconsidering the decision.

## What the pinned oracle actually does

The common shorthand "Go uses UTF-8 strings" is accurately specified by the pinned code:

- A Go `string` is an immutable sequence of bytes. `len(text)` and every source position is
  byte counts. `internal/core/text.go` defines `TextPos`/`TextRange` in those units.
- `internal/vfs/internal/internal.go` reads file bytes into a Go string without copying.
  `decodeBytes` removes a UTF-8 BOM, converts UTF-16LE/BE input after a BOM through
  `unicode/utf16.Decode`, and otherwise returns the original bytes. Non-BOM input is not
  validated or normalized, so malformed sequences survive in the source string.
- `internal/core/core.go` computes ECMAScript line starts directly over the bytes. LF and CR
  are one byte, CRLF is two bytes, and U+2028/U+2029 are detected as `E2 80 A8/A9`. The stored
  line table contains byte offsets.
- `internal/scanner/scanner.go` reads ASCII bytes directly, decodes non-ASCII sequences with
  `utf8.DecodeRuneInString`, and advances its byte position by the decoded sequence length.
  Malformed UTF-8 yields U+FFFD while advancing through an invalid byte. Unicode identifier
  classification and whitespace checks operate on decoded runes.
- `internal/ast/ast.go` stores `SourceFile.text` as the original byte string and node
  locations as `core.TextRange` byte offsets. The source text is therefore the owner of all
  raw ranges; `scanner.GetTextOfNodeFromSourceText` recovers raw text by slicing it.
- Decoded token values are separate from raw source text. `internal/parser/parser.go` takes
  `scanner.TokenValue()` for identifiers and literal nodes. For example, a string literal
  node holds its cooked value, while raw text is obtained by slicing the source; template
  nodes hold both a cooked `Text` and a raw `RawText`. Escaped identifiers therefore compare
  by their decoded spelling rather than by their source spelling.
- `internal/stringutil/util.go` adds `EncodeJSStringRune`, `DecodeJSStringRune`, and
  `CombineSurrogatePairs`. A lone UTF-16 surrogate, which cannot be encoded as a valid UTF-8
  scalar, is stored in a three-byte WTF-8/CESU-8-style sentinel inside a Go string. Adjacent
  high/low sentinels are combined when separately scanned fragments are joined. JavaScript
  case operations, regex work, literal comparison, and some printers use the JS-string
  decoder; ordinary source scanning uses the Go UTF-8 decoder.
- `internal/ast/positionmap.go` provides bidirectional UTF-8 byte offset to UTF-16 code-unit
  offset mapping. It stores only the positions and cumulative deltas of non-ASCII
  characters: one byte versus one code unit for ASCII, two bytes versus one code unit for
  U+0080..U+07FF, three bytes versus one code unit for U+0800..U+FFFF, and four bytes versus
  two code units for supplementary characters. `internal/core/core.go:UTF16Len` provides the
  direct UTF-16 length calculation used for line columns.
- `internal/scanner/scanner.go:GetECMALineAndUTF16CharacterOfPosition` returns a byte-derived
  line number and a UTF-16 column. Diagnostics, source maps, the LSP protocol, and the public
  API use UTF-16 positions. Persisted content hashes such as incremental `ComputeHash` are
  over UTF-8 bytes. Emitted JavaScript, declarations, JSON, and maps are UTF-8 output.

The upstream design is consequently a byte-oriented compiler with an explicit JavaScript
semantic projection. It does not choose one encoding for every operation.

## What JavaScript actually requires

An ECMAScript String value is a sequence of 16-bit code units. Its `length` and indexed
access count those code units. For example, the JavaScript string `"😀"` has length 2:
it contains the high and low surrogate code units U+D83D and U+DE00. A JavaScript compiler
also accepts strings containing one unpaired surrogate, such as `"\uD800"`, and must not
silently turn it into U+FFFD.

Those are value semantics. Lexical analysis of source text separately deals with Unicode
code points: an astral identifier character is one identifier character even though its
JavaScript string representation occupies two UTF-16 code units. The two views differ:

| Text fragment | Unicode scalar values | UTF-8 bytes | UTF-16 code units |
| --- | ---: | ---: | ---: |
| `a` | 1 | 1 | 1 |
| `é` (U+00E9) | 1 | 2 | 1 |
| `中` (U+4E2D) | 1 | 3 | 1 |
| `😀` (U+1F600) | 1 | 4 | 2 |
| `aé中😀` | 4 | 10 | 5 |

This is why "UTF-8 offsets" and "UTF-16 offsets" are not interchangeable names for one
number. A parser offset in the oracle uses the UTF-8 bytes column; a diagnostic column or
source-map column uses the UTF-16 code units column. A range also needs care: a byte length
is not a UTF-16 character width.

### Escapes, identifiers, templates, and raw text

The distinction between raw source and decoded value appears in several compiler paths:

- An identifier written as `\u0061` denotes the name `a`; keyword recognition, binding, and
  duplicate-name checks compare the decoded spelling. A raw range still covers the six
  source bytes so diagnostics highlight the spelling that the user wrote.
- String and template literal values process escape sequences. Adjacent escaped surrogates
  can form one code point in the cooked value. Template values also normalize CRLF and CR
  line endings to LF, while `RawText` preserves the source spelling.
- Numeric, bigint, and regex tokens can have canonicalized or decoded values alongside their
  original source text. Transformers and printers choose raw text when the original spelling
  must survive and cooked text when semantic value matters.
- Comments and JSX text can need the original bytes copied to output. In the oracle those
  bytes include any malformed UTF-8 present in the input.
- Invalid UTF-8 in source is distinct from a lone surrogate created by an escape. Go's source
  decoder turns malformed source bytes into U+FFFD one byte at a time when iterated; the
  JS-string sentinel is an internal lossless representation for a decoded unpaired
  surrogate. Collapsing both into one decoder loses behavior.

In the current TypeScriptCS bootstrap, `SyntaxNode.Text` and the identifier/literal `Value`
properties default to `SourceText.ToString(span)` over the raw source range. That is adequate
for simple unescaped test cases, and existing tests deliberately check lazy caching. It is
not yet equivalent to the oracle for escaped identifiers and cooked literal values. This is
a correctness gap in the current slice, independent of the storage encoding.

### Line and column mapping

Every line-number calculation in scope must recognize the ECMAScript line terminators CR,
LF, CRLF, U+2028, and U+2029. In a byte-backed source, line starts are byte offsets and the
line number is found by binary search. The UTF-16 column is the number of UTF-16 code units
between the line's byte start and the requested byte offset.

The upstream `PositionMap` avoids rescanning the whole prefix of a line on repeated queries.
It records each non-ASCII character's byte position and accumulated byte-minus-UTF-16 delta,
then converts in either direction with binary search. This matters when diagnostics, LSP
edits, or source maps issue many position queries on long, Unicode-rich files. A lazy map
also avoids its cost for files that never cross a JavaScript-facing boundary.

Conversely, a UTF-16 source makes a line column a subtraction of two UTF-16 offsets. The
offset conversion cost moves from the boundary into loading, scanning, AST raw-text slicing,
and emitting. Neither side eliminates conversion work; they place it at different times.

## Current TypeScriptCS implementation and boundary debt

The bootstrap follows the oracle direction in its core:

- `src/TypeScriptCS.Core/Text/SourceText.cs` owns an immutable `byte[]`, exposes
  `ReadOnlySpan<byte>` slices, stores lines as byte offsets, and now uses a lazy port of the
  upstream `PositionMap` for O(log n) UTF-8/UTF-16 conversion and diagnostic columns.
  `TextSpan` remains a byte span.
- `src/TypeScriptCS.Core/Syntax/Scanner.cs` and `Parser.cs` store byte positions in tokens
  and nodes. The scanner has ASCII byte fast paths and rune-aware non-ASCII checks. The
  comment at the top of the scanner explicitly records that a UTF-16 scanner would require a
  coordinated span migration.
- `src/TypeScriptCS.Core/Emit/CodeWriter.cs` currently accumulates UTF-16 characters in a
  `StringBuilder`, decodes incoming UTF-8 slices into characters, and tracks columns in
  UTF-16 units. `Compilation` converts the completed string back to UTF-8 when writing files.
- Existing tests verify UTF-8 byte spans, UTF-16 columns, astral identifiers, Unicode
  whitespace, invalid-scalar recovery, and UTF-8 writer output.

Several issues should be resolved before any performance conclusion about this model:

1. **Input normalization is incomplete.** `SourceText.FromFile` currently reads raw bytes.
   The pinned VFS strips a UTF-8 BOM and decodes BOM-marked UTF-16LE/BE to UTF-8 before the
   parser sees text. The current scanner skips a leading UTF-8 BOM as trivia, which leaves
   later token positions three bytes higher than the BOM-stripped oracle, and UTF-16 input
   fails. Port the VFS byte decoding at the file-loading boundary, before constructing
   `SourceText`. `FromString` also uses a replacing UTF-8 encoder for any lone surrogate in
   a caller-provided .NET string; keep that host conversion contract distinct from decoding
   JavaScript escapes in source text.
2. **Owned byte views are missing.** `ReadOnlySpan<byte>` is a ref struct and cannot be stored
   in an AST node, token, symbol, or cache. A small immutable view carrying an owner, offset,
   and length is needed for persistent raw slices. It avoids turning every node property
   into a `ToString()` allocation while keeping spans stack-local.
3. **Cooked token values are not implemented yet.** Decoded identifiers and literal values
   need byte-string storage and the two decoders described above. They must not be replaced
   by raw source slices.
4. **Line/column conversion:** resolved at the source-text boundary by the lazy
   `PositionMap` port (commit `cbd775e`), including CR/LF/CRLF/U+2028/U+2029 line starts,
   surrogate pairs, and WTF-8 surrogate sentinels. Source-map and LSP callers still need to
   use these explicitly named conversions rather than assuming offsets share units.
5. **The emit pipeline currently pays two transcoding passes and retains a full char output.**
   A UTF-8 output buffer with direct ASCII and raw-slice copies is a strong later optimization.
   It must keep generated source-map columns in UTF-16 units, so the writer cannot simply use
   byte counts as emitted columns.
6. **Decoder equivalence needs explicit testing.** Go's malformed-UTF-8 handling, BCL
   `Rune.DecodeFromUtf8`, and `Encoding.UTF8` replacement behavior are not interchangeable
   assumptions. Current scanner paths often choose the Go-style one-byte recovery explicitly;
   each call site still needs differential coverage. The known difference between Go and
   BCL replacement granularity is already recorded as D-005 in the `typescript-csharp`
   reference plan.

These are real gaps in the bootstrap, but they concern views, cooked values, loader behavior,
and caching. They do not establish that the source encoding should change.

## What the three reference ports did

The references are read-only evidence from the checkouts available in this workspace on
2026-12-22. They target different oracle commits and runtime versions, so their results are
directional rather than directly comparable.

| Project | Text storage and positions | Slicing and decoding approach | Reported outcome and lesson |
| --- | --- | --- | --- |
| `tsc7-cs` at `107ded1165d9` (2026-10-23) | .NET 11 port using UTF-16 `string` source and UTF-16 code-unit positions; `PositionMap` is deleted. | `ReadOnlySpan<char>` is used for local zero-copy reads and comparisons, with helpers such as `DecodeRuneAt` for surrogate-aware code-point reads. Persistent token text still uses C# strings and `Substring` at some boundaries. | README reports near parity on small projects and about 1.8x tsgo time on an approximately 900k-line project. Its architecture notes also measure parse/allocation hotspots and show that UTF-16 does not remove the need to manage retained string copies. It is a useful working UTF-16 implementation and a performance warning, not proof that UTF-16 storage wins. |
| `typescript-dotnet` at `9e66430d68a3` (2026-10-17) | .NET 10 Linux Native AOT port. Source and internal AST strings retain raw UTF-8/WTF-8 bytes; positions remain byte offsets; `PositionMap` is ported. | `ByteStringView` carries an immutable byte owner, offset, and length for persistent slices. `ByteStringValue` supports borrowed/owned byte text and legacy string owners. `Slice<T>` preserves Go slice ownership. `ByteStringKey` and span comparisons avoid projecting keys on every lookup. | README reports that the initial C# implementation used strings and substrings, creating GC pressure and encoding work; replacing that path with `ByteStringView` and `Slice<T>` was a major part of closing the gap. The documented check-only result is 13.2% slower than Go and check-plus-emit 12.8% slower on VS Code in the best-of-five tuned cohort. Its performance summary records much larger early allocation and memory costs; the byte model alone did not remove them. |
| `typescript-csharp` at `54d02ef2c2a1` (2026-10-10) | .NET 10 Native AOT port using UTF-16 `string` source and UTF-16 code-unit positions; `PositionMap` is not ported. | Reads bytes and decodes them to a UTF-16 string at the VFS boundary. The scanner indexes `char`/`string` and still materializes many token values with `Substring`; `ReadOnlySpan<char>` is not the main persistent AST representation. Helpers decode surrogate pairs explicitly. Its plans delete the Go surrogate-sentinel mechanism and add harness shims where Go counted UTF-8 bytes or code points. | The repository records extensive conformance gates and a performance target, but no comparable paired speed result was found in its README and plan materials inspected here. Its own deviation log records invalid-UTF-8 replacement differences (D-005), a replacement internal-symbol sentinel (D-008), and scanner regex differences involving `pendingLowSurrogate` and bare U+2028/U+2029. This shows that UTF-16 shifts complexity into decoding and helper behavior rather than eliminating it. |

The references agree on two points. UTF-16 is natural for JavaScript string values, and a
local `ReadOnlySpan<char>` view can avoid many `Substring` allocations, as the `tsc7-cs`
scanner demonstrates. They disagree on the source and position model. The most
performance-documented port reached its closest result after moving its hot text path back
to borrowed UTF-8 bytes, Go-like spans, and byte keys. Its measurement did not use our pinned
oracle, machine, compiler coverage, or runtime settings, so it cannot settle TypeScriptCS by
itself.

## Tradeoffs in detail

### Memory and cache behavior

For typical TypeScript source, ASCII dominates. A UTF-8 byte source uses half the payload
bytes of a UTF-16 character array for ASCII and UTF-8 code-point data; Latin-1 characters
are two bytes in both encodings; common CJK code points use three bytes in UTF-8 versus two
in UTF-16; supplementary characters use four bytes in both (one four-byte UTF-8 rune versus
two UTF-16 code units). A project with substantial CJK source can therefore favor UTF-16 in
raw size, while an ASCII-heavy compiler codebase favors UTF-8. The active benchmark corpus
must include both shapes rather than assume the answer from English source alone.

Memory also includes duplicate values. If a file is held both as input bytes and as a
decoded UTF-16 string, both buffers are live during the transition. If AST nodes copy
`Substring` values for identifiers, literals, and comments, those objects add headers,
allocation pressure, and GC tracing. Borrowed byte views avoid copies for simple unescaped
tokens; decoded names that need normalization still need owned storage or interning. A
UTF-16 `ReadOnlySpan<char>` saves copies only while the caller is using it; it cannot itself
be the retained field in a node.

.NET GC behaves differently from Go's collector. Fewer large allocations and less allocated
traffic usually reduce pause and marking cost, but a byte-oriented implementation that
eagerly creates strings for every identifier can erase the advantage. The result depends on
ownership design as much as encoding. Measurements should record allocated bytes, gen0/1/2
collections, GC pause time, heap peak, and working set alongside wall time.

### CPU, hashing, and lookup

UTF-8 storage avoids whole-file decoding and lets scanners make progress on ASCII bytes. A
byte-oriented writer can copy raw literal and comment slices directly into the output
buffer. C# provides optimized span operations, `SearchValues<byte>`, `u8` literals, and SIMD
helpers, so a careful implementation is not inherently slow on ASCII or Unicode.

UTF-16 storage makes ordinary character indexing and Unicode code-unit arithmetic direct and
lets BCL string hashing and comparisons run on the representation used by symbol
dictionaries. It pays a conversion at file load and another at file/stdio output. Those
conversions are heavily optimized BCL operations, but they still touch every byte once and
allocate a second buffer.

Identifier lookup is a separate cost center. In a byte model, symbol tables need a stable
byte key, a byte content hash, and span-based comparisons. `Dictionary<string,T>` does not
directly accept arbitrary UTF-8 spans. The reference `typescript-dotnet` solves this with
`ByteStringKey` and alternate lookup support. A faster design can intern names or assign
symbol IDs at the binder boundary, which amortizes or eliminates repeated byte hashing
without changing source storage. Benchmarking raw string lookup without interning may
misattribute an algorithmic cost to the encoding. The UTF-16 side has the complementary
advantage that .NET string comparers can support alternate `ReadOnlySpan<char>` lookups
without allocating a key; a test needs to show whether that saving outweighs load/output
transcoding and retained string allocation on the real workload.

### AOT and JIT

The repository's current product default is .NET 11 Native AOT for short-lived CLI runs.
Experiment 0002 in this repository measured much lower startup and peak memory for AOT than
CoreCLR Workstation or Server GC on the bootstrap workloads. Native AOT compiles a fixed
native image: there is no runtime JIT tiering or dynamic profile-guided optimization to
reshape a hot UTF-8 decode loop after observing real inputs. Code structure, inlining, BCL
helpers, and generic instantiations therefore need deliberate attention.

CoreCLR has tiered JIT and dynamic PGO, which can optimize hot scanner and lookup paths for
their actual branches. It is a credible product mode for a long-lived language server or
watch process where startup can be amortized. Its larger startup cost is a poor default for
one-shot compiles. Both runtimes can optimize `ReadOnlySpan<T>` loops and bounds checks, and
both rely on the same BCL UTF-8/UTF-16 implementations. Representation comparisons must run
on both when a workload is relevant to both modes; results from Native AOT should not be
treated as JIT results or vice versa.

The .NET 11 reference surface inspected here provides `Rune.DecodeFromUtf8`, `SearchValues`,
`ReadOnlySpan<char/byte>`, `Utf8JsonReader`/`Utf8JsonWriter`, `ArrayBufferWriter<byte>`, and
UTF-8 string literals. It does not provide a general-purpose immutable owned UTF-8 string
type comparable to Go's `string`. TypeScriptCS must therefore own a small, explicit view and
key abstraction if it keeps bytes internally. That is a real implementation cost, but a
bounded one with a working reference design.

## Recommendation

Adopt the following model for the next implementation waves:

1. **Source and positions stay UTF-8.** `SourceText` owns immutable bytes, `TextSpan` and
   token/node locations are byte ranges, and line tables contain byte offsets. Port the
   pinned VFS byte decoding (BOM stripping and UTF-16 BOM decoding) before parsing. Do not
   store both a byte copy and a UTF-16 copy of an ordinary source file.
2. **Persistent slices use an owned view, not a stored `Span`.** Add or standardize a small
   immutable UTF-8 slice type carrying owner, offset, and length. Use `ReadOnlySpan<byte>`
   only for call-local work. Grow the equivalent of the reference `ByteStringView` only as
   needed by actual parser/emitter paths.
3. **Decoded JS strings use the upstream lossless byte semantics.** On first need, implement
   the separate Go-UTF-8 decoder and JS-string codec, including `EncodeJSStringRune`,
   `DecodeJSStringRune`, `CombineSurrogatePairs`, and the case/escape behavior that depends
   on them. Cooked identifiers and literals must not silently use raw slices or `Encoding.UTF8`
   replacement. Keep `string` materialization at diagnostics, tests, and host boundaries.
4. **Keep UTF-16 as a boundary measure.** The lazy `PositionMap` port is now in place for
   diagnostics. Reuse it for source maps, LSP, and API, and give conversion APIs names that
   state their units (`Utf8Offset`, `Utf16Column`, or equivalent). Do not let callers infer
   units from a bare `int` or compare a byte span length to a JavaScript column.
5. **Optimize the byte writer only after correctness is established.** Once the emitter has
   coverage comparable to the scanner/parser slice, a pooled UTF-8 buffer can replace the
   current `StringBuilder` decode/encode round trip. Preserve UTF-16 column tracking for
   source maps by counting emitted code units separately from emitted byte length.
6. **Keep runtime choices separate from the text decision.** Continue using Native AOT as
   the short CLI default while it wins the paired measurements. Keep CoreCLR with Server GC
   and dynamic PGO in the long-lived/LSP experiment track. Neither result changes the stored
   text unit by itself.

The strongest reason to stay byte-backed is fidelity, not an assumed C# speed win. Go's
raw source bytes, malformed-input recovery, raw-emit behavior, byte ranges, and JS-string
sentinel are all observable at some layer. A UTF-16 source representation loses arbitrary
malformed source bytes unless it keeps a raw byte sidecar. That sidecar would restore the
byte memory and add a second position system, while a pure UTF-16 model would require an
explicit compatibility decision for invalid input. The line-by-line rule therefore favors
UTF-8 storage until an experiment demonstrates a worthwhile advantage that cannot be
obtained by fixing views, decoding, and writer allocations.

## Migration boundary if UTF-16 is later chosen

If a later measured experiment chooses UTF-16 storage, switch one coherent unit across the
compiler. Mixing byte spans and character spans inside one syntax tree is a correctness and
maintenance hazard.

| Layer | Required change at the boundary |
| --- | --- |
| Loader and source owner | Decode BOM-marked UTF-16 and UTF-8 input into one owned UTF-16 source per the oracle; decide how malformed UTF-8 and raw-byte comment/literal copying will be preserved. A raw-byte sidecar is required for byte-exact raw copying of malformed source unless that divergence is explicitly accepted. |
| Source types and spans | `SourceText`, line starts, `TextSpan`/`TextRange`, token positions, and node locations become UTF-16 code-unit offsets. Remove byte/character dual accessors from the normal path. |
| Scanner, parser, text helpers | Scan `char`/code-unit offsets, advance two units for a valid surrogate pair and one for an unpaired surrogate, and keep a separate rune decoder for Unicode classification. Port regex and escape behavior rather than dropping upstream surrogate bookkeeping. Preserve raw and cooked values with owner-offset-length views. |
| AST, binder, and checker | Raw text views and cooked values use UTF-16 slices/strings. Symbol and cache keys use the new normalized spelling. All hashes and persisted signatures still encode UTF-8 before hashing. |
| Emitter and source maps | Use a UTF-16 text buffer or views, encode once at file/stdio output, and let generated/source columns be UTF-16. Recheck raw literal/comment output, line terminators, and source-map `sourcesContent` bytes. |
| Diagnostics, LSP, API | Remove boundary conversions where both sides are UTF-16. Wire JSON remains UTF-8, and invalid/unpaired surrogate handling at JSON and public API edges needs explicit tests. |
| Harness and tests | Keep official expected output unchanged. Convert oracle dumps at an explicit adapter, and account for any place where a Go baseline counts UTF-8 bytes or Unicode scalar values while a UTF-16 implementation naturally counts code units. |

The migration cut must include `SourceText -> scanner -> parser/AST -> binder/checker ->
transforms/printer/source maps -> diagnostics/API` in one verified branch. An interface that
converts at every node access would combine the costs of both models and should be treated
as a prototype only.

## Tests required before either model is judged

Correctness is the first gate. Add differential tests against the pinned Go oracle before
timing any variant:

- **Unit conversion table:** ASCII, 2-byte, 3-byte, 4-byte, combining marks, flags, and
  supplementary identifiers. Check token starts/ends, node spans, diagnostic spans, line
  numbers, UTF-16 columns, reverse mapping from line/column to offset, and round trips.
- **Line endings:** LF, CR, CRLF, U+2028, and U+2029 in trivia, comments, strings, templates,
  and between tokens, including trailing and empty files.
- **Cooked versus raw values:** escaped identifiers (`\u0061`, `\u{61}`, astral escapes),
  escaped keywords, private identifiers, string escapes with lone high/low surrogates,
  adjacent high+low escapes, raw astral characters, mixed raw and escaped surrogate pairs,
  template CRLF normalization, and template `RawText`.
- **Regex and Unicode:** non-BMP regex literals and flags, character classes, escaped
  surrogates, Unicode/Unicode-set modes, Unicode whitespace, and bare U+2028/U+2029.
- **Input bytes:** UTF-8 BOM, UTF-16LE/BE BOM, odd trailing UTF-16 byte, invalid UTF-8
  sequences (truncated, overlong, lone continuation, encoded surrogate, out-of-range lead),
  NUL bytes, and binary-file detection. Confirm exact diagnostic codes, spans, messages, and
  raw output bytes.
- **Emit boundaries:** raw unescaped/non-ASCII identifiers and literals, comments, declaration
  and JS output, `sourcesContent`, generated/source-map columns, source-map JSON escaping,
  and output-file hashes. Add a non-ASCII fixed vector for incremental XXH3 hashing so a
  UTF-16 encode-before-hash bug cannot pass a self-consistent test.
- **Oracle conformance:** run a focused manifest covering Unicode/escape/template/regex/
  malformed-input cases first, then the full pinned compiler and conformance corpus as
  coverage grows. Compare exit status, canonical diagnostics, emitted relative file set, and
  every output byte. Never update official expected output to fit the candidate.
- **Runtime modes:** run the same tests on managed CoreCLR and published Native AOT so ref
  struct use, trimming, and platform encoding differences cannot hide behind one runtime.

Useful property tests compare our decoders and position helpers directly with a small Go
oracle executable over all valid UTF-8 sequences and a generated malformed-byte corpus. This
is faster and more exhaustive than trying to infer decoder equivalence from end-to-end
diagnostics alone.

## Benchmark plan

Follow `AGENTS.md` and `docs/research/benchmark-design.md`: performance samples run on a quiet
machine with builds, agents, and other profiling jobs stopped; every timed run must pass the
same oracle output gate; workloads must have equal implemented coverage.

Measure the following corpora, keeping input text and compiler features matched between
variants:

1. **ASCII-heavy real TypeScript:** bundled libraries and a real medium project once the
   candidate supports the same checking and emit phases as the oracle. A synthetic
   ASCII-heavy project is not a substitute for a real package graph.
2. **Unicode-rich variants:** the same fixtures transformed to contain 2-byte, 3-byte, and
   4-byte text in identifiers, literals, comments, and paths; CJK-dominant and emoji-heavy
   proportions should be separate rows because UTF-8 and UTF-16 trade places there.
3. **Escape-heavy and surrogate-heavy inputs:** unicode-escaped identifiers, string literals
   with escaped surrogate halves, templates, and regexes. These exercise cooked values and
   the JS-string codec, which raw-file copying benchmarks miss.
4. **Shape extremes:** one large file with long lines (position-map stress), many small files
   (loading and allocation overhead), diagnostics-heavy failures, source maps enabled, and
   declaration emit. The existing `medium`, `declarations`, and `huge-file` harness cases are
   smoke inputs until their coverage is equal to the oracle.

For each corpus, report wall time, process CPU time, CPU/wall ratio, peak working set, live
heap and peak GC heap, allocated bytes, gen0/1/2 counts and GC pause time, input/output byte
counts, and phase timings for load/decode, scan, parse, bind, check, transform, emit, and
write. Run cold and warm filesystem cases separately. Include repeated identical-oracle
noise controls and paired distributions rather than only the best run.

Also run small isolated microbenchmarks for byte-to-rune decoding, UTF-16 decoding, hashing,
identifier-key lookup, line/column conversion, and raw-slice output in both CoreCLR and
Native AOT. Microbenchmarks explain where a difference comes from; they do not replace the
paired end-to-end gate.

## Reversible experiment plan

1. **Freeze the baseline.** Record the current commit, SDK/runtime, oracle hash, harness
   settings, and the four bootstrap smoke results. Keep expected outputs and the oracle
   checkout untouched.
2. **Complete the byte-model contract first.** Add the input normalization tests, decoder
   differential oracle, byte-view type, cooked/raw value split, and lazy position mapping.
   This work is required for correctness under the current architecture and supplies a
   fair byte-model baseline.
3. **Measure a materializing byte baseline and an optimized byte path separately.** Compare
   eager `ToString`/`Substring` callers against borrowed byte views and direct byte output.
   This isolates the benefit of ownership and allocation fixes from the encoding choice.
4. **Build a UTF-16 prototype on a separate branch/worktree.** Start from the same compiler
   slice and port the scanner/AST/parser/emitter together so mixed units never enter the
   prototype. Use the same public behavior and test harness. If the compiler surface has
   grown, reuse the full frozen conformance corpus and compare equal-coverage variants.
5. **Run the paired matrix.** Use identical inputs, same .NET 11 binaries, alternating order,
   quiet-machine runs, output gates on every pair, and both CoreCLR and Native AOT where
   relevant. Compare phase profiles, allocations, memory, and end-to-end results. Preserve
   the prototype patch and raw reports even if rejected.
6. **Apply a decision rule.** A UTF-16 switch requires repeatable evidence that the byte
   model's remaining cost is a limitation of representation rather than an avoidable view,
   allocation, lookup, or write-path cost, after those fixes have been tried. The switch
   must pass byte-exact correctness, explain malformed-input and raw-output behavior, and
   improve the practical frontier without relying on a single synthetic case or a tuned
   runtime-only anomaly. Otherwise retain UTF-8 and record the negative result under
   `docs/history/experiments/`.

Rollback is straightforward: the prototype lives on an isolated history, the official oracle
and baselines remain unchanged, and no persisted compiler file format has to change to
reverse the text representation. That keeps the experiment cheap while the bootstrap
compiler is still small and makes the decision reviewable on evidence rather than on the
appeal of C#'s native `string` type.
