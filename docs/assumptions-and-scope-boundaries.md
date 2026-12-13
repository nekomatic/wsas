# Assumptions and Scope Boundaries

This document lists the explicit and implicit assumptions, scope boundaries, and deliberate simplifications that govern the Weather Station Aggregation Service, its test client, and its local execution environment. As a foundational assumption, this project is a **non-production proof of concept (POC)** built with the help of an **AI agentic system within the limits of a low-tier personal subscription (under GBP 20/month)**. Its primary goal is to **demonstrate an architectural approach** for services that must handle large volumes of data per request -- rather than to showcase final code quality or ASP.NET Core streaming capabilities -- and the actual code/core remains **subject to manual refactoring**, trading production operational features for deterministic behavior, architectural clarity, and simplicity.

## Station Names, Scripts, and Text Rules

```mermaid
flowchart LR
    Raw["UTF-8 Station Name (1 to 100 bytes)"] --> Scripts["Left-to-Right Scripts Only"]
    Scripts --> Fold["Culture-Invariant Lowercase + 1-to-1 Space"]
    Fold --> Bucket["Case-Insensitive Aggregation"]
    Raw --> Camel["Word-Boundary Camel Case + Ordinal Sort"]
```

- **Left-to-right scripts only:** Station names are assumed to use left-to-right characters representable in UTF-8 within `1` to `100` bytes, covering Latin, extended Latin, Cyrillic, Greek, and horizontal East Asian text. Right-to-left scripts, bidirectional text runs, and explicit directional formatting controls are out of scope.
- **Precomposed Unicode and ordinal sorting:** Input station names are expected to arrive in consistent precomposed Unicode form without on-the-fly canonicalization. Case folding and Camel Case conversion follow culture-invariant rules, and final output sorting uses strict ordinal comparison rather than locale-specific collation.
- **Printable text expectation:** Station names are expected to contain printable characters and whitespace. Beyond enforcing valid UTF-8 sequences and rejecting unescaped JSON control syntax, the service does not scan for or reject invisible or non-printable Unicode characters in order to keep the parsing loop fast.
- **Exact whitespace preservation inside names:** Individual whitespace characters inside a station name are converted 1-to-1 into standard ASCII spaces without collapsing consecutive spaces and without trimming leading or trailing spaces. As a result, names differing only in spacing (including whitespace-only names within `1` to `100` bytes) remain valid and distinct by length.
- **Word-boundary rules for Camel Case:** Letters and digits continue an active word (with the first letter uppercase and remaining letters lowercase). Apostrophes (ASCII `U+0027` and typographic `U+2019`) preserve the word-start state so names like `st. john's` normalize to `St. John's` while a leading apostrophe before a word still capitalizes the following letter. Whitespace and all other punctuation reset the boundary so the next letter begins a new capitalized word.

## Input Format, Temperature Rules, and Validation

```mermaid
flowchart TD
    Start["Stream Start (no BOM, no leading spaces)"] --> Frame["Lines Separated by LF or CRLF (<= 1,024 bytes)"]
    Frame --> Record["Compact JSON: stationName first, temperature second"]
    Record --> Temp["Temperature in [-99.9, 99.9] with 1 fractional digit"]
    Temp --> Eof["Optional Trailing Newline at End of Stream"]
    Frame -->|"First invalid line"| Fail["Fail Fast (Error Code + Physical Line Number)"]
```

