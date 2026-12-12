# Weather Station Aggregation Service (WSAS)

## 1. Project Purpose & Overview

This repository is a **non-production technical test project created as part of a job interview**.

It implements a streaming **Weather Station Aggregation Service** (`WSAS.Service`, ASP.NET Core on `.NET 10`) and a standalone **Native AOT console test client** (`WSAS.Client` / `WSASClient`, BCL-only with zero NuGet or project dependencies):

- **Ingestion (`POST /api/weather/aggregate`):** Streams up to `1,000,000,000` JSONL (JSON Lines) temperature measurements (`10+ GB`) over HTTP in constant `O(unique stations)` memory.
- **Authentication:** Protects all API endpoints with a single configurable API key (`X-Api-Key` header by default) validated in constant time before reading the request body.
- **Aggregation & Normalization:** Aggregates `stationName` case-insensitively, computes exact `min`, `mean`, and `max` temperatures in `[-99.9, 99.9]` with 1 fractional digit, normalizes output station names to Camel Case (preserving spaces and punctuation), and returns sorted JSONL.

### Solution Structure

| Project / Folder | Purpose |
|---|---|
| `src/Directory.Packages.props` | Central Package Management (`ManagePackageVersionsCentrally=true`) governing all NuGet package versions under `src/`. |
| `src/WSAS.Common` | Shared value types (`Result<,>`, `Unit`, `AggregationError`, `AggregationSummary`) and streaming abstractions (`IWeatherAggregator`, `IWeatherAggregatorFactory`). |
| `src/WSAS.Core` | Web-independent streaming framing (`PipeReader` / `ReadOnlySequence<byte>`), compact UTF-8 JSONL parsing, Camel Case normalization, open-addressing hash table, and fixed-point tenths aggregation. |
| `src/WSAS.Service` | ASP.NET Core Web API hosting `GET /health` and `POST /api/weather/aggregate`, constant-time `X-Api-Key` middleware, and configurable Kestrel `10+ GB` streaming limits. |
| `src/WSAS.Client` | Standalone `.NET 10` Native AOT console client (`WSASClient.exe`), BCL-only (zero NuGet/project dependencies), embedding `src/Resources/stations.txt`, supporting CLI + JSON config with CLI overrides, `k`/`m` count suffixes, stdout + file output tee, and graceful `Ctrl+C` / `SIGTERM`. |
| `src/Tests/WSAS.Tests` | `MSTest.Sdk` unit tests for `WSAS.Common` and `WSAS.Core`. |
| `src/Tests/WSAS.Service.IntegrationTests` | HTTP pipeline, authentication, options validation, and real loopback Kestrel `> 30 MB` streaming tests. |
| `src/Tests/WSAS.Client.Tests` | Isolated `MSTest.Sdk` unit tests for `WSAS.Client` (references only `WSAS.Client`). |
| `src/Tests/WSAS.Core.StressTests` | Standalone core throughput stress runner using embedded `src/Resources/stations.txt`. |
| `docker/` | Container build and orchestration files (`Dockerfile`, `Dockerfile.dockerignore`, `docker-compose.yml`). |
| `*.ps1` (root) | Minimal PowerShell automation scripts for port selection, token generation, Docker image/container lifecycle, and client AOT build/run. |

### Generated `build/` Layout (Gitignored & Dockerignored)

```text
build/
  runtime/
    service.env         # Local WSAS_PORT and WSAS_API_KEY (UTF-8 without BOM)
  client/
    WSASClient.exe      # Native AOT standalone executable
    client.config.json  # Ready-to-run JSON config synced from build/runtime/service.env
  output/
    results.jsonl       # Default saved JSONL output file from client runs
```

---

## 2. Assumptions

Because this is a non-production technical assessment, the implementation documents and relies on four explicit assumptions:

### Assumption 001: Left-to-Right (LTR) & Printable UTF-8 Station Names
- Station names are assumed to be **Left-to-Right (LTR)** scripts representable in UTF-8 within `1..100` bytes (Latin/extended Latin, Cyrillic, Greek, horizontal LTR CJK).
- Right-to-Left (RTL) / Bidirectional (BiDi) scripts, explicit BiDi directional controls, on-the-fly Unicode `NFC`/`NFD` canonicalization, and locale-specific collation are out of scope (`Rune` invariant rules + `StringComparer.Ordinal` are used for Native AOT and `InvariantGlobalization=true` compatibility).
- **Printable characters expected:** Station names are expected to contain only printable characters (plus whitespace characters covered by Assumption 002). For simplicity and hot-path performance, the backend does **not** scan for or reject non-printable/control characters (such as `NUL`, `BEL`, `BS`, `ESC`, ASCII `DEL` `0x7F`, C1 controls, or Unicode `Format` controls) beyond RFC 8259 unescaped JSON control syntax and valid UTF-8 `Rune` decoding.

### Assumption 002: Strict Compact JSONL Schema, EOL & Numeric Rules
- **Deliberate simplified format for this test project:** For high-performance production workloads, a low-level binary protocol paired with a stream-aware recursive-descent parser is recommended instead of text-based JSONL framing.
- **Exact compact input object:** Every record must match `{"stationName":"<json-string-body>","temperature":<temperature>}` with fixed property order, zero redundant/duplicate properties, and **zero structural whitespace** around `{`, `}`, `:`, or `,`.
- **Stream boundaries & EOLs:**
  - *Start of stream:* Begins directly with `{` (`0x7B`), one or more EOLs, or EOF (empty stream). No UTF-8 BOM (`0xEF 0xBB 0xBF`), leading whitespace, or bare `\r` is permitted.
  - *Between records:* Adjacent records must be separated by one or more valid EOLs (`\n` or `\r\n`, mixable). Consecutive empty lines are skipped without incrementing processed record count; bare `\r`, unseparated objects (`{...}{...}`), and whitespace-only lines (`" \t\n"`) are rejected (`MalformedJson`).
  - *End of stream:* Trailing EOL before EOF is optional; trailing bare `\r`, trailing whitespace, or truncated objects fail (`MalformedJson`).
  - *Line cap:* Framed lines before `\n` must not exceed `Wsas:Core:MaxLineBytes` (default `1024` bytes; `LineTooLong`).
- **Station-name whitespace & length:** Unescaped `stationName` must be `1..100` UTF-8 bytes (escaped JSON string body `<= 600` bytes). Individual whitespace characters inside the string normalize 1-to-1 to ASCII `' '` (`0x20`) without collapsing or trimming (so whitespace-only names within `1..100` bytes remain valid and distinct by length).
- **Mandatory 1 fractional digit for `temperature`:** Every input and output temperature matches `[-]<temp-int>.<digit>` within `[-99.9, 99.9]` (`-0.0` normalizes to `0.0`). Values missing `.d` (`12`), multi-decimal (`12.34`), exponents (`1e1`), leading `+`, or leading zeros (`01.5`) are rejected.
- **Canonical output:** UTF-8 without BOM, sorted ascending by normalized `stationName`, zero structural whitespace, always terminated with a single `\n`.

### Assumption 003: HTTP-Only Transport (No HTTPS / TLS)
- All local and containerized traffic uses plain HTTP (`http://`). TLS termination is out of scope for this local exercise; in production, HTTPS/TLS MUST be terminated at an ingress controller, reverse proxy, or load balancer so the API key header and payloads are encrypted in transit.

### Assumption 004: Windows Docker Desktop Runtime & Environment-Variable Token Delivery
- Local builds and container verification target **Windows** with **Docker Desktop** running **Linux containers** and `docker` / `docker compose` available directly on the Windows PowerShell `PATH`.
- No secrets are baked into `docker/Dockerfile` or `src/WSAS.Service/appsettings.json`. The API key is supplied at container startup via the `Authentication__ApiKey` environment variable (and the service fails fast on startup if missing or invalid).

---

## 3. Prerequisites

To execute the full build, container, and Native AOT client workflow:

- **Operating System:** Windows 10 or Windows 11 (x64).
- **PowerShell:** PowerShell 7+ (`pwsh`, recommended) or built-in Windows PowerShell `5.1` (all root `*.ps1` scripts avoid PS7-only syntax and run cleanly on both).
- **Docker Desktop for Windows:** Installed, running, and configured to use **Linux containers** (the service image builds on `mcr.microsoft.com/dotnet/aspnet:10.0` Linux base images), with **Docker Compose v2+** (`docker compose`) available on the Windows `PATH`.
- **.NET 10+ SDK:** Required for local solution builds, test runs, and publishing `WSASClient`.
- **Visual Studio 2022 / Build Tools C++ Desktop Development Workload:** Provides the MSVC linker and Windows SDK required by `.NET` Native AOT (`PublishAot=true`) when compiling `WSASClient.exe` on Windows. *(Building/running only the containerized `WSAS.Service` uses the .NET SDK Docker image and does not require local C++ tools.)*

---

## 4. Quick Start (Step-by-Step PowerShell Workflow)

Run the following commands from the repository root in PowerShell:

### Step 1: Find a Free Host Port
Finds an available local TCP port (`8080..8999`), saves `WSAS_PORT` into `build/runtime/service.env`, and prints the selected port to `stdout`:

```powershell
.\Find-FreePort.ps1
```

### Step 2: Generate an API Key Token
Generates a cryptographically random 43-character URL-safe ASCII token (`[A-Za-z0-9_-]`), saves `WSAS_API_KEY` into `build/runtime/service.env`, and prints the token to `stdout`:

```powershell
.\New-ApiKey.ps1
```

### Step 3: Build (or Rebuild on Change) the Docker Image
Builds `wsas-service:local` via `docker/docker-compose.yml` and BuildKit layer caching. Because `docker/Dockerfile` copies only `src/Directory.Packages.props`, `src/WSAS.Common/`, `src/WSAS.Core/`, and `src/WSAS.Service/` (paired with `docker/Dockerfile.dockerignore`), subsequent runs return from cache unless those service layers change:

```powershell
.\Build-ServiceImage.ps1
# Force a clean rebuild without cache:
.\Build-ServiceImage.ps1 -NoCache
```

### Step 4: Start the Service Container
Starts container `wsas-service` in detached mode mapped to `WSAS_PORT` with `Authentication__ApiKey` from `build/runtime/service.env`, and waits until authenticated `GET /health` returns HTTP `200`:

```powershell
.\Start-ServiceContainer.ps1

# Optional explicit overrides, log verbosity/format, or attached foreground logs:
.\Start-ServiceContainer.ps1 -Port 8090 -ApiKey "my-custom-32-char-minimum-api-key!!"
.\Start-ServiceContainer.ps1 -LogLevel Debug -LogFormat simple
.\Start-ServiceContainer.ps1 -Foreground
```

### Step 5: Build the Native AOT Test Client (`WSASClient.exe`)
Publishes `src/WSAS.Client` as a standalone Native AOT executable to `build/client/WSASClient.exe` and writes a synced `build/client/client.config.json`:

```powershell
.\Build-ClientAot.ps1
```

### Step 6: Run the Test Client (via Script or Directly)

**Option A -- Via PowerShell script** (reads `build/runtime/service.env` automatically, writes results to `stdout` and `build/output/results.jsonl`):

```powershell
.\Run-Client.ps1 -Measurements 100k
.\Run-Client.ps1 -Measurements 10m -Seed 42
.\Run-Client.ps1 -ConfigFile .\build\client\client.config.json -Measurements 1m
```

**Option B -- Directly invoking `WSASClient.exe`:**

```powershell
# Using the auto-generated JSON configuration file:
.\build\client\WSASClient.exe --config .\build\client\client.config.json

# Using JSON config with CLI overrides (CLI always overrides JSON properties):
.\build\client\WSASClient.exe -c .\build\client\client.config.json -n 5m -o .\build\output\run-5m.jsonl

# Pure CLI flags (accepts raw integers, <int>k, or <int>m up to 1,000,000,000):
.\build\client\WSASClient.exe --url http://localhost:8080 --token "<token>" --measurements 1m --output .\build\output\results.jsonl

# Show all CLI flags:
.\build\client\WSASClient.exe --help
```

Press `Ctrl+C` during a large run to cancel cleanly: the client aborts the HTTP upload, removes any temporary `.tmp` output file, and exits with code `130`.

### Stopping the Container
Stop and remove the running `wsas-service` container gracefully (`SIGTERM`, honoring `stop_grace_period: 130s`):

