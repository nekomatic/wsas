# JSONL Stream and Flat Record Parser

This document describes the line-framing, dedicated flat JSONL parsing, formal BNF syntax, zero-copy fast paths, and byte-level temperature extraction implemented across `JsonlFraming`, `JsonlRecordParser`, `Measurements`, and `JsonlResultWriter` in `WSAS.Core`.

## Stream Framing and Zero-Copy Pipeline

```mermaid
flowchart TD
    Seq["PipeReader ReadOnlySequence (utf8Chunk)"] --> Scan["SequenceReader.TryReadTo('\n')"]
    Scan -->|"No '\n' left & !isCompleted"| TailCheck{"remaining.Length > MaxLineBytes?"}
    TailCheck -->|"Yes"| ErrLen["LineTooLong error"]
    TailCheck -->|"No"| KeepTail["Return consumed to caller; caller calls AdvanceTo(consumed, end)"]
    Scan -->|"No '\n' left & isCompleted"| FinalTail{"!remaining.IsEmpty?"}
    FinalTail -->|"Yes"| DispatchFinal["TryDispatchLine (MaxLineBytes guard, stripTrailingCr = false)"]
    FinalTail -->|"No"| Done["Return consumed = End"]
    Scan -->|"Line found"| DispatchLine["TryDispatchLine (MaxLineBytes guard, stripTrailingCr = true)"]
    DispatchLine --> SegCheck{"lineSequence.IsSingleSegment?"}
    DispatchFinal --> SegCheck
    SegCheck -->|"Yes (Zero-copy fast path)"| FastSpan["Slice FirstSpan directly as ReadOnlySpan"]
    SegCheck -->|"No & length <= 1024 B"| StackCopy["Copy to stackalloc byte buffer"]
    SegCheck -->|"No & length > 1024 B"| PoolCopy["Rent private WsasCoreBufferPools.LineBuffers array and copy"]
    FastSpan --> EmptyCheck{"lineSpan.IsEmpty?"}
    StackCopy --> EmptyCheck
    PoolCopy --> EmptyCheck
    EmptyCheck -->|"Yes"| SkipEmpty["Skip empty EOL without incrementing recordsProcessed"]
    EmptyCheck -->|"No"| RecordCap{"recordsProcessed >= MaxRecords?"}
    RecordCap -->|"Yes"| ErrCap["RecordLimitExceeded error"]
    RecordCap -->|"No"| FlatParse["JsonlRecordParser.TryParseLine"]
```

`JsonlFraming.ProcessChunk` separates physical stream framing from JSON object validation. Every line is scanned up to `\n` (`0x0A`), optional trailing `\r` (`0x0D`) is stripped when `\n` was matched, and truly empty lines are skipped without incrementing `recordsProcessed` while still advancing `physicalLineNumber` for accurate error attribution.

| Stage | Fast Path (Zero-Copy) | Fallback Path (Bounded Copy) | Limit / Guard |
|---|---|---|---|
| Line framing (`JsonlFraming`) | `lineSequence.IsSingleSegment` slices `FirstSpan` directly | `stackalloc byte[lineLength]` (`<= 1,024` B) or private `WsasCoreBufferPools.LineBuffers` (`> 1,024` B) | `MaxLineBytes` (default `1,024`), `MaxRecords` (default `1,000,000,000`) |
| `stationName` extraction (`JsonlRecordParser`) | `!reader.ValueIsEscaped` slices `reader.ValueSpan` directly | `reader.CopyString(unescapeScratch)` into caller `stackalloc byte[600]` | Escaped `<= 600` B, unescaped `1..100` UTF-8 B |
| `temperature` extraction (`JsonlRecordParser`) | `reader.ValueSpan` slices raw UTF-8 numeric bytes directly | None (numbers never contain JSON escapes) | Mandatory `[-99.9, 99.9]` with 1 fractional digit |

## Formal Grammar (BNF)

```mermaid
flowchart LR
    Stream["input-stream"] --> Start["Optional leading eols (no BOM, no whitespace)"]
    Start --> Recs["input-records separated by eols (LF or CRLF)"]
    Recs --> Obj["'{\"stationName\":' station-name ',\"temperature\":' temperature '}'"]
    Recs --> End["Optional trailing eols before eof"]
    Out["output-stream"] --> OutRec["'{\"stationName\":' station-name ',\"min\":' T ',\"mean\":' T ',\"max\":' T '}' lf"]
```

The input and output JSONL streams enforce a strict, compact, fixed-order grammar with zero UTF-8 BOM (`0xEF 0xBB 0xBF`), zero structural whitespace, and explicit boundary rules.

