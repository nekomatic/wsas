# How-To Guide: Build, Configure, Run, and Verify WSAS

This guide provides step-by-step instructions for building, testing, containerizing, configuring, running, and tearing down the Weather Station Aggregation Service (`WSAS.Service`) and its Native AOT test client (`WSASClient.exe`).

## Prerequisites and Workspace Layout

```mermaid
flowchart LR
    OS["Windows 10/11 (x64) + PowerShell 5.1 / 7+"] --> Docker["Docker Desktop (Linux Containers + Compose v2)"]
    OS --> Sdk[".NET 10+ SDK"]
    Sdk --> Cpp["MSVC C++ Desktop Workload (for Native AOT client only)"]
    Docker --> Root["Run all commands from workspace root (WSAS.slnx)"]
    Sdk --> Root
```

- **Operating System:** Windows 10 or Windows 11 (x64).
- **PowerShell:** PowerShell 7+ (`pwsh`, recommended) or built-in Windows PowerShell `5.1` (all `01_`..`09_` scripts support both). All scripts report script-level failures as concise `ERROR:` lines with exit code `1` and use exit code `0` for idempotent no-op states (`04_` already running, `07_` no container found, `08_` not running, `09_` nothing to remove or cancelled); `06_Run-Client.ps1` forwards `WSASClient.exe` exit codes (`0`, `1`, `2`, `130`) once the client launches.
- **Docker Desktop for Windows:** Installed, running in **Linux containers** mode, with **Docker Compose v2+** (`docker compose`) on `PATH`.
- **.NET 10+ SDK:** Required for building, testing, running locally, and publishing `WSASClient`.
- **Visual Studio 2022 / Build Tools C++ Desktop Development Workload:** Required only when publishing `WSAS.Client` as Native AOT (`PublishAot=true`) on Windows. Running `WSAS.Client` via `dotnet run` or running only containerized `WSAS.Service` does not require local C++ build tools.

> [!IMPORTANT]
> **Working directory requirement:** Every PowerShell script (`.\*.ps1`), `dotnet`, `docker`, `docker compose`, `WSASClient.exe`, and `curl.exe` command in this guide **must be executed from the root of the workspace** (the directory containing `WSAS.slnx`), so relative paths such as `build\client\client.config.json`, `build\output\results.jsonl`, and `docker\docker-compose.yml` resolve consistently.

| Generated Path (`build/`, contents gitignored; `build/.gitkeep` tracked) | Purpose |
|---|---|
| `build/runtime/service.env` | Stores selected host port `WSAS_PORT` (UTF-8 without BOM) |
| `build/secrets/Authentication__ApiKey` | API key token mounted read-only at `/run/secrets` |
| `build/client/WSASClient.exe` | Published Native AOT standalone executable |
| `build/client/client.config.json` | Synced JSON client configuration (`service.env` + `secrets`) |
| `build/output/results.jsonl` | Default saved JSONL output file from client runs |
| `build/logs/` | Exported container log files (`wsas-service_<timestamp>.log`) |

## Quick Start (PowerShell Script Workflow)

```mermaid
flowchart LR
    S1["01_Find-FreePort.ps1"] --> S2["02_New-ApiKey.ps1"]
    S2 --> S3["03_Build-ServiceImage.ps1"]
    S3 --> S4["04_Start-ServiceContainer.ps1"]
    S4 --> S5["05_Build-ClientAot.ps1"]
    S5 --> S6["06_Run-Client.ps1"]
    S6 --> S7["07_Collect-ServiceLogs.ps1 (Optional)"]
    S7 --> S8["08_Stop-ServiceContainer.ps1"]
    S8 --> S9["09_Teardown-Environment.ps1"]
```

### Step 1: Select a Free Host Port

Finds an available TCP port (`8080..8999`, probing IPv4 wildcard/loopback and IPv6 loopback), saves `WSAS_PORT` into `build/runtime/service.env`, and prints it (warning if an existing `WSAS_PORT` changed):

```powershell
.\01_Find-FreePort.ps1
```

### Step 2: Generate an API Key Token

Generates a random 43-character URL-safe ASCII token (`[A-Za-z0-9_-]`), saves it into `build/secrets/Authentication__ApiKey`, and prints it (warning if overwriting an existing key):

```powershell
.\02_New-ApiKey.ps1
```

### Step 3: Build (or Rebuild) the Docker Image

Verifies Docker CLI, Linux-containers mode, and Docker Compose v2, then builds `wsas-service:local` via `docker/docker-compose.yml`:

```powershell
.\03_Build-ServiceImage.ps1
# Force a clean rebuild without cache:
.\03_Build-ServiceImage.ps1 -NoCache
```

### Step 4: Start the Service Container

Validates configuration, checks that `wsas-service:local` exists and the target host port is free, starts `wsas-service` in detached mode mapped to `WSAS_PORT` from `build/runtime/service.env`, mounts `build/secrets/` read-only into `/run/secrets`, and polls authenticated `GET /health` until HTTP `200`. If `wsas-service` is already running, it prints an informational notice, warns if override flags were ignored, and exits `0` without restarting:

```powershell
.\04_Start-ServiceContainer.ps1

# Optional explicit overrides, log verbosity/format, or foreground logs:
.\04_Start-ServiceContainer.ps1 -Port 8090 -ApiKey "replace-with-32-plus-char-ascii-api-key-01234567"
.\04_Start-ServiceContainer.ps1 -LogLevel Debug -LogFormat simple
.\04_Start-ServiceContainer.ps1 -Foreground
```

### Step 5: Build the Native AOT Test Client (`WSASClient.exe`)

Publishes `src/WSAS.Client` as a standalone Native AOT executable to `build/client/WSASClient.exe` and writes a synced `build/client/client.config.json`:

```powershell
.\05_Build-ClientAot.ps1
```

### Step 6: Run the Test Client

`.\06_Run-Client.ps1` passes all client CLI options through to `WSASClient.exe` (including `-Metrics`, `-DisableMeasurementsCountCheck`, `0` or `> 1000m` counts, and raw trailing arguments) and supports running up to `10` concurrent instances via `-Instances <1..10>`:

- **Single instance (`-Instances 1`, default):** Uses the configured filename directly (e.g., `build/output/results.jsonl`) and streams directly to the console.
- **Concurrent instances (`-Instances 2..10`):** Runs instances concurrently, captures `stdout`/`stderr` without interleaving, prints each instance sequentially (`Instance 0`..`N-1`) on completion, and writes per-instance files named `<stem>_<yyyyMMdd_HHmmss>_<index><ext>`.
- **`-NoOutputFile` with `-ConfigFile`:** Concurrent runs (`-Instances > 1`) fail fast if `-NoOutputFile` is combined with a config that defines a non-empty `outputFile` (omit `-NoOutputFile` or set `"outputFile": null`).

```powershell
# Single-instance runs (reads port from build/runtime/service.env and token from build/secrets/Authentication__ApiKey):
.\06_Run-Client.ps1 -Measurements 100k
.\06_Run-Client.ps1 -Measurements 100k -Metrics
.\06_Run-Client.ps1 -Measurements 0 -DisableMeasurementsCountCheck
.\06_Run-Client.ps1 -Measurements 10m -Seed 42
.\06_Run-Client.ps1 -ConfigFile .\build\client\client.config.json -Measurements 1m
.\06_Run-Client.ps1 -ConfigFile .\client-configs-examples\client.100k.metrics.json -Port 8080 -ApiKey "<token>"

# Concurrent runs (-Instances 2..10):
.\06_Run-Client.ps1 -Measurements 100k -Instances 4 -Metrics
.\06_Run-Client.ps1 -ConfigFile .\build\client\client.config.json -Measurements 1m -Instances 3
.\06_Run-Client.ps1 -ConfigFile .\build\client\client.config.json -OutputFile .\build\output\batch.jsonl -Instances 3

# Raw pass-through CLI arguments:
.\06_Run-Client.ps1 -ConfigFile .\build\client\client.config.json -Instances 2 -- --output .\build\output\custom.jsonl --measurements 0 --disable-measurements-count-check

# Or invoke WSASClient.exe directly:
.\build\client\WSASClient.exe --config .\build\client\client.config.json
.\build\client\WSASClient.exe -c .\build\client\client.config.json -n 5m --metrics -o .\build\output\run-5m-metrics.jsonl
.\build\client\WSASClient.exe --url http://localhost:8080 --token "<token>" --measurements 1m --output .\build\output\results.jsonl
.\build\client\WSASClient.exe --help
```

On HTTP `200`, `WSASClient.exe` prints round-trip elapsed time to `stderr` (`Round-trip time: <ms> ms (<N> measurements)`) while keeping `stdout` and `--output` pure JSONL. Press `Ctrl+C` during a run to abort cleanly, remove any temporary `.tmp` output file, and exit with code `130`.

