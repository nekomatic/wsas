# Weather Station Aggregation Service (WSAS)

## 1. Project Purpose & Overview

This repository is a **non-production technical test project created as part of a job interview**.

It implements a streaming **Weather Station Aggregation Service** (`WSAS.Service`, ASP.NET Core on `.NET 10`) and a standalone **Native AOT console test client** (`WSAS.Client` / `WSASClient`, BCL-only with zero NuGet or project dependencies):

- **Ingestion (`POST /api/weather/aggregate`):** Streams up to `1,000,000,000` JSONL (JSON Lines) temperature measurements (`10+ GB`) over HTTP in constant `O(unique stations)` memory with zero metrics overhead.
- **Metrics Endpoint (`POST /api/weather/aggregate/metrics`):** Executes the identical streaming aggregation pipeline while collecting, logging, and appending request/computation/response timing metrics as a trailing JSONL line (`{"metrics":{...}}`).
- **Authentication:** Protects all API endpoints (`/api/weather/aggregate`, `/api/weather/aggregate/metrics`, and `/health`) with a single configurable API key (`X-Api-Key` header by default) validated in constant time before reading the request body.
- **Aggregation & Normalization:** Aggregates `stationName` case-insensitively, computes exact `min`, `mean`, and `max` temperatures in `[-99.9, 99.9]` with 1 fractional digit, normalizes output station names to Camel Case (preserving spaces and punctuation), and returns sorted JSONL.

### Solution Structure

| Project / Folder | Purpose |
|---|---|
| `src/Directory.Packages.props` & `src/nuget.config` | Central Package Management (`ManagePackageVersionsCentrally=true`) and single-source (`nuget.org`) restore configuration governing all projects under `src/`. |
| `src/WSAS.Common` | Shared value types (`Result<,>`, `Unit`, `AggregationError`, `AggregationSummary`) and streaming abstractions (`IWeatherAggregator`, `IWeatherAggregatorFactory`). |
| `src/WSAS.Core` | Isolated streaming engine (`WsasCoreFactory`, read-only `IWsasCoreConfiguration` with single-read defensive cloning), `PipeReader` / `ReadOnlySequence<byte>` line framing, compact UTF-8 JSONL parsing, Camel Case normalization, open-addressing hash table, and fixed-point tenths aggregation. |
| `src/WSAS.Service` | ASP.NET Core Web API hosting `GET /health`, `POST /api/weather/aggregate`, and `POST /api/weather/aggregate/metrics`, constant-time `X-Api-Key` middleware, host-owned `WsasCoreOptions` / `WsasStreamingOptions` validation, and configurable Kestrel streaming limits (`200 GB` default max request body). |
| `src/WSAS.Client` | Standalone `.NET 10` Native AOT console client (`WSASClient.exe`), BCL-only (zero NuGet/project dependencies), embedding `src/Resources/stations.txt`, supporting CLI (`--metrics`) + JSON config (`"metrics"`, default `false`) with CLI overrides, `k`/`m` count suffixes, `stdout` + file output tee, `stderr` round-trip timing, and graceful `Ctrl+C` / `SIGTERM`. |
| `src/Tests/WSAS.Tests` | `MSTest.Sdk` unit tests for `WSAS.Common` and `WSAS.Core`. |
| `src/Tests/WSAS.Service.IntegrationTests` | HTTP pipeline, authentication, options validation, and real loopback Kestrel `> 30 MB` streaming tests. |
| `src/Tests/WSAS.Client.Tests` | Isolated `MSTest.Sdk` unit tests for `WSAS.Client` using an in-memory filesystem abstraction (zero project dependencies outside `WSAS.Client`). |
| `examples/client-configs/` | Ready-to-use `WSASClient` JSON configuration examples with `"metrics": false` and `"metrics": true` across `100k` to `1000m` (`1B`) measurements. |
| `docker/` | Container build and orchestration files (`Dockerfile`, `Dockerfile.dockerignore`, `docker-compose.yml`). |
| `*.ps1` (root) | Numbered PowerShell automation scripts (`01_`..`09_`) for port selection, token generation, Docker image/container lifecycle, client AOT build/run (single & concurrent), log collection, and interactive teardown. |

### Generated `build/` Layout (Gitignored & Dockerignored)

```text
build/
  runtime/
    service.env                    # Local WSAS_PORT (UTF-8 without BOM)
  secrets/
    Authentication__ApiKey         # API key token file mounted read-only at /run/secrets
  client/
    WSASClient.exe                 # Native AOT standalone executable
    client.config.json             # Ready-to-run JSON config synced from service.env and secrets
  output/
    results.jsonl                  # Default saved JSONL output file (or results_<timestamp>_<index>.jsonl for concurrent runs)
  logs/
    wsas-service_<timestamp>.log   # Host-exported container log files (via 07_ or auto-saved on stop by 08_)
```

---

## 2. Assumptions & Project Simplifications

Because this is a non-production technical assessment, the implementation relies on explicit scope boundaries and deliberate simplifications:

### Station Names, Scripts & Character Encoding
- Station names are assumed to use **Left-to-Right (LTR)** scripts representable in UTF-8 within `1..100` bytes (Latin/extended Latin, Cyrillic, Greek, horizontal LTR CJK).
- Right-to-Left (RTL) / Bidirectional (BiDi) scripts, explicit BiDi controls, on-the-fly Unicode `NFC`/`NFD` canonicalization, and locale-specific collation are out of scope (`Rune` invariant rules and `StringComparer.Ordinal` sorting are used for Native AOT and `InvariantGlobalization=true` compatibility).
- Station names are expected to contain printable characters (plus whitespace). For hot-path throughput, the parser does not scan for or reject non-printable/control characters beyond standard RFC 8259 unescaped JSON control syntax and valid UTF-8 `Rune` decoding.

### Strict Compact JSONL Schema & Numeric Rules
- **Deliberately simplified wire format:** Every input record must match the compact object `{"stationName":"<json-string-body>","temperature":<temperature>}` with fixed property order, zero duplicate properties, and **zero structural whitespace** around `{`, `}`, `:`, or `,`.
- **Stream boundaries & EOLs:**
  - *Start of stream:* Begins directly with `{` (`0x7B`), one or more EOLs, or EOF (empty stream). UTF-8 BOM (`0xEF 0xBB 0xBF`), leading whitespace, and bare `\r` are rejected.
  - *Between records:* Adjacent records must be separated by one or more valid EOLs (`\n` or `\r\n`, mixable). Consecutive empty lines are skipped without incrementing processed line counts; bare `\r`, unseparated objects (`{...}{...}`), and whitespace-only lines (`" \t\n"`) fail with `MalformedJson`.
  - *End of stream:* Trailing EOL before EOF is optional; trailing bare `\r`, trailing whitespace, or truncated objects fail with `MalformedJson`.
  - *Line cap:* Framed lines before `\n` must not exceed `Wsas:Core:MaxLineBytes` (default `1,024` bytes; `LineTooLong`).
- **Station-name whitespace & length:** Unescaped `stationName` must be `1..100` UTF-8 bytes (escaped JSON string body `<= 600` bytes). Individual whitespace characters inside `stationName` normalize 1-to-1 to ASCII `' '` (`0x20`) without collapsing or trimming (so whitespace-only names within `1..100` bytes remain valid and distinct by length).
- **Mandatory 1 fractional digit:** Every input and output `temperature` matches `[-]<temp-int>.<digit>` within `[-99.9, 99.9]` (`-0.0` normalizes to `0.0`). Values missing `.d`, multi-decimal values, scientific notation, leading `+`, or leading zeros are rejected.
- **Fail-fast validation (no dead-lettering):** Processing stops on the first invalid line and returns HTTP `400 Bad Request` (`application/problem+json`) with `errorCode` and 1-based `lineNumber` rather than skipping bad records or returning partial results.
- **Canonical output:** UTF-8 without BOM, sorted ascending by `StringComparer.Ordinal` on the Camel Case `stationName`, zero structural whitespace, always terminated by `\n`.

### HTTP Stream Lifecycle & Half-Duplex Model
- **Standard HTTP framing signals EOF:** No custom payload sentinel is used; HTTP/1.1 `Transfer-Encoding: chunked` (`0\r\n\r\n`), HTTP/1.1 `Content-Length`, or HTTP/2 `END_STREAM` signals EOF cleanly via `PipeReader` `ReadResult.IsCompleted`.
- **Single-dataset per request (streamed request, single-payload response):** One `POST /api/weather/aggregate` request corresponds to one complete dataset ingested via streaming on the fly; because output must be globally sorted by `stationName` and unique station cardinality is softly assumed to stay within `5,000`, the response route emits the result after request EOF as a single JSONL payload rather than requiring response streaming.
- **Aborted transfers:** Premature client TCP disconnects or cancellations abort aggregation and discard session state rather than emitting partial aggregates.

### Single-Node In-Memory Bounds & Rounding
- **In-memory single-process aggregation:** Each request aggregates unique stations strictly in RAM inside a single `StationAccumulator` instance without disk spilling, external merge-sort, database persistence, or multi-node distribution.
- **Soft station-cardinality assumption (`<= 5,000`, not enforced in code):** To keep the response route simple and avoid needing to investigate or support streaming response delivery, workloads are softly assumed not to exceed **`5,000`** unique stations. At ~80 bytes per typical output line (~159 bytes worst-case for a 100-byte unescaped `stationName`), `5,000` stations produce only **~400 KB** typically (**~795 KB** worst-case unescaped), justifying delivering the sorted JSONL response as a single payload.
- **Arbitrary service hard limit (`100,000`, enforced in code):** At runtime, the service enforces only `Wsas:Core:MaxUniqueStations` (default `100,000`) as a coarse hard cap against unbounded cardinality floods. This `100,000` limit is **set arbitrarily**, without sizing or balancing against available memory, available compute units (CPU cores), or network bandwidth on the target platform.
- **Exact tenths rounding:** Temperatures are accumulated as integer tenths (`short` -> `long`) and averaged via `Wsas:Core:RoundingMode` (`AwayFromZero` default; `ToEven` also supported).