```bnf
; --- Primitives and Delimiters (UTF-8, NO BOM, ZERO structural whitespace) ---
; <eof> = end of TCP/HTTP request body stream (0 remaining bytes).
; UTF-8 BOM (%xEF %xBB %xBF) and bare CR (%x0D not followed by %x0A) are invalid outside string escapes.
<lf>            ::= %x0A
<crlf>          ::= %x0D %x0A
<eol>           ::= <lf> | <crlf>
<eols>          ::= <eol> | <eol> <eols>
<digit>         ::= "0" | "1" | "2" | "3" | "4" | "5" | "6" | "7" | "8" | "9"
<nonzero-digit> ::= "1" | "2" | "3" | "4" | "5" | "6" | "7" | "8" | "9"

; --- JSON Value Rules ---
; Temperature in [-99.9, 99.9] with ALWAYS exactly 1 fractional digit (no '+', no exponent, no leading zero like 09.1)
<temp-int>      ::= "0" | <nonzero-digit> | <nonzero-digit> <digit>
<temperature>   ::= [ "-" ] <temp-int> "." <digit>

; Valid RFC 8259 UTF-8 JSON string:
; - Raw escaped body inside quotes <= 600 bytes
; - Unescaped UTF-8 value = 1..100 bytes
; - Whitespace inside the value normalizes 1-to-1 to ASCII space (0x20) without trimming or collapsing
<station-name>  ::= '"' <rfc8259-utf8-string-body-1-to-100-unescaped-bytes> '"'

; --- Single Input Record (Fixed Property Order and Zero Structural Whitespace) ---
; Begins literally with '{"stationName":"', followed by ',"temperature":' right after the closing quote,
; and ends literally with '}' immediately after <temperature>.
<input-record>  ::= '{"stationName":' <station-name> ',"temperature":' <temperature> "}"

; --- Input JSONL Stream (Boundaries and Inter-Record Delimiters) ---
; Beginning of stream: <eof>, leading <eols>, or immediate <input-record> (no BOM, no leading whitespace).
; Between elements   : 1 or more <eol> delimiters (LF and CRLF may mix; whitespace-only lines forbidden).
; End of stream      : optional trailing <eols> immediately before <eof> (trailing bare CR or whitespace forbidden).
<input-stream>  ::= <eof>
                  | <eols> <eof>
                  | [ <eols> ] <input-records> [ <eols> ] <eof>
<input-records> ::= <input-record>
                  | <input-record> <eols> <input-records>

; --- Output JSONL Stream (Sorted Ascending by Normalized stationName) ---
; Beginning of stream: immediate first <output-record> or <eof> when empty (no BOM, no leading EOLs).
; Between and after  : always a single LF ("\n") after every <output-record>, ending with <eof>.
; Output temperatures normalize "-0.0" to "0.0" (negative zero is never emitted).
<output-stream> ::= <eof>
                  | <output-records> <eof>
<output-records>::= <output-record> <lf>
                  | <output-record> <lf> <output-records>
<output-record> ::= '{"stationName":' <station-name>
                    ',"min":' <temperature>
                    ',"mean":' <temperature>
                    ',"max":' <temperature>
                    "}"
```

| Stream / Record Rule | Accepted | Rejected (`ErrorCode`) |
|---|---|---|
| Stream start | `{`, `\n`, `\r\n`, or empty `<eof>` | UTF-8 BOM, leading spaces/tabs, bare `\r` (`MalformedJson`) |
| Between records | `\n` or `\r\n` (1 or more; mixable) | `{...}{...}`, `{...} {...}`, bare `\r`, `"   \n"` (`MalformedJson`) |
| Stream end | Optional `\n` / `\r\n` before `<eof>` | Truncated JSON, trailing whitespace, trailing bare `\r` (`MalformedJson`) |
| Object properties | `{"stationName":"...","temperature":...}` | Swapped keys, extra spaces, unknown or duplicate keys (`MalformedJson`) |

## Flat Positional Record Parsing and Temperature Extraction