- **Strict compact single-line JSON layout:** Every input record must place `"stationName"` first and `"temperature"` second with zero extra fields, zero duplicate fields, and zero structural whitespace around braces, colons, or commas.
- **Stream start boundaries:** Input streams must begin directly with a record, one or more empty line breaks, or an empty end-of-stream. A UTF-8 byte order mark, leading whitespace, and leading bare carriage returns are rejected.
- **Line delimiters and empty lines:** Adjacent records must be separated by one or more Unix (`LF`) or Windows (`CRLF`) line endings, which may mix within the same stream. Truly empty lines are skipped without counting as processed measurements (while still advancing the physical line counter for accurate error reporting), whereas bare carriage returns, unseparated objects on one line, and whitespace-only lines are rejected.
- **Stream end boundaries:** A trailing line ending after the final record is optional. Truncated JSON objects, trailing whitespace, or a trailing bare carriage return before end-of-stream are rejected.
- **Escaped name and line-length bounds:** Escaped JSON station-name content inside quotes may not exceed `600` bytes (and must decode to `1..100` UTF-8 bytes), and framed input lines before the newline may not exceed `1,024` bytes by default (configurable up to `1,048,576` bytes).
- **Mandatory single fractional digit for temperatures:** Every input and output temperature falls within `-99.9` to `99.9` with always and exactly one fractional digit (`-0.0` normalizes to `0.0`). Integer-only numbers, multi-decimal numbers, scientific notation, leading `+` signs, missing leading digits, and illegal leading zeros are rejected.
- **Fail-fast validation with no dead-lettering:** Processing halts immediately on the first invalid line and returns a structured problem response with the error code and 1-based physical line number rather than skipping bad records or returning partial results.
- **Canonical output format:** Output is UTF-8 without a byte order mark, sorted ascending in ordinal order by normalized station name, formatted with zero structural whitespace, and terminated after every record (including the last) by a single Unix newline. Empty or line-break-only inputs produce an empty `0`-byte output.

## Request Streaming, Response Delivery, and In-Memory Bounds

```mermaid
flowchart LR
    Upload["Streamed Upload (up to 1B rows / 200 GB)"] --> RAM["Single-Process In-Memory Aggregation (no disk spill)"]
    RAM -->|"Soft assumption <= 5,000 stations"| Payload["Single-Payload Sorted Response (~400 to 780 KB)"]
    RAM -->|"Hard safety cap = 100,000 stations"| Guard["Arbitrary Cardinality Flood Guard"]
```

- **Standard HTTP framing signals end-of-stream:** No custom payload sentinel line is used; standard HTTP/1.1 chunked transfer encoding, `Content-Length`, or HTTP/2 stream termination signals end-of-stream cleanly.
- **One dataset per request and clean abort on disconnect:** Each upload request represents one complete dataset aggregated on the fly and emitted sorted after end-of-stream. Premature client disconnects or cancellations abort the session and discard all intermediate state instead of returning partial aggregates.
- **No retry or resume functionality:** Failed, canceled, or disconnected requests are not resumable. No checkpoints, byte offsets, or intermediate station state are saved across requests, and neither the client nor the service performs automatic retries; recovering from a failure requires sending the entire stream again from the beginning.
- **Single-process in-memory aggregation:** Every request aggregates unique stations strictly in memory inside a single process without spilling to disk, external merge-sorting, database persistence, or multi-node distribution.
- **Soft unique-station assumption (`5,000` stations):** Real workloads are softly assumed never to exceed `5,000` unique weather stations (not enforced at runtime). At roughly `80` bytes per typical output line (`156` bytes worst-case for a `100`-byte unescaped name), `5,000` stations produce around `400 KB` typically (`780 KB` worst-case unescaped), which is small enough to justify returning the sorted response as a single payload without needing to investigate or support response streaming.
- **Arbitrary hard station limit (`100,000` stations):** At runtime, the service enforces a much higher hard limit of `100,000` unique stations by default (configurable up to `10,000,000`) solely as a coarse safeguard against unbounded memory floods. This `100,000` limit was chosen arbitrarily without sizing or balancing against available memory, CPU cores, or network bandwidth on the target platform.
- **Exact fixed-point math and tie-break default:** Temperatures are accumulated as exact integer tenths using `64`-bit integer sums (`long`), and mean values are rounded to one decimal place using round-half-away-from-zero by default (with round-half-to-even optionally configurable).
- **Operational streaming and timeout bounds:** Default service settings support up to `1,000,000,000` records and `200 GB` request bodies while keeping active slow-loris protection enabled (`1,024` bytes per second minimum rate after a `30`-second grace period), alongside a `30`-second request-headers timeout, `130`-second keep-alive timeout, and `120`-second graceful shutdown window (`130`-second container stop grace period).
- **Core engine buffer ownership and sequential usage:** Callers feeding chunks into the aggregation engine must not mutate a chunk's backing memory while it is being processed, and must drive each session sequentially (concurrent overlapping operations on the same session are rejected).

