# Weather Station Aggregation Service (WSAS)

## 1. Project Purpose & Overview

**Weather Station Aggregation Service (WSAS)** is a **non-production technical test project** created as part of a job interview process, built with the help of an **AI agentic system within the limits of a low-tier personal subscription (under GBP 20/month)**.

Rather than demonstrating ASP.NET Core's streaming capabilities or showcasing polished code quality, the primary aim of this project is to **demonstrate an architectural approach** to designing a high-volume streaming aggregation service. The actual code -- and its core implementation in particular -- is **subject to manual refactoring**.

From an architectural perspective, the design focuses on structural isolation and low-level techniques for:

- **Reducing managed heap usage** through pooled buffers (`ArrayPool<T>`), stack allocations (`stackalloc`), and zero-allocation steady-state hot paths.
- **Reducing or eliminating memory copying (zero-copy)** across `PipeReader` line framing, raw UTF-8 parsing, and station key lookup.
- **Keeping computation close to the CPU cache** via compact sequential value types, dense contiguous arrays, and fixed-point integer arithmetic to lower compute cost and improve overall service throughput.

At a high level, the solution includes the ASP.NET Core streaming service (`WSAS.Service` on `.NET 10`) and a standalone Native AOT console test client (`WSAS.Client` / `WSASClient`, BCL-only with zero NuGet or project dependencies):

- **Ingestion (`POST /api/weather/aggregate`):** Streams up to `1,000,000,000` JSONL (JSON Lines) temperature measurements (`10+ GB`) over HTTP in `O(unique stations)` memory with zero timing/metrics overhead.
- **Metrics Endpoint (`POST /api/weather/aggregate/metrics`):** Runs the identical streaming pipeline while collecting, logging, and appending request/computation/response timing metrics as a trailing JSONL line.
- **Authentication:** Protects all endpoints (`/api/weather/aggregate`, `/api/weather/aggregate/metrics`, and `/health`) with a single configurable API key (`X-Api-Key` header by default) validated in constant time before reading the request body.
- **Aggregation & Normalization:** Aggregates `stationName` case-insensitively, computes exact `min`, `mean`, and `max` temperatures in `[-99.9, 99.9]` with 1 fractional digit, normalizes output station names to Camel Case (preserving spaces and punctuation), and emits sorted JSONL.

### Solution Structure

| Project / Folder | Purpose |
|---|---|
| `HOW-TO.md` | Full operational guide: prerequisites, `01_`..`09_` scripts, raw `dotnet` / `docker` / `curl` CLI, config presets, exit codes, and container logging. |
| `docs/` | Detailed architecture, parser/BNF, integer math, hash-slot mapping, synchronous pipeline, isolation/hardening, and assumptions documentation. |
| `src/Directory.Packages.props` & `src/nuget.config` | Central Package Management (`ManagePackageVersionsCentrally=true`) and single-source (`nuget.org`) restore configuration governing `src/`. |
| `src/WSAS.Common` | Dependency-free contracts (`IWeatherAggregator`, `IWeatherAggregatorFactory`) and zero-allocation value types (`Result<,>`, `Unit`, `AggregationError`, `AggregationSummary`, `AggregationMetrics`). |
| `src/WSAS.Core` | Isolated streaming engine (`WsasCoreFactory`, `IWsasCoreConfiguration`), `ReadOnlySequence<byte>` / `SequenceReader<byte>` framing, flat UTF-8 JSONL parser, Camel Case normalization, pooled open-addressing hash table, and fixed-point tenths math. |
| `src/WSAS.Service` | ASP.NET Core Web API hosting `/health`, `/api/weather/aggregate`, and `/api/weather/aggregate/metrics`, constant-time `X-Api-Key` auth middleware, options validation, and Kestrel streaming limits (`200 GB` default body cap). |
| `src/WSAS.Client` | Standalone `.NET 10` Native AOT console client (`WSASClient.exe`), BCL-only (zero NuGet/project deps), embedding `src/Resources/stations.txt`, with CLI/JSON config overrides, `k`/`m` suffixes, `stdout` + file tee, and `Ctrl+C` cleanup. |
| `src/Tests/WSAS.Tests` | `MSTest.Sdk` unit, lifecycle, and concurrency tests for `WSAS.Common` and `WSAS.Core`. |
| `src/Tests/WSAS.Service.IntegrationTests` | HTTP pipeline, auth, options validation, and real loopback Kestrel `> 30 MB` streaming tests. |
| `src/Tests/WSAS.Client.Tests` | Isolated `MSTest.Sdk` unit tests for `WSAS.Client` using an in-memory filesystem abstraction. |
| `client-configs-examples/` | Ready-to-use `WSASClient` JSON config presets (`100k` to `1000m`, plus `2000m` limit-exceeded tests). |
| `docker/` | Container build and orchestration files (`Dockerfile`, `Dockerfile.dockerignore`, `docker-compose.yml`). |
| `*.ps1` (root) | Numbered PowerShell helper scripts (`01_`..`09_`) implementing the happy-path local container/client workflow. |