```mermaid
sequenceDiagram
    participant Frame as JsonlFraming
    participant Parser as JsonlRecordParser
    participant Reader as Utf8JsonReader (stack)
    participant Temp as Measurements.TryParseTenths

    Frame->>Parser: IJsonlLineConsumer (SessionLineConsumer) -> TryParseLine(utf8Line, lineNumber, unescapeScratch)
    Parser->>Parser: Check prefix '{"stationName":"'
    Parser->>Reader: Read StartObject -> PropertyName("stationName") -> String
    alt ValueIsEscaped == false
        Parser->>Parser: stationUtf8 = reader.ValueSpan (zero-copy)
    else ValueIsEscaped == true
        Parser->>Reader: CopyString(unescapeScratch)
    end
    Parser->>Parser: Check literal ',"temperature":' + sign/digit start
    Parser->>Reader: Read PropertyName("temperature") -> Number
    Parser->>Parser: Check exact trailing '}' at utf8Line.Length - 1
    Parser->>Temp: TryParseTenths(reader.ValueSpan)
    Temp-->>Parser: short temperatureTenths [-999..999]
```

`JsonlRecordParser.TryParseLine` validates record layout in a single forward pass without allocating strings, dictionaries, or AST nodes. Positional slice checks guarantee zero structural whitespace and fixed property order, while the stack-only `Utf8JsonReader` ref struct validates RFC 8259 string escaping and JSON number tokens directly on `ReadOnlySpan<byte>`.

Once `reader.ValueSpan` isolates the raw ASCII bytes of `<temperature>`, `Measurements.TryParseTenths` extracts the value in fixed-point integer tenths (`[-999, 999]`) using direct byte arithmetic:

| Step in `TryParseTenths` | Rule Enforced | Example / Outcome |
|---|---|---|
| Optional `-` prefix | Rejects `+` and bare `-` | `"-12.3"` sets `negative = true`; `"+1.0"` fails |
| 1-2 whole digits (`0..99`) | Rejects illegal leading zeros (`00.0`, `01.5`) | `"9"` -> `whole = 9`; `"09.1"` fails |
| Mandatory `.` + 1 digit | Rejects integers (`12`), trailing dot (`12.`), >1 decimal (`12.34`), exponents (`1e1`) | `".3"` -> `frac = 3` |
| Tenths assembly | `value = whole * 10 + frac`, negated if `-` (`-0.0` becomes `0`) | `"-12.3"` -> `-123` (`short`) |

## Why a Dedicated Flat Parser Instead of Ready-to-Use JSON Libraries

```mermaid
flowchart TD
    Goal["1,000,000,000 rows (10+ GB), Native AOT, O(unique stations) RAM"] --> Choice{"Parser Strategy"}
    Choice -->|"JsonSerializer.Deserialize / Newtonsoft.Json"| ObjAlloc["Heap DTO + string allocations per row + reflection/metadata"]
    Choice -->|"JsonDocument / JsonNode DOM"| DomAlloc["Pooled/managed DOM nodes + property lookup per row"]
    Choice -->|"Dedicated Flat Positional + Utf8JsonReader"| FlatPath["Zero heap allocation, fixed byte offsets, ref-struct span slice"]
```

Ready-to-use high-level JSON libraries solve a general problem (arbitrary whitespace, arbitrary property order, unknown-property skipping, and object graph materialization) whose runtime cost scales linearly with `1,000,000,000` input lines.

| Criterion | Dedicated Flat Parser (`JsonlRecordParser`) | `JsonSerializer.Deserialize<T>` | `JsonDocument` / `JsonNode` | `Newtonsoft.Json` |
|---|---|---|---|---|
| Per-line heap allocations | 0 bytes (steady state) | DTO + `string` per line | `JsonElement` / DOM overhead | Heavy string, token, and object allocations |
| Property lookup cost | Exact byte prefix / offset checks | Property-name matching table per object | Linear/hashed property scan per object | Dictionary / string property matching |
| Unknown / duplicate fields | Fails fast immediately (`MalformedJson`) | Requires extra converters/options; skips by default | Silent unless manually scanned | Silent unless strict resolver added |
| `stationName` normalization input | Raw UTF-8 `ReadOnlySpan<byte>` (zero-copy) | Forces UTF-16 `string` allocation before hashing | Allocates UTF-16 `string` via `GetString()` | Allocates UTF-16 `string` |
| Native AOT and trimming | Fully compatible, zero reflection | Requires source-gen context | AOT-safe but allocates | Reflection-heavy, poor Native AOT fit |
| Trade-off (Con) | Rejects valid JSON with whitespace or reordered keys | Flexible JSON syntax | Flexible JSON syntax | Flexible JSON syntax |

For this assessment, rejecting arbitrary JSON formatting variation is an intentional simplification (see [assumptions-and-scope-boundaries.md](assumptions-and-scope-boundaries.md)) that turns per-record parsing into fixed-offset UTF-8 validation with zero GC pressure.