```powershell
# Recommended (via script):
.\Stop-ServiceContainer.ps1

# Equivalent direct Docker Compose / Docker CLI commands:
docker compose -f docker/docker-compose.yml down
# or stop only without removing:
docker stop wsas-service
```

To inspect live container logs or resource usage while running:

```powershell
docker logs -f wsas-service
docker stats wsas-service
```

---

## 5. Manual Build, Test & Docker Commands

### Solution Build & Automated Tests

```powershell
dotnet build
dotnet test --no-build
```

### Run Standalone Core Throughput Stress Runner

```powershell
dotnet run --project src/Tests/WSAS.Core.StressTests -c Release -- --raw-stations 636 --items 1000000 --sessions 2 --concurrency 2 --print-results false
```

### Run `WSAS.Service` Locally Without Docker

```powershell
$env:Authentication__ApiKey = .\New-ApiKey.ps1
dotnet run --project src/WSAS.Service/WSAS.Service.csproj --urls http://localhost:5080
```

### Raw Docker Commands (Without Scripts / Compose)

```powershell
docker build -f docker/Dockerfile -t wsas-service:local .
docker run --rm -d --name wsas-service -p 8080:8080 -e Authentication__ApiKey="<token>" wsas-service:local
docker stop wsas-service
```

---

## 6. API Key Configuration

- **Server setting:** `Authentication:ApiKey` (environment variable `Authentication__ApiKey`), default header `Authentication:HeaderName = "X-Api-Key"`, max header size `Authentication:MaxHeaderBytes = 256`.
- **Fail-closed startup validation:** `WSAS.Service` refuses to start if `Authentication:ApiKey` is missing, empty, contains whitespace/control/non-ASCII characters, or exceeds `MaxHeaderBytes`. Keys shorter than `32` characters log a startup warning.
- **Constant-time check:** `ApiKeyAuthenticationMiddleware` hashes both the configured key and incoming header value with SHA-256 and compares them via `CryptographicOperations.FixedTimeEquals` before reading the request body. Unauthorized requests immediately return `401 Unauthorized` with `WWW-Authenticate: ApiKey`, `Connection: close`, and RFC 7807 `application/problem+json`.
- **Client configuration precedence:** `CLI flags > JSON config file (--config) > Built-in defaults`. Unknown JSON properties are strictly rejected (`Exit 2`) so typos fail fast.

### Example `client.config.json`

```json
{
  "url": "http://localhost:8080",
  "apiKey": "replace-with-your-generated-token",
  "apiKeyHeader": "X-Api-Key",
  "measurements": "1m",
  "outputFile": "./build/output/results.jsonl",
  "chunkBytes": 65536,
  "seed": null,
  "timeoutSeconds": 0
}
```

### `WSASClient` Exit Codes

| Exit Code | Meaning |
|---|---|
| `0` | Success (HTTP `200`, JSONL written to `stdout` and optional output file). |
| `1` | Runtime / HTTP / service / I/O error (`ProblemDetails` printed to `stderr`; no output file written). |
| `2` | CLI syntax, JSON config format, unknown property, missing required field, or out-of-bounds value. |
| `130` | Graceful cancellation via `Ctrl+C` (`SIGINT`) or `SIGTERM` (temp output cleaned up). |

---

## 7. Example Input & Output

### Request (`POST /api/weather/aggregate`, `X-Api-Key: <token>`, `Content-Type: application/x-ndjson; charset=utf-8`)

```json
{"stationName":"hamburg","temperature":12.0}
{"stationName":"Bulawayo","temperature":8.9}
{"stationName":"HAMBURG","temperature":34.2}
{"stationName":"st. john's","temperature":-2.5}
{"stationName":"ST. JOHN'S","temperature":7.5}
```

### Response (`200 OK`, `Content-Type: application/x-ndjson; charset=utf-8`)

```json
{"stationName":"Bulawayo","min":8.9,"mean":8.9,"max":8.9}
{"stationName":"Hamburg","min":12.0,"mean":23.1,"max":34.2}
{"stationName":"St. John's","min":-2.5,"mean":2.5,"max":7.5}
```