### Authentication & Plain HTTP Transport
- **HTTP-only transport:** All local and containerized endpoints use plain HTTP (`http://`). TLS termination is out of scope and expected at a reverse proxy, ingress controller, or load balancer in real deployments.
- **Single shared static API key:** Authentication relies on one shared token mounted from `build/secrets/Authentication__ApiKey` into `/run/secrets/Authentication__ApiKey` (or supplied via `Authentication__ApiKey` for local non-container runs), guarding both `POST /api/weather/aggregate` and `GET /health` (no multi-tenant keys, key rotation, RBAC, or per-client rate limiting).

### Local Environment & Test Harness Scope
- **Target environment:** Local scripts and container verification assume **Windows 10/11 (x64)** with **Docker Desktop** running **Linux containers** and `docker` / `docker compose` on the Windows PowerShell `PATH`.
- **Docker container name uniqueness (`wsas-service`):** Assumes no other container named `wsas-service` is already present in Docker Desktop for Windows. `04_Start-ServiceContainer.ps1` leaves an already-running `wsas-service` container untouched (printing an informational notice and warning on ignored startup flags), rejects starting if a stopped non-Compose container holds the name `wsas-service`, and Docker rejects creating the service container if an unrelated container holds the name `wsas-service`.
- **No baked secrets:** `docker/Dockerfile` and `src/WSAS.Service/appsettings.json` contain no API key; the container reads the token from the read-only mounted `build/secrets/` directory (`/run/secrets/Authentication__ApiKey`, avoiding single-file bind-mount issues on Windows Docker Desktop) or an `Authentication__ApiKey` environment override.
- **Synthetic client & ephemeral tests:** `WSASClient` is a synthetic measurement stream generator backed by the embedded 636-station dataset (`src/Resources/stations.txt`) rather than an arbitrary file uploader. `WSAS.Client.Tests` uses an in-memory filesystem abstraction so test runs leave no residual files on disk.

---

## 3. Prerequisites

- **Operating System:** Windows 10 or Windows 11 (x64).
- **PowerShell:** PowerShell 7+ (`pwsh`, recommended) or built-in Windows PowerShell `5.1` (all root `01_`..`09_` `*.ps1` scripts support both). All scripts report precondition/operational failures as concise `ERROR:` lines with exit code `1` (without raw PowerShell stack traces), and use exit code `0` for informational no-op states (`04_` already running, `07_` no container found, `08_` not running, `09_` nothing to remove or cancelled).
- **Docker Desktop for Windows:** Installed, running in **Linux containers** mode, with **Docker Compose v2+** (`docker compose`) on `PATH`.
- **.NET 10+ SDK:** Required for building, testing, running locally, and publishing `WSASClient`.
- **Visual Studio 2022 / Build Tools C++ Desktop Development Workload:** Required only when compiling `WSAS.Client` with Native AOT (`PublishAot=true`) on Windows. Running `WSAS.Client` via `dotnet run` or running only containerized `WSAS.Service` does not require local C++ build tools.

---

## 4. Quick Start (PowerShell Script Workflow)

> [!IMPORTANT]
> **Working directory requirement:** All PowerShell scripts (`.\*.ps1`) and direct `WSASClient.exe` commands in this section **must be run from the root of the workspace** (the directory containing `WSAS.slnx`), so relative paths such as `build\client\client.config.json`, `build\output\results.jsonl`, and `docker\docker-compose.yml` resolve consistently.

### Step 1: Select a Free Host Port
Finds an available TCP port (`8080..8999`, probing IPv4 wildcard/loopback and IPv6 loopback), saves `WSAS_PORT` into `build/runtime/service.env`, and prints it (emitting a warning if an existing `WSAS_PORT` value changed):

```powershell
.\01_Find-FreePort.ps1
```

### Step 2: Generate an API Key Token
Generates a random 43-character URL-safe ASCII token (`[A-Za-z0-9_-]`), saves it into `build/secrets/Authentication__ApiKey`, and prints it (emitting a warning if overwriting an existing key so any running container and `client.config.json` can be refreshed):

```powershell
.\02_New-ApiKey.ps1
```

### Step 3: Build (or Rebuild) the Docker Image
Verifies Docker CLI, Linux-containers mode, and Docker Compose v2, then builds `wsas-service:local` via `docker/docker-compose.yml` using BuildKit caching:

```powershell
.\03_Build-ServiceImage.ps1
# Force a clean rebuild without cache:
.\03_Build-ServiceImage.ps1 -NoCache
```

### Step 4: Start the Service Container
Validates configuration, checks that `wsas-service:local` exists and the target host port is free, starts `wsas-service` in detached mode mapped to `WSAS_PORT` from `build/runtime/service.env`, mounts `build/secrets/` read-only into `/run/secrets`, and polls authenticated `GET /health` until HTTP `200` (failing fast if the container exits unexpectedly). If `wsas-service` is already running, it prints an informational notice, warns if override flags (`-Port`, `-ApiKey`, `-Foreground`, `-LogLevel`, `-LogFormat`) were ignored, and exits `0` without restarting or modifying secrets:

```powershell
.\04_Start-ServiceContainer.ps1

# Optional explicit overrides, log verbosity/format, or foreground logs:
.\04_Start-ServiceContainer.ps1 -Port 8090 -ApiKey "replace-with-32-plus-char-ascii-api-key-01234567"
.\04_Start-ServiceContainer.ps1 -LogLevel Debug -LogFormat simple
.\04_Start-ServiceContainer.ps1 -Foreground
```

### Step 5: Build the Native AOT Test Client (`WSASClient.exe`)
Publishes `src/WSAS.Client` as a standalone Native AOT executable to `build/client/WSASClient.exe` and writes a synced `build/client/client.config.json` (warning if `build/runtime/service.env` or `build/secrets/Authentication__ApiKey` is missing so fallback defaults are visible):

```powershell
.\05_Build-ClientAot.ps1
```

### Step 6: Run the Test Client

`.\06_Run-Client.ps1` passes all client CLI options through to `WSASClient.exe` (including `-Metrics`, `-DisableMeasurementsCountCheck`, `0` or `> 1000m` measurement counts, and raw trailing CLI options) and supports running up to `10` concurrent instances via `-Instances <1..10>`:

- **Single instance (`-Instances 1`, default):** Uses the configured filename directly (e.g. `build/output/results.jsonl` or `outputFile` from `-ConfigFile`) and streams directly to the console.
- **Concurrent instances (`-Instances 2..10`):** Runs all instances concurrently with identical settings, captures each instance's `stdout` and `stderr` without interleaving, and prints each instance sequentially (`Instance 0`..`N-1`) upon completion. When file output is enabled, it resolves the target directory and base filename from CLI (`-OutputFile` / `-o` / `--output`) if provided, otherwise from `-ConfigFile`'s `outputFile` (or `build/output/results.jsonl` when no config file is used), and passes `--output <dir>/<stem>_<yyyyMMdd_HHmmss>_<index><ext>` (using the script start timestamp and zero-based index) to each instance.
- **`-NoOutputFile` with `-ConfigFile`:** Because `WSASClient.exe` has no flag to unset a JSON config's `outputFile`, concurrent runs (`-Instances > 1`) fail fast if `-NoOutputFile` is combined with a config that defines a non-empty `outputFile` (omit `-NoOutputFile` for unique per-instance files, or set `"outputFile": null` in the config).

```powershell
# Single-instance runs (reads port from build/runtime/service.env and token from build/secrets/Authentication__ApiKey):
.\06_Run-Client.ps1 -Measurements 100k
.\06_Run-Client.ps1 -Measurements 100k -Metrics
.\06_Run-Client.ps1 -Measurements 0 -DisableMeasurementsCountCheck
.\06_Run-Client.ps1 -Measurements 10m -Seed 42
.\06_Run-Client.ps1 -ConfigFile .\build\client\client.config.json -Measurements 1m
.\06_Run-Client.ps1 -ConfigFile .\examples\client-configs\client.100k.metrics.json -Port 8080 -ApiKey "<token>"

# Concurrent runs (-Instances 2..10): outputs printed sequentially, unique files <stem>_<yyyyMMdd_HHmmss>_<index><ext>:
.\06_Run-Client.ps1 -Measurements 100k -Instances 4 -Metrics
.\06_Run-Client.ps1 -ConfigFile .\build\client\client.config.json -Measurements 1m -Instances 3
.\06_Run-Client.ps1 -ConfigFile .\build\client\client.config.json -OutputFile .\build\output\batch.jsonl -Instances 3

# Raw pass-through CLI arguments (after `--` if passing switches directly to WSASClient.exe):
.\06_Run-Client.ps1 -ConfigFile .\build\client\client.config.json -Instances 2 -- --output .\build\output\custom.jsonl --measurements 0 --disable-measurements-count-check

# Or invoke WSASClient.exe directly:
.\build\client\WSASClient.exe --config .\build\client\client.config.json
.\build\client\WSASClient.exe -c .\build\client\client.config.json -n 5m --metrics -o .\build\output\run-5m-metrics.jsonl
.\build\client\WSASClient.exe --url http://localhost:8080 --token "<token>" --measurements 1m --output .\build\output\results.jsonl
.\build\client\WSASClient.exe --help
```

On HTTP `200`, `WSASClient.exe` prints total HTTP round-trip elapsed time to `stderr` (`Round-trip time: <ms> ms (<N> measurements)`) while keeping `stdout` and `--output` strictly pure JSONL.