## Security, Transport, and Observability

```mermaid
flowchart TD
    Client["Client (Plain HTTP)"] -->|"X-Api-Key header"| Auth["All Routes Protected (Fail-Closed Startup)"]
    Auth -->|"Rejected before body read"| Unauth["401 Unauthorized"]
    Auth -->|"Authorized"| Routes["Standard Route (0% timing overhead) or Opt-In Metrics Route"]
    Routes --> Logs["Boundary-Only Logs to stdout (no container log files)"]
```

- **Plain HTTP transport only:** All local and containerized traffic uses unencrypted HTTP; TLS termination is out of scope for this proof of concept.
- **Single shared static API key with zero anonymous bypass:** One shared static API key protects every HTTP route (aggregation, metrics, health check, and development API schema) using constant-time hash comparison before reading request bodies. Multi-tenant keys, key rotation, role-based access control, and per-client rate limiting are out of scope.
- **Fail-closed startup key validation:** Leading and trailing whitespace around the configured key is trimmed at startup; the service then refuses to start if the key is empty, contains interior whitespace, control, or non-ASCII characters, or exceeds the configured header byte limit (`MaxHeaderBytes`, `256` bytes by default, configurable from `16` to `4,096`). Keys shorter than `32` characters trigger a startup warning.
- **Opt-in metrics route isolation:** The primary aggregation route runs with zero timing instrumentation overhead and returns strictly the sorted station lines. Detailed timing telemetry and a trailing metrics JSON line are emitted only when callers target the dedicated opt-in metrics route.
- **Boundary-only logging to standard output:** Structured log events are emitted only at service lifecycle and request boundaries (never per measurement line and never logging API keys). Inside the container, all logs write to standard output with no in-container rolling log files, relying on Docker's log rotation cap and manual host log export when needed (no automated host log-collection daemon is installed).

## Test Client, Packaging, and Local Host Environment

```mermaid
flowchart LR
    ClientApp["Standalone Native AOT Client (Built-In 636-Entry Station List)"] -->|"Random JSONL Stream"| ServiceContainer["Non-Root Linux Container (Secrets Mounted Read-Only)"]
    Host["Windows 10/11 x64 + Docker Desktop + PowerShell"] -->|"Dynamic Port + Local Scripts"| ServiceContainer
```

- **Synthetic test client and ephemeral unit tests:** The test client is a standalone synthetic stream generator backed by an embedded `636`-entry station dataset (`106` stations across casing variants) rather than an arbitrary file uploader. Client unit tests run against an in-memory filesystem abstraction so test execution creates zero files on disk.
- **Asymmetric compilation targets:** The web service is analyzed for Native AOT compatibility but packaged in Docker as a framework-dependent Linux container running as a non-root user, whereas the test client compiles as a standalone Native AOT executable with invariant globalization and zero third-party or sibling project dependencies.
- **Windows host and Docker Desktop environment:** Local automation scripts assume Windows `10` or `11` (`x64`) with Docker Desktop running in Linux-containers mode and Docker Compose available directly on the PowerShell path.
- **Unique service container name:** Local container scripts assume no unrelated container on the host is already using the service container name (`wsas-service`).
- **Runtime secret injection and illustrative example ports:** Container images and production configuration (`appsettings.json`) contain zero baked secrets (the local-only placeholder key in `appsettings.Development.json` is excluded from publish and container images); runtime API keys are supplied via a read-only mounted secrets directory or an environment variable. Port numbers shown in usage examples are for demonstration only, while the actual local host port is selected dynamically and saved to the local runtime environment file.