### Generated `build/` Layout (`build/.gitkeep` Tracked; Contents Gitignored & Dockerignored)

```text
build/
  runtime/service.env                  # Local WSAS_PORT (UTF-8 without BOM)
  secrets/Authentication__ApiKey       # API key token mounted read-only at /run/secrets
  client/WSASClient.exe                # Native AOT standalone executable
  client/client.config.json            # Synced JSON config from service.env and secrets
  output/results.jsonl                 # Default saved JSONL output file
  logs/wsas-service_<timestamp>.log    # Host-exported container log files
```

---

## 2. Assumptions & Scope Boundaries (High-Level)

- **Non-production architectural POC with no retry or resume:** Built with an AI agentic system under a low-tier personal subscription (under GBP 20/month) to demonstrate an architectural approach rather than final code quality (the actual code/core remains subject to manual refactoring); failed, canceled, or disconnected requests discard state and are not resumable.
- **Text & strict compact JSONL contract:** Assumes left-to-right UTF-8 station names (`1..100` bytes, 1-to-1 whitespace preservation), compact fixed-order JSONL (`{"stationName":"...","temperature":...}`) with zero structural whitespace, mandatory single-decimal temperatures in `[-99.9, 99.9]`, ordinal sorting, and fail-fast validation.
- **Streamed request vs. single-payload response:** `10+ GB` / up to `1B`-row uploads stream via standard HTTP framing; a soft `<= 5,000` unique-station assumption justifies returning the sorted response as a single post-EOF payload without response streaming, while `Wsas:Core:MaxUniqueStations = 100,000` acts as an arbitrary coarse in-memory safety cap.
- **Plain HTTP, static API key & local host scope:** Uses unencrypted HTTP (TLS out of scope), a single shared API key protecting all routes, a synthetic test client, and Windows 10/11 (x64) + Docker Desktop (Linux containers) for local helper scripts.

> For the complete, self-contained list of assumptions and scope boundaries, see [docs/assumptions-and-scope-boundaries.md](docs/assumptions-and-scope-boundaries.md).

---

## 3. Quick Start (Happy Path)

Requires `.NET 10+ SDK`, Windows 10/11 (`x64`) with PowerShell `5.1` or `7+`, Docker Desktop (Linux containers mode + Compose v2), and MSVC C++ Build Tools only if publishing `WSASClient.exe` natively. Run all commands from the workspace root (`WSAS.slnx`).

> [!NOTE]
> **Happy-path scripts:** The `01_`..`09_` PowerShell scripts were created as a **secondary objective** to provide a convenient **"happy path"** workflow and may exhibit unexpected edge cases outside standard flows. See [HOW-TO.md](HOW-TO.md) for full script flags, concurrent runs, and raw `dotnet` / `docker` / `docker compose` / `curl.exe` CLI alternatives without scripts.

```powershell
# 1. Build and run all automated tests directly via .NET CLI
dotnet build WSAS.slnx -c Release
dotnet test --solution WSAS.slnx -c Release --no-build

# 2. Happy-path containerized service + Native AOT client workflow
.\01_Find-FreePort.ps1                # Selects free port -> build/runtime/service.env
.\02_New-ApiKey.ps1                   # Generates API key -> build/secrets/Authentication__ApiKey
.\03_Build-ServiceImage.ps1           # Builds wsas-service:local
.\04_Start-ServiceContainer.ps1       # Starts container and polls authenticated GET /health
.\05_Build-ClientAot.ps1              # Publishes build/client/WSASClient.exe + client.config.json
.\06_Run-Client.ps1 -Measurements 1m  # Streams measurements and tees JSONL to stdout + build/output/

# 3. Optional log export, container stop, and cleanup
.\07_Collect-ServiceLogs.ps1          # Saves container logs to build/logs/
.\08_Stop-ServiceContainer.ps1        # Exports logs and stops container
.\09_Teardown-Environment.ps1         # Interactive removal of container, image, and build/ artifacts
```

---

## 4. API Key & Configuration Summary

- **API key (`Authentication`):** Supplied via read-only mounted `/run/secrets/Authentication__ApiKey` (`build/secrets/Authentication__ApiKey`) or the `Authentication__ApiKey` environment variable, read from the `X-Api-Key` header (`MaxHeaderBytes = 256`). `WSAS.Service` fails closed at startup if the key is missing, empty, or invalid, and validates incoming headers in constant time (SHA-256 + `CryptographicOperations.FixedTimeEquals`) before reading request bodies.
- **Core & streaming bounds (`Wsas:Core` / `Wsas:Streaming`):** Defaults in `src/WSAS.Service/appsettings.json` configure `InitialCapacity = 1024`, `MaxUniqueStations = 100000`, `MaxLineBytes = 1024`, `MaxRecords = 1000000000`, `RoundingMode = "AwayFromZero"`, `FlushBatchSize = 256`, `MaxRequestBodyBytes = 200000000000` (`200 GB`), `MinRequestBodyBytesPerSecond = 1024` (`30s` grace), `RequestHeadersTimeoutSeconds = 30`, `KeepAliveTimeoutSeconds = 130`, and `ShutdownTimeoutSeconds = 120`.
- **Full configuration reference:** See [HOW-TO.md](HOW-TO.md) for `client.config.json`, `client-configs-examples/` presets, `WSASClient` exit codes, and container logging overrides.