### Error Response Example (`401 Unauthorized` / `400 Bad Request`, `application/problem+json`)

```json
{
  "type": "about:blank",
  "title": "Bad Request",
  "status": 400,
  "detail": "Temperature must be in [-99.9, 99.9] with one fractional digit.",
  "instance": "/api/weather/aggregate",
  "errorCode": "InvalidTemperature",
  "lineNumber": 42,
  "correlationId": "0HN..."
}
```

---

## 8. Design Decisions & Performance Considerations

- **True `O(unique stations)` streaming memory:** `WSAS.Service` reads directly from `HttpContext.Request.BodyReader` (`PipeReader`) and frames lines across arbitrary TCP chunk boundaries with `SequenceReader<byte>` and `Utf8JsonReader` without buffering the HTTP payload.
- **Zero-allocation hot path:** Station folding uses stack buffers (`stackalloc`), custom FNV-1a + Murmur3 64-bit hashing with per-session random seeds (hash-flooding resistance), and a flat `ArrayPool<T>`-backed open-addressing hash table + contiguous UTF-8 key arena.
- **Exact fixed-point temperature arithmetic:** Temperatures are decoded directly from UTF-8 bytes into `short` integer tenths (`-999..999`) and accumulated in `long` sums (`StationStats`), eliminating IEEE-754 floating-point drift across `1,000,000,000` records while preserving exact `.0` 1-decimal formatting.
- **Configurable Kestrel streaming bounds (`Wsas:Streaming`):** Defaults allow `200 GB` request bodies (covering 1B worst-case records with headroom) while retaining active slow-loris protection (`MinRequestBodyBytesPerSecond = 1024`, `MinRequestBodyGracePeriodSeconds = 30`), header/keep-alive timeouts, and graceful shutdown timeout (`120s`).
- **Zero third-party NuGet dependencies & Native AOT compatibility:** All projects depend exclusively on the .NET 10 BCL and first-party Microsoft packages; `WSAS.Client` has zero NuGet dependencies and compiles cleanly to a standalone Native AOT executable (`WSASClient.exe`) using `System.Text.Json` compile-time source generation.

---

## 9. Container Logging & Observability

`WSAS.Service` and `WSAS.Core` emit compile-time source-generated `[LoggerMessage]` events (`EventId` `1000..1005` and `2000..2012`) **only at lifecycle and request boundaries** (startup/shutdown, auth failures, aggregation completion/abort/error), never per input measurement line and never logging configured or caller-supplied API keys:

- **12-Factor delivery (`stdout`):** Inside the container, all log levels write chronologically to `stdout` (`Logging:Console:LogToStandardErrorThreshold = None`) with zero local rolling log files inside the container image and zero third-party logging dependencies.
- **Docker log rotation:** `docker/docker-compose.yml` configures Docker's `json-file` logging driver with `max-size: "10m"` and `max-file: "3"` (capped at 30 MB per container).
- **Built-in formatters & UTC timestamps:**
  - `appsettings.json` (container / `Production` default) uses `Logging:Console:FormatterName = "json"` with UTC ISO-8601 timestamps (`yyyy-MM-ddTHH:mm:ss.fffZ`) for structured machine parsing.
  - `appsettings.Development.json` defaults to `"simple"` single-line UTC text for local IDE readability.
- **Runtime configuration overrides (no image rebuild required):**
  - Environment variables in `docker/docker-compose.yml`: `Logging__LogLevel__Default` (`WSAS_LOG_LEVEL`, default `Information`) and `Logging__Console__FormatterName` (`WSAS_LOG_FORMAT`, default `json`).
  - Script flags: `.\Start-ServiceContainer.ps1 -LogLevel Debug -LogFormat simple`.
- **Inspecting or exporting logs on Windows host:**
  ```powershell
  docker logs -f wsas-service
  # Optional export to build/logs/:
  New-Item -ItemType Directory -Path build\logs -Force | Out-Null
  docker logs wsas-service > build\logs\wsas-service.log
  ```
- **Production extension:** In production container orchestrators (Kubernetes, ECS, Swarm), `stdout` JSON lines are collected directly by node-level agents (e.g., Fluent Bit, Vector, OpenTelemetry Collector) without modifying the service container.