> [!NOTE]
> **Example ports:** Port numbers shown in the examples above (`8080` in `--url`, `8090` in Step 4's `-Port` override) are for demonstration only. When following the script workflow, obtain the actual host port (`WSAS_PORT`) from `build/runtime/service.env` generated by `.\01_Find-FreePort.ps1` (`.\05_Build-ClientAot.ps1` and `.\06_Run-Client.ps1` read it automatically).

### Step 7: Collect Service Container Logs (Optional)

Exports `wsas-service` logs (running or exited) from Docker to `build/logs/wsas-service_<yyyyMMdd_HHmmss>.log`:

```powershell
.\07_Collect-ServiceLogs.ps1
.\07_Collect-ServiceLogs.ps1 -Follow
.\07_Collect-ServiceLogs.ps1 -Tail 200 -Timestamps -OutputFile .\build\logs\recent.log
```

### Step 8: Stop the Service Container

Auto-exports container logs to `build/logs/wsas-service_<timestamp>.log` (unless `-SkipLogs` is passed) and stops/removes the container:

```powershell
.\08_Stop-ServiceContainer.ps1
.\08_Stop-ServiceContainer.ps1 -SkipLogs
```

### Step 9: Full Teardown

Inspects and lists the `wsas-service` container, `wsas_default` network, `wsas-service:local` image, and `build/` artifacts (preserving `build\.gitkeep`), then prompts `[y/N]` before removing them:

```powershell
.\09_Teardown-Environment.ps1
# Non-interactive teardown:
.\09_Teardown-Environment.ps1 -Force
```

## Raw CLI Operations (Without PowerShell Scripts)

```mermaid
flowchart TD
    Source["Workspace Root (WSAS.slnx)"] --> BuildTest["dotnet build / dotnet test"]
    Source --> LocalRun["dotnet run (WSAS.Service on http://localhost:5080)"]
    Source --> DockerCli["docker build + docker run"]
    Source --> ComposeCli["docker compose build + up"]
    Source --> ClientRun["dotnet publish (AOT) or dotnet run (WSAS.Client)"]
    LocalRun --> CurlProbe["curl.exe /health and /api/weather/aggregate"]
    DockerCli --> CurlProbe
    ComposeCli --> CurlProbe
```

> [!NOTE]
> **Example ports:** The port numbers used in the raw commands below (`8080`, `5080`) are for demonstration only. If you ran `.\01_Find-FreePort.ps1`, read the actual host port (`WSAS_PORT`) from `build/runtime/service.env` and substitute it for the example port.

### Build Solution and Run Automated Tests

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

### Run and Probe `WSAS.Service` Locally

```powershell
# Terminal 1: Start WSAS.Service with an explicit >= 32-char ASCII API key
$env:Authentication__ApiKey = "replace-with-32-plus-char-ascii-api-key-01234567"
dotnet run --project src/WSAS.Service/WSAS.Service.csproj -c Release --urls http://localhost:5080

# Terminal 2: Verify authenticated /health (200 OK) and unauthenticated rejection (401)
curl.exe -i -H "X-Api-Key: replace-with-32-plus-char-ascii-api-key-01234567" http://localhost:5080/health
curl.exe -i http://localhost:5080/health
```

### Build and Run `WSAS.Service` with Raw `docker` CLI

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

### Build and Run `WSAS.Service` with Raw `docker compose` CLI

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

### Publish or Run `WSAS.Client` Directly

```powershell
# Option 1: Publish standalone Native AOT executable (requires MSVC C++ Build Tools)
dotnet publish src/WSAS.Client/WSAS.Client.csproj -c Release -o build/client
.\build\client\WSASClient.exe --url http://localhost:8080 --token "replace-with-32-plus-char-ascii-api-key-01234567" --measurements 100k --output build\output\results.jsonl

# Option 2: Run directly via dotnet CLI without compiling Native AOT (no C++ tools required)
dotnet run --project src/WSAS.Client/WSAS.Client.csproj -c Release -- --url http://localhost:8080 --token "replace-with-32-plus-char-ascii-api-key-01234567" --measurements 100k
```

### Send a Direct JSONL Request with `curl.exe`

```powershell
# Create sample.jsonl in the workspace root using the 5-line example payload (UTF-8 without BOM)
$sample = @(
  '{"stationName":"hamburg","temperature":12.0}'
  '{"stationName":"Bulawayo","temperature":8.9}'
  '{"stationName":"HAMBURG","temperature":34.2}'
  '{"stationName":"st. john''s","temperature":-2.5}'
  '{"stationName":"ST. JOHN''S","temperature":7.5}'
) -join "`n"
[System.IO.File]::WriteAllText((Join-Path $PWD 'sample.jsonl'), $sample + "`n", (New-Object System.Text.UTF8Encoding($false)))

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

### Manual Stop and Cleanup

```powershell
# Stop Compose container or raw docker container:
docker compose -f docker/docker-compose.yml down --remove-orphans
docker stop wsas-service

# Remove Compose container, network, and image:
docker compose -f docker/docker-compose.yml down --rmi local --remove-orphans
# Or via raw Docker CLI:
docker rm -f wsas-service
docker rmi wsas-service:local

# Remove generated build artifacts while keeping build\.gitkeep:
Get-ChildItem -LiteralPath build -Force | Where-Object { $_.Name -ne '.gitkeep' } | Remove-Item -Recurse -Force

# Verify no wsas-service container remains:
docker ps -a --filter name=wsas-service
```

## API Key, Service, and Client Configuration

```mermaid
flowchart LR
    Secret["/run/secrets/Authentication__ApiKey or env var"] --> AuthCfg["Authentication (X-Api-Key, MaxHeaderBytes=256)"]
    AppCfg["src/WSAS.Service/appsettings.json"] --> CoreCfg["Wsas:Core (Cap=100k, Line=1024, MaxRecords=1B)"]
    AppCfg --> StreamCfg["Wsas:Streaming (Body=200GB, SlowLoris=1024B/s)"]
    ClientCfg["CLI Flags > JSON Config > Built-In Defaults"] --> ClientExe["WSASClient.exe"]
```

- **Authentication (`Authentication`):** `ApiKey` (loaded from mounted `/run/secrets/Authentication__ApiKey` or `Authentication__ApiKey` environment variable), `HeaderName` (default `"X-Api-Key"`), `MaxHeaderBytes` (default `256`). Startup fails closed if `ApiKey` is missing, empty, or invalid; keys under `32` characters log a warning.
- **Core and streaming defaults (`Wsas:Core` / `Wsas:Streaming`):** `InitialCapacity = 1024`, `MaxUniqueStations = 100000`, `MaxLineBytes = 1024`, `MaxRecords = 1000000000`, `RoundingMode = "AwayFromZero"`, `FlushBatchSize = 256`, `MaxRequestBodyBytes = 200000000000` (`200 GB`), `MinRequestBodyBytesPerSecond = 1024`, `MinRequestBodyGracePeriodSeconds = 30`, `RequestHeadersTimeoutSeconds = 30`, `KeepAliveTimeoutSeconds = 130`, and `ShutdownTimeoutSeconds = 120`.
- **Client precedence:** `CLI flags > JSON config file (--config) > Built-in defaults`. Unknown JSON properties fail fast (`Exit 2`). Setting `"disableMeasurementsCountCheck": true` (or `--disable-measurements-count-check`) disables `1..1000m` bounds checks while still rejecting negative counts.

### Example `client.config.json`

The port in `"url"` (`8080`) is for demonstration only; obtain the actual `WSAS_PORT` from `build/runtime/service.env` generated by `.\01_Find-FreePort.ps1` (`.\05_Build-ClientAot.ps1` syncs `url` and `apiKey` into `build/client/client.config.json` with `"measurements": "100k"` and omits `"seed"`, which is optional):

```json
{
  "url": "http://localhost:8080",
  "apiKey": "replace-with-your-generated-token",
  "apiKeyHeader": "X-Api-Key",
  "measurements": "100k",
  "outputFile": "./build/output/results.jsonl",
  "chunkBytes": 65536,
  "seed": null,
  "timeoutSeconds": 0,
  "metrics": false,
  "disableMeasurementsCountCheck": false
}
```

### Ready-to-Use Client Config Presets (`client-configs-examples/`)

| Config File | Measurements | `"metrics"` | `chunkBytes` | Purpose |
|---|---|---|---|---|
| `client-configs-examples/client.100k.default.json` | `100k` | `false` | `65536` | Fast smoke run against `/api/weather/aggregate` |
| `client-configs-examples/client.100k.metrics.json` | `100k` | `true` | `65536` | Deterministic (`"seed": 42`) smoke run with metrics |
| `client-configs-examples/client.1m.default.json` | `1m` | `false` | `65536` | Medium run without metrics |
| `client-configs-examples/client.10m.metrics.json` | `10m` | `true` | `131072` | 10M-row throughput and latency telemetry run |
| `client-configs-examples/client.100m.default.json` | `100m` | `false` | `262144` | 100M-row baseline fast-path run |
| `client-configs-examples/client.1000m.default.json` | `1000m` | `false` | `262144` | Full 1B-row (`1000m`) baseline run without metrics |
| `client-configs-examples/client.1000m.metrics.json` | `1000m` | `true` | `262144` | Full 1B-row (`1000m`) scale run with metrics enabled |
| `client-configs-examples/client.2000m.exceed-limit.json` | `2000m` | `false` | `262144` | Tests `413 RecordLimitExceeded` using `"disableMeasurementsCountCheck": true` |
| `client-configs-examples/client.2000m.exceed-limit.metrics.json` | `2000m` | `true` | `262144` | Tests `413 RecordLimitExceeded` against `/api/weather/aggregate/metrics` |

### `WSASClient` Exit Codes

| Exit Code | Meaning |
|---|---|
| `0` | Success (HTTP `200`, JSONL written to `stdout` and optional output file; round-trip time printed to `stderr`) |
| `1` | Runtime, HTTP, service, or I/O error (`ProblemDetails` printed to `stderr`; no output file written) |
| `2` | CLI syntax, JSON config format, unknown property, missing required field, or out-of-bounds value |
| `130` | Graceful cancellation via `Ctrl+C` (`SIGINT`, or `SIGTERM` on non-Windows) with temporary output file cleanup |

## Example Input, Output, and Container Logging

```mermaid
flowchart LR
    Req["POST JSONL Stream"] -->|"200 OK"| Std["Sorted JSONL Lines (+ optional metrics line)"]
    Req -->|"400 / 401 / 413 / 422"| Err["RFC 9457 application/problem+json"]
    Service["WSAS.Service Boundary Events"] -->|"stdout (json or simple)"| DockerLogs["Docker json-file (10m x 3) -> 07_ / docker logs"]
```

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

### Metrics Response (`POST /api/weather/aggregate/metrics`, `200 OK`)

```json
{"stationName":"Bulawayo","min":8.9,"mean":8.9,"max":8.9}
{"stationName":"Hamburg","min":12.0,"mean":23.1,"max":34.2}
{"stationName":"St. John's","min":-2.5,"mean":2.5,"max":7.5}
{"metrics":{"correlationId":"0HN...","recordsProcessed":5,"uniqueStations":3,"payloadDeliveryMs":0.421,"payloadWallMs":0.390,"parseAndAccumulateMs":0.082,"avgRecordNs":16400.0,"responseGenerationMs":0.115,"totalSessionMs":0.505,"responseHandlingMs":0.132,"totalRequestMs":0.553}}
```

### Error Response Examples (`application/problem+json`)

#### Validation Error (`400 Bad Request`)

```json
{
  "title": "Invalid Temperature Value",
  "status": 400,
  "detail": "Temperature must be in [-99.9, 99.9] with one fractional digit.",
  "instance": "/api/weather/aggregate",
  "errorCode": "InvalidTemperature",
  "lineNumber": 42,
  "correlationId": "0HN..."
}
```

#### Authentication Failure (`401 Unauthorized`)

```json
{
  "title": "Unauthorized",
  "status": 401,
  "detail": "Missing API key header.",
  "instance": "/api/weather/aggregate",
  "correlationId": "0HN..."
}
```

### Container Logging Controls

- **12-Factor delivery (`stdout`):** All log levels emit chronologically to `stdout` (`Logging:Console:LogToStandardErrorThreshold = None`) at lifecycle/request boundaries only (never per measurement line and never logging API keys).
- **Docker log rotation:** `docker/docker-compose.yml` configures `json-file` rotation with `max-size: "10m"` and `max-file: "3"`.
- **Runtime overrides (no rebuild required):** Set `Logging__LogLevel__Default` (`WSAS_LOG_LEVEL`, default `Information`) and `Logging__Console__FormatterName` (`WSAS_LOG_FORMAT`, default `json`; `simple` in Development), or pass `.\04_Start-ServiceContainer.ps1 -LogLevel Debug -LogFormat simple`.
- **Inspect or export logs on Windows host:** Run `.\07_Collect-ServiceLogs.ps1` (or `.\07_Collect-ServiceLogs.ps1 -Follow`), `docker logs -f wsas-service`, `docker stats wsas-service`, or `New-Item -ItemType Directory -Path build\logs -Force | Out-Null; docker logs wsas-service > build\logs\wsas-service.log`.