---

## 5. Example Input & Output

### Request (`POST /api/weather/aggregate`, `X-Api-Key: <token>`, `Content-Type: application/x-ndjson; charset=utf-8`)

```json
{"stationName":"hamburg","temperature":12.0}
{"stationName":"Bulawayo","temperature":8.9}
{"stationName":"HAMBURG","temperature":34.2}
{"stationName":"st. john's","temperature":-2.5}
{"stationName":"ST. JOHN'S","temperature":7.5}
```

### Standard Response (`200 OK`, `Content-Type: application/x-ndjson; charset=utf-8`)

```json
{"stationName":"Bulawayo","min":8.9,"mean":8.9,"max":8.9}
{"stationName":"Hamburg","min":12.0,"mean":23.1,"max":34.2}
{"stationName":"St. John's","min":-2.5,"mean":2.5,"max":7.5}
```

*(Calling `POST /api/weather/aggregate/metrics` returns the same lines plus one trailing `{"metrics":{...}}` line; invalid payloads return RFC 9457 `application/problem+json` with `errorCode`, `lineNumber`, and `correlationId`.)*

---

## 6. Core Design Decisions & Architecture Docs

- **Isolated `WSAS.Core` trust boundary:** `WSAS.Common` holds only pure contracts and `Result<,>` value types, while `WSAS.Core` exports strictly `WsasCoreFactory` and `IWsasCoreConfiguration`, clones configuration once, isolates pooled buffers, and enforces `Interlocked` session guards.
- **Dedicated flat zero-copy parser:** Frames lines via `SequenceReader<byte>` over `ReadOnlySequence<byte>` (`stackalloc` / `ArrayPool` fallback only across buffer seams) and validates compact fixed-order JSON records via stack-only `Utf8JsonReader` without DTO or DOM allocations.
- **Integer-only fixed-point math:** Stores temperatures as `short` tenths (`[-999, 999]`) inside `24`-byte `StationStats` (`long` sum/count) updated in place, eliminating IEEE-754 drift across `1,000,000,000` rows.
- **Pooled UTF-8 open-addressing hash store:** Folds UTF-8 names on `stackalloc`, hashes with per-session seeded FNV-1a + Murmur3, and resolves dense `StationSlot` indices against a packed `_keyArena` (`ArrayPool<T>`), materializing Camel Case strings only once per unique station.
- **Synchronous `ref struct` hot path:** Awaits only at HTTP `PipeReader`/`PipeWriter` boundaries while executing framing, parsing, folding, and accumulation synchronously over `ReadOnlySpan<byte>`, avoiding per-record `async`, Channels, or Reactive Extensions overhead.
- **Minimal dependencies, AOT & 12-factor observability:** Uses `.NET 10` BCL + minimal Microsoft packages with source-generated `[LoggerMessage]` boundary events written to `stdout`.

| Document | Detailed Coverage |
|---|---|
| [HOW-TO.md](HOW-TO.md) | Step-by-step build, test, script workflow (`01_`..`09_`), raw CLI, config presets, and container logging |
| [docs/assumptions-and-scope-boundaries.md](docs/assumptions-and-scope-boundaries.md) | Complete self-contained list of assumptions and scope boundaries |
| [docs/jsonl-stream-and-record-parser.md](docs/jsonl-stream-and-record-parser.md) | BNF grammar, flat positional parser, temperature extraction, and zero-copy framing |
| [docs/integer-only-accumulator-math.md](docs/integer-only-accumulator-math.md) | Fixed-point tenths accumulator, EOF integer rounding, cache layout, and rejected alternatives |
| [docs/station-name-hash-slot-mapping.md](docs/station-name-hash-slot-mapping.md) | UTF-8 folding, seeded 64-bit open-addressing slot mapping, and why framework dictionaries are avoided |
| [docs/synchronous-processing-pipeline.md](docs/synchronous-processing-pipeline.md) | Synchronous `ref struct` pipeline vs. async/Rx alternatives and natural TCP backpressure |
| [docs/service-common-core-isolation-and-hardening.md](docs/service-common-core-isolation-and-hardening.md) | `Service` / `Common` / `Core` separation and `WSAS.Core` trust-boundary hardening |