> [!NOTE]
> **Example ports:** Port numbers shown in the examples above (`8080` in `--url`, `8090` in Step 4's `-Port` override) are for demonstration only. When following the script workflow, obtain the actual host port (`WSAS_PORT`) from `build/runtime/service.env` generated by `.\01_Find-FreePort.ps1` (`.\05_Build-ClientAot.ps1` and `.\06_Run-Client.ps1` read it automatically).

Press `Ctrl+C` during a run to cancel cleanly: the client aborts the HTTP upload, deletes any temporary `.tmp` output file, and exits with code `130`.

*(See [Section 6](#6-stopping--full-teardown) when you are ready to stop the service and remove runtime artifacts.)*

---

## 5. Raw CLI Operations (Without PowerShell Scripts)

> [!IMPORTANT]
> **Working directory requirement:** Every `dotnet`, `docker`, `docker compose`, `WSASClient.exe`, and `curl.exe` command below **must be executed from the root of the workspace** (the directory containing `WSAS.slnx`).

Every build, test, run, publish, and probe operation can be executed directly with standard `dotnet`, `docker`, `docker compose`, and `curl.exe` commands without invoking any `*.ps1` script.

> [!NOTE]
> **Example ports:** The port numbers used in the commands below (`8080`, `5080`) are for demonstration only. If you ran `.\01_Find-FreePort.ps1`, read the actual host port (`WSAS_PORT`) from `build/runtime/service.env` and substitute it in place of the example port.

### Build Solution & Run Automated Tests

```powershell
# Build entire solution in Release (also runs AOT/trim and configuration source-gen analyzers)
dotnet build WSAS.slnx -c Release

# Run all test suites across the solution (Microsoft.Testing.Platform)
dotnet test --solution WSAS.slnx -c Release --no-build

# Or run individual test projects directly
dotnet test --project src/Tests/WSAS.Tests/WSAS.Tests.csproj -c Release
dotnet test --project src/Tests/WSAS.Service.IntegrationTests/WSAS.Service.IntegrationTests.csproj -c Release
dotnet test --project src/Tests/WSAS.Client.Tests/WSAS.Client.Tests.csproj -c Release
```

### Run & Probe `WSAS.Service` Locally (No Docker, No Scripts)

```powershell
# Terminal 1: Start WSAS.Service with an explicit >= 32-char ASCII API key
$env:Authentication__ApiKey = "replace-with-32-plus-char-ascii-api-key-01234567"
dotnet run --project src/WSAS.Service/WSAS.Service.csproj -c Release --urls http://localhost:5080

# Terminal 2: Verify authenticated /health (200 OK) and unauthenticated rejection (401)
curl.exe -i -H "X-Api-Key: replace-with-32-plus-char-ascii-api-key-01234567" http://localhost:5080/health
curl.exe -i http://localhost:5080/health
```

### Build & Run `WSAS.Service` with Raw `docker` CLI (No Compose, No Scripts)

```powershell
docker build -f docker/Dockerfile -t wsas-service:local .

New-Item -ItemType Directory -Path build\secrets -Force | Out-Null
[System.IO.File]::WriteAllText((Resolve-Path build\secrets).Path + "\Authentication__ApiKey", "replace-with-32-plus-char-ascii-api-key-01234567", (New-Object System.Text.UTF8Encoding($false)))

docker run --rm -d --name wsas-service -p 8080:8080 `
  -v "$((Resolve-Path build\secrets).Path):/run/secrets:ro" `
  -e Logging__LogLevel__Default=Information `
  -e Logging__Console__FormatterName=json `
  wsas-service:local

curl.exe -i -H "X-Api-Key: replace-with-32-plus-char-ascii-api-key-01234567" http://localhost:8080/health
docker logs -f wsas-service
```

### Build & Run `WSAS.Service` with Raw `docker compose` CLI (No Scripts)

```powershell
docker compose -f docker/docker-compose.yml build wsas-service

New-Item -ItemType Directory -Path build\secrets -Force | Out-Null
[System.IO.File]::WriteAllText((Resolve-Path build\secrets).Path + "\Authentication__ApiKey", "replace-with-32-plus-char-ascii-api-key-01234567", (New-Object System.Text.UTF8Encoding($false)))

$env:WSAS_PORT = "8080"
$env:WSAS_LOG_LEVEL = "Information"
$env:WSAS_LOG_FORMAT = "json"
docker compose -f docker/docker-compose.yml up -d --no-build --force-recreate wsas-service

curl.exe -i -H "X-Api-Key: replace-with-32-plus-char-ascii-api-key-01234567" http://localhost:8080/health
```

### Publish or Run `WSAS.Client` Directly (No Scripts)

```powershell
# Option 1: Publish standalone Native AOT executable (requires MSVC C++ Build Tools)
dotnet publish src/WSAS.Client/WSAS.Client.csproj -c Release -o build/client
.\build\client\WSASClient.exe --url http://localhost:8080 --token "replace-with-32-plus-char-ascii-api-key-01234567" --measurements 100k --output build\output\results.jsonl

# Option 2: Run directly via dotnet CLI without compiling Native AOT (no C++ tools required)
dotnet run --project src/WSAS.Client/WSAS.Client.csproj -c Release -- --url http://localhost:8080 --token "replace-with-32-plus-char-ascii-api-key-01234567" --measurements 100k
```

### Send a Direct JSONL Request with `curl.exe`

```powershell
# Standard aggregation endpoint (0% metrics overhead)
curl.exe -sS -X POST http://localhost:8080/api/weather/aggregate `
  -H "X-Api-Key: replace-with-32-plus-char-ascii-api-key-01234567" `
  -H "Content-Type: application/x-ndjson; charset=utf-8" `
  --data-binary "@sample.jsonl"

# Metrics aggregation endpoint (appends trailing {"metrics":{...}} line and logs timing metrics)
curl.exe -sS -X POST http://localhost:8080/api/weather/aggregate/metrics `
  -H "X-Api-Key: replace-with-32-plus-char-ascii-api-key-01234567" `
  -H "Content-Type: application/x-ndjson; charset=utf-8" `
  --data-binary "@sample.jsonl"
```

### Step 7: Collect Service Container Logs to Host Filesystem (Optional)
Exports `wsas-service` logs (running or exited) from Docker to `build/logs/wsas-service_<yyyyMMdd_HHmmss>.log` (`exit 0` with an informational notice if no container exists):

```powershell
# Snapshot all buffered container logs into build/logs/wsas-service_<timestamp>.log:
.\07_Collect-ServiceLogs.ps1

# Optional flags (-Follow streams live to console and file; supports -Tail, -Since, -Timestamps, -OutputFile):
.\07_Collect-ServiceLogs.ps1 -Follow
.\07_Collect-ServiceLogs.ps1 -Tail 200 -Timestamps -OutputFile .\build\logs\recent.log
```

---

## 6. Stopping & Full Teardown

### Stop a Running Local Process or Container

```powershell
# Local non-Docker `dotnet run`: press Ctrl+C in the terminal hosting WSAS.Service

# Container started via .\04_Start-ServiceContainer.ps1 or docker compose
# (auto-exports logs to build/logs/wsas-service_<timestamp>.log before removal unless -SkipLogs is passed;
#  prints an informational notice and exits 0 if no running container is detected):
.\08_Stop-ServiceContainer.ps1
.\08_Stop-ServiceContainer.ps1 -SkipLogs
# Or raw Docker Compose:
docker compose -f docker/docker-compose.yml down --remove-orphans

# Container started via raw `docker run --rm ...` (auto-removes on stop):
docker stop wsas-service
```

### Full Cleanup (Container, Local Image & Generated Artifacts)

Use `.\09_Teardown-Environment.ps1` for an interactive teardown. It first detects and lists all items that will be removed (running or stopped `wsas-service` container, `wsas_default` network, `wsas-service:local` image, and files/subdirectories inside `build/` including `build/logs/`), explicitly notes that `build\.gitkeep` is preserved, and prompts for `[y/N]` confirmation (or exits `0` immediately if nothing is present). If Docker Desktop is unreachable, it emits a warning and still offers to clean `build/`.

```powershell
# Recommended interactive teardown (lists targets, preserves build\.gitkeep, prompts [y/N]):
.\09_Teardown-Environment.ps1

# Non-interactive teardown (skip prompt):
.\09_Teardown-Environment.ps1 -Force

# Or manual CLI cleanup:
docker compose -f docker/docker-compose.yml down --rmi local --remove-orphans
docker rm -f wsas-service
docker rmi wsas-service:local
Get-ChildItem -LiteralPath build -Force | Where-Object { $_.Name -ne '.gitkeep' } | Remove-Item -Recurse -Force

# Verify no wsas-service container remains:
docker ps -a --filter name=wsas-service
```

---

## 7. API Key & Service Configuration

- **Authentication settings (`Authentication`):** `ApiKey` (loaded from mounted `/run/secrets/Authentication__ApiKey` via `AddKeyPerFile`, or `Authentication__ApiKey` environment variable), `HeaderName` (default `"X-Api-Key"`), `MaxHeaderBytes` (default `256`).
- **Fail-closed startup validation:** `WSAS.Service` refuses to start if `Authentication:ApiKey` is missing, empty, contains whitespace/control/non-ASCII characters, or exceeds `MaxHeaderBytes`. Keys shorter than `32` characters log a startup warning.
- **Constant-time check:** `ApiKeyAuthenticationMiddleware` hashes both the configured key and incoming header value with SHA-256 and compares them via `CryptographicOperations.FixedTimeEquals` before reading the request body. Unauthorized requests return `401 Unauthorized` with `WWW-Authenticate: ApiKey`, `Connection: close`, and RFC 9457 `application/problem+json`.
- **Core & streaming bounds (`Wsas:Core` / `Wsas:Streaming`):** Defaults in `src/WSAS.Service/appsettings.json` configure `InitialCapacity = 1024`, an arbitrary hard cap of `MaxUniqueStations = 100000` (enforced in code without target-platform RAM/CPU/network balancing, well above the `5,000` soft assumption), `MaxLineBytes = 1024`, `MaxRecords = 1000000000` (enforced independently of line/station byte lengths; payloads exceeding `MaxRecords` fail immediately with HTTP `413 Payload Too Large` `RecordLimitExceeded`, `Connection: close`, and correlated `Warning` logs `1002`/`2002`), `RoundingMode = "AwayFromZero"`, `FlushBatchSize = 256`, `MaxRequestBodyBytes = 200000000000` (`200 GB`), `MinRequestBodyBytesPerSecond = 1024`, `MinRequestBodyGracePeriodSeconds = 30`, `RequestHeadersTimeoutSeconds = 30`, `KeepAliveTimeoutSeconds = 130`, and `ShutdownTimeoutSeconds = 120`.
- **Client configuration precedence:** `CLI flags > JSON config file (--config) > Built-in defaults`. Unknown JSON properties are rejected (`Exit 2`) so typos fail fast. By default `"disableMeasurementsCountCheck"` is `false` (enforcing `1..1000m`); setting `"disableMeasurementsCountCheck": true` (or `--disable-measurements-count-check`) disables both lower (`1`) and upper (`1000m`) bounds checks so `0` and `> 1000m` (e.g., `2000m`) can be sent while negative counts remain rejected.

### Example `client.config.json` & Config Presets

The port in `"url"` (`8080`) is for demonstration only; obtain the actual `WSAS_PORT` from `build/runtime/service.env` generated by `.\01_Find-FreePort.ps1` (automatically synced into `build/client/client.config.json` by `.\05_Build-ClientAot.ps1` with `"metrics": false` and `"disableMeasurementsCountCheck": false` by default):

```json
{
  "url": "http://localhost:8080",
  "apiKey": "replace-with-your-generated-token",
  "apiKeyHeader": "X-Api-Key",
  "measurements": "1m",
  "outputFile": "./build/output/results.jsonl",
  "chunkBytes": 65536,
  "seed": null,
  "timeoutSeconds": 0,
  "metrics": false,
  "disableMeasurementsCountCheck": false
}
```

Example enabling metrics (`POST /api/weather/aggregate/metrics`) for `10m` measurements (can be overridden at runtime with `--metrics=false`):

```json
{
  "url": "http://localhost:8080",
  "apiKey": "replace-with-your-generated-token",
  "apiKeyHeader": "X-Api-Key",
  "measurements": "10m",
  "outputFile": "./build/output/results-10m-metrics.jsonl",
  "chunkBytes": 131072,
  "seed": null,
  "timeoutSeconds": 0,
  "metrics": true
}
```

Additional ready-to-use templates are stored in `examples/client-configs/`:

| Config File | Measurements | `"metrics"` | `chunkBytes` | Notes |
|---|---|---|---|---|
| `examples/client-configs/client.100k.default.json` | `100k` | `false` | `65536` | Fast smoke run against `/api/weather/aggregate`. |
| `examples/client-configs/client.100k.metrics.json` | `100k` | `true` | `65536` | Deterministic (`"seed": 42`) smoke run with metrics. |
| `examples/client-configs/client.1m.default.json` | `1m` | `false` | `65536` | Medium run without metrics. |
| `examples/client-configs/client.10m.metrics.json` | `10m` | `true` | `131072` | 10M-row throughput & latency telemetry run. |
| `examples/client-configs/client.100m.default.json` | `100m` | `false` | `262144` | 100M-row baseline fast-path run. |
| `examples/client-configs/client.1000m.default.json` | `1000m` | `false` | `262144` | Full 1B-row (`1000m`) baseline run without metrics. |
| `examples/client-configs/client.1000m.metrics.json` | `1000m` | `true` | `262144` | Full 1B-row (`1000m`) scale run with metrics enabled. |
| `examples/client-configs/client.2000m.exceed-limit.json` | `2000m` | `false` | `262144` | Sets `"disableMeasurementsCountCheck": true` to test service `413 RecordLimitExceeded` enforcement. |
| `examples/client-configs/client.2000m.exceed-limit.metrics.json` | `2000m` | `true` | `262144` | Sets `"disableMeasurementsCountCheck": true` against `/api/weather/aggregate/metrics`. |

### `WSASClient` Exit Codes

| Exit Code | Meaning |
|---|---|
| `0` | Success (HTTP `200`, JSONL written to `stdout` and optional output file; round-trip time printed to `stderr`). |
| `1` | Runtime / HTTP / service / I/O error (`ProblemDetails` printed to `stderr`; no output file written). |
| `2` | CLI syntax, JSON config format, unknown property, missing required field, or out-of-bounds value. |
| `130` | Graceful cancellation via `Ctrl+C` (`SIGINT`) or `SIGTERM` (temp output cleaned up). |

---

## 8. Example Input & Output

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

### Metrics Response (`POST /api/weather/aggregate/metrics`, `200 OK`)

Returns the identical sorted station lines followed by one trailing metrics JSONL line:

```json
{"stationName":"Bulawayo","min":8.9,"mean":8.9,"max":8.9}
{"stationName":"Hamburg","min":12.0,"mean":23.1,"max":34.2}
{"stationName":"St. John's","min":-2.5,"mean":2.5,"max":7.5}
{"metrics":{"correlationId":"0HN...","recordsProcessed":5,"uniqueStations":3,"payloadDeliveryMs":0.421,"payloadWallMs":0.390,"parseAndAccumulateMs":0.082,"avgRecordNs":16400.0,"responseGenerationMs":0.115,"totalSessionMs":0.505,"responseHandlingMs":0.132,"totalRequestMs":0.553}}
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

## 9. Design Decisions & Performance Considerations

- **Isolated `WSAS.Core` engine & immutable configuration boundary:** Consumers only interact with `WSAS.Core` via `WsasCoreFactory` and the read-only `IWsasCoreConfiguration` contract, receiving `IWeatherAggregatorFactory` from `WSAS.Common`. Every configuration property is cloned once into an internal immutable snapshot before validation and private pipeline instantiation, keeping internal services out of host DI and eliminating post-startup mutation / TOCTOU issues.
- **True `O(unique stations)` streaming memory:** `WSAS.Service` reads directly from `HttpContext.Request.BodyReader` (`PipeReader`) and frames lines across arbitrary TCP chunk boundaries with `SequenceReader<byte>` and `Utf8JsonReader` without buffering the HTTP payload.
- **Asymmetric I/O (streamed request, simplified response route):** While the `10+ GB` input must be streamed to avoid buffering up to `1,000,000,000` rows, global alphabetical sorting requires reaching EOF first anyway. Under the soft `<= 5,000` unique-station assumption (~400-795 KB output), the response route can target a simplified single-payload delivery model without investigating response streaming, while the code enforces only the arbitrary `100,000` `Wsas:Core:MaxUniqueStations` hard cap (not tuned to target memory, CPU cores, or network bandwidth).
- **Zero-allocation hot path:** Station folding uses stack buffers (`stackalloc`), custom FNV-1a + Murmur3 64-bit hashing with per-session random seeds (hash-flooding resistance), and a flat `ArrayPool<T>`-backed open-addressing hash table + contiguous UTF-8 key arena.
- **Exact fixed-point temperature arithmetic:** Temperatures are decoded directly from UTF-8 bytes into `short` integer tenths (`-999..999`) and accumulated in `long` sums (`StationStats`), eliminating IEEE-754 floating-point drift across `1,000,000,000` records while preserving exact `.0` 1-decimal formatting.
- **Configurable Kestrel streaming bounds (`Wsas:Streaming`):** Defaults allow `200 GB` request bodies while retaining active slow-loris protection (`MinRequestBodyBytesPerSecond = 1024`, `MinRequestBodyGracePeriodSeconds = 30`), header/keep-alive timeouts, and `120s` graceful shutdown drain.
- **Minimal dependencies & Native AOT compatibility:** All projects rely exclusively on the `.NET 10` BCL and first-party Microsoft packages (`WSAS.Core` references only `Microsoft.Extensions.Logging.Abstractions`; `WSAS.Client` has zero NuGet dependencies and compiles to standalone Native AOT via `System.Text.Json` source generation).

---

## 10. Container Logging & Observability

`WSAS.Service` and `WSAS.Core` emit compile-time source-generated `[LoggerMessage]` events (`EventId` `1000..1008` and `2000..2015`) **only at lifecycle, chunk/session, and request boundaries** (startup/shutdown, auth failures, aggregation completion/abort/error), never per input measurement line and never logging configured or caller-supplied API keys:

- **Strict endpoint-driven metrics isolation:**
  - `POST /api/weather/aggregate` emits only `O(1)` boundary logs (`2013` `RequestPayloadStarted`, `2014` `RequestPayloadDelivered`, `2004` `AggregationCompleted`, plus Core `1000..1004`), collects **zero metrics**, and incurs **0% timing overhead**.
  - `POST /api/weather/aggregate/metrics` additionally emits `1006` (`Warning`: throughput-degradation notice when metrics collection is active), `1007` (`SessionComputationMetrics`), `1008` (`SessionResponseMetrics`), and `2015` (`RequestTimingMetrics`), all tagged with `CorrelationId`.

- **12-Factor delivery (`stdout`):** Inside the container, all log levels write chronologically to `stdout` (`Logging:Console:LogToStandardErrorThreshold = None`) with zero local rolling log files inside the container image and zero third-party logging dependencies.
- **Docker log rotation:** `docker/docker-compose.yml` configures Docker's `json-file` logging driver with `max-size: "10m"` and `max-file: "3"` (capped at 30 MB per container).
- **Built-in formatters & UTC timestamps:**
  - `appsettings.json` (container / `Production` default) uses `Logging:Console:FormatterName = "json"` with UTC ISO-8601 timestamps (`yyyy-MM-ddTHH:mm:ss.fffZ`) for structured machine parsing.
  - `appsettings.Development.json` defaults to `"simple"` single-line UTC text for local IDE readability.
- **Runtime configuration overrides (no image rebuild required):**
  - Environment variables in `docker/docker-compose.yml`: `Logging__LogLevel__Default` (`WSAS_LOG_LEVEL`, default `Information`) and `Logging__Console__FormatterName` (`WSAS_LOG_FORMAT`, default `json`).
  - Script flags: `.\04_Start-ServiceContainer.ps1 -LogLevel Debug -LogFormat simple`.
- **Inspecting or exporting logs on Windows host:**

  ```powershell
  # Via PowerShell helper script (writes UTF-8 log to build/logs/wsas-service_<timestamp>.log):
  .\07_Collect-ServiceLogs.ps1
  .\07_Collect-ServiceLogs.ps1 -Follow

  # Note: .\08_Stop-ServiceContainer.ps1 also automatically saves container logs to build/logs/
  # before stopping/removing the container (pass -SkipLogs to opt out).

  # Or raw Docker CLI:
  docker logs -f wsas-service
  docker stats wsas-service
  New-Item -ItemType Directory -Path build\logs -Force | Out-Null
  docker logs wsas-service > build\logs\wsas-service.log
  ```
