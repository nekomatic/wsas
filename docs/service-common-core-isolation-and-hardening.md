# Service, Common, and Core Isolation and API Hardening

This document explains why the solution is split across `WSAS.Service`, `WSAS.Common`, and `WSAS.Core`, and how `WSAS.Core` enforces an explicit trust boundary ("the core does not trust its users") to harden its public APIs.

## Three-Assembly Separation and Dependency Boundaries

```mermaid
flowchart TD
    Client["WSAS.Client (Standalone HTTP Client, zero project deps)"] -.->|"HTTP POST /api/weather/aggregate"| Service["WSAS.Service (ASP.NET Core, Kestrel, Auth, ProblemDetails)"]
    Service -->|"ProjectReference"| Common["WSAS.Common (Contracts, Result, Errors, Models; zero deps)"]
    Service -->|"ProjectReference (WsasCoreFactory + IWsasCoreConfiguration)"| Core["WSAS.Core (Framing, Parser, HashTable, Accumulator)"]
    Core -->|"ProjectReference"| Common
    Tests["WSAS.Tests (via InternalsVisibleTo)"] -.->|"Tests internals"| Core
    Tests -.->|"Tests contracts"| Common
```

Separating `WSAS.Service`, `WSAS.Common`, and `WSAS.Core` prevents HTTP transport concerns from leaking into aggregation logic and prevents consumers from coupling to internal engine implementations:

| Assembly | Dependencies | Responsibility | What Is Kept Out |
|---|---|---|---|
| `WSAS.Common` | .NET 10 BCL only | Public contracts (`IWeatherAggregatorFactory`, `IWeatherAggregator`), `Result<TErr, TVal>`, `Unit`, `AggregationErrorCode`, `AggregationError`, `AggregationSummary`, `StationAggregateResult`, `AggregationMetrics` | ASP.NET Core, Kestrel, `System.Text.Json`, internal state types |
| `WSAS.Core` | `WSAS.Common`, `Microsoft.Extensions.Logging.Abstractions` | Isolated streaming engine (`WsasCoreFactory`, `IWsasCoreConfiguration`, `WeatherAggregatorSession`, `JsonlFraming`, `JsonlRecordParser`, `StationAccumulator`, `JsonlResultWriter`) | `HttpContext`, Kestrel limits, API-key middleware, `IConfiguration` binding |
| `WSAS.Service` | `WSAS.Common`, `WSAS.Core`, ASP.NET Core, `Microsoft.AspNetCore.OpenApi` | Host configuration (`WsasAuthenticationOptions`, `WsasCoreOptions`, `WsasStreamingOptions`), `X-Api-Key` auth middleware, Kestrel streaming limits, endpoints, RFC 9457 `ProblemDetails` mapping | Raw line framing, hash-table internals, fixed-point math |

This split lets `WSAS.Tests` exercise the full aggregation engine directly in-process without starting Kestrel, while allowing `WSAS.Service` to stay a thin HTTP adapter.

## Trust Boundary: Why Core Does Not Trust Its Callers

```mermaid
sequenceDiagram
    participant Host as Caller (WSAS.Service / WSAS.Tests / Unknown Host)
    participant Factory as WsasCoreFactory (Public Boundary)
    participant Snapshot as WsasCoreConfigurationSnapshot (Internal Immutable)
    participant Validator as WsasCoreConfigurationValidator
    participant Session as WeatherAggregatorSession (Internal State Machine)

    Host->>Factory: CreateAggregatorFactory(IWsasCoreConfiguration)
    Note over Factory,Snapshot: Trust Boundary: Read each DTO property ONCE
    Factory->>Snapshot: CloneFrom(configuration)
    Factory->>Validator: TryValidate(snapshot, out error)
    alt Invalid config
        Validator-->>Factory: false
        Factory-->>Host: throw ArgumentException
    else Valid config
        Factory-->>Host: IWeatherAggregatorFactory (WeatherAggregatorFactory)
        Host->>Session: factory.Create(...) -> PushAsync / CompleteAsync / WriteResultsAsync
        Note over Session: Enforces state machine, bounds, concurrency/dispose guards, private pools
    end
```

`WSAS.Core` treats every caller (`WSAS.Service`, `WSAS.Tests`, or any hypothetical external consumer) as **untrusted** across its public boundary. Callers can pass null arguments, mutable DTOs that change between validation and execution (TOCTOU), side-effecting property getters, faulty loggers, out-of-order or concurrent session calls, invalid buffer sizes, or adversarial input payloads.

## Concrete Hardening Mechanisms in `WSAS.Core`

```mermaid
flowchart LR
    Boundary["WSAS.Core Public Surface (2 types only)"] --> M1["Minimal Exports (internal by default)"]
    Boundary --> M2["Single-Read Defensive Config Cloning + Upper Bounds"]
    Boundary --> M3["Private ArrayPool Isolation + Leak-Safe Cleanup"]
    Boundary --> M4["Interlocked Concurrency / Deferred-Dispose + Logger Guards"]
    Boundary --> M5["Capacity Caps, Seeded Hash, and Result Returns"]
```

| Hardening Control | Implementation in `WSAS.Core` | Attack / Misuse Prevented |
|---|---|---|
| **Minimal public surface** | Only `WsasCoreFactory` and `IWsasCoreConfiguration` are `public` (asserted by `WsasCoreFactoryTests`); `IWsasCoreConfiguration.MinLineBytes` and all non-interface members of internal types are `internal` (`InternalsVisibleTo` granted only to `WSAS.Tests`) | Prevents callers from replacing, subclassing, or mutating internal pipeline services via DI or direct instantiation |
| **No host DI registration of internals** | `WsasCoreFactory` constructs `WsasCoreBufferPools`, `StationNameNormalizer`, `JsonlRecordParser`, `JsonlResultWriter`, `StationAccumulatorFactory`, and `WeatherAggregatorFactory` privately | Eliminates service-locator tampering and keeps internal abstractions out of `IServiceCollection` |
| **Private `ArrayPool<T>` isolation** | `WsasCoreBufferPools` creates dedicated `ArrayPool<T>.Create(...)` pools per factory; `StationAccumulator.Dispose()` clears `_keyArena` bytes and `_camelCaseNames` refs and uses `try/catch` cleanup on multi-rent constructor/growth | Prevents external callers using `ArrayPool<T>.Shared` from inspecting stale station names or causing use-after-return buffer corruption, and avoids partial-rent leaks |
| **Single-read defensive cloning (TOCTOU defense)** | `WsasCoreConfigurationSnapshot.CloneFrom` reads every `IWsasCoreConfiguration` property **exactly once** into an immutable internal object before `WsasCoreConfigurationValidator.TryValidate` runs | Blocks Time-of-Check to Time-of-Use races, post-startup configuration mutation, and inconsistent getter side effects |
| **Upper-bound configuration caps** | `WsasCoreConfigurationValidator` enforces both lower and upper bounds (`MaxUniqueStations` `1..10_000_000`, `MaxLineBytes` `128..1_048_576`, `FlushBatchSize` `1..1_000_000`, `MaxRecords` `1..1_000_000_000`) | Prevents untrusted callers from passing `int.MaxValue` limits that trigger giant buffer rents |
| **Non-blocking concurrency and deferred-dispose guard** | `WeatherAggregatorSession` uses an `Interlocked` `_opState` state machine (`OpIdle`, `OpActive`, `OpDisposePending`, `OpDisposed`) plus `SessionState` checks | Rejects overlapping calls with `InvalidState` and defers `Dispose()` cleanup until active operations exit, preventing `ArrayPool` double-return races |
| **Exception-safe `ILogger` boundary and `CorrelationId` sanitization** | `WeatherAggregatorFactory` clamps/sanitizes control chars in `correlationId` (`<= 128` chars) and wraps logger resolution; `WeatherAggregatorSession` wraps `WsasCoreLogMessages` calls in `try/catch` guards | Prevents throwing external loggers from leaking pooled arrays or breaking `Dispose()`, and blocks log-forging control sequences |
| **Defensive parameter and buffer checks** | `ArgumentNullException.ThrowIfNull` on configuration; null `PipeWriter` rejection in `WriteResultsAsync`; scratch/destination buffer length checks (`unescapeScratch`, `destination`, `TryFormatTenths`) | Prevents `NullReferenceException` and buffer overruns |
| **Resource-exhaustion and hash-flooding caps** | Runtime enforcement of `MaxLineBytes`, `MaxRecords`, `MaxUniqueStations`, and per-session random `_hashSeed` (`Random.Shared.NextInt64()`) | Guards host RAM and protects `StationHashTable` against crafted `O(N^2)` collision payloads |
| **Deterministic cleanup and `Result` returns** | `FaultAndDispose` and `CleanupResources` return pooled arrays immediately; hot-path errors return `Result<AggregationError, T>` instead of throwing | Prevents `ArrayPool` leaks and exception-induced DoS on malformed input |
| **AOT and trim isolation** | `IsAotCompatible`, `EnableAotAnalyzer`, and `EnableTrimAnalyzer` with zero reflection | Guarantees predictable trimming and Native AOT behavior regardless of host settings |

## Residual Runtime Boundaries and Trade-Offs

```mermaid
flowchart LR
    Boundary["Residual CLR / Contract Boundaries"] --> R1["Single-owner ReadOnlySequence contract on PushAsync"]
    Boundary --> R2["InternalsVisibleTo('WSAS.Tests') unsigned friend access"]
    Boundary --> R3["default(Result<TErr, TVal>) value-type zero-init"]
    Boundary --> R4["Full-trust JIT private reflection"]
```

| Residual Surface | Why It Exists | Handling |
|---|---|---|
| **Caller-owned `ReadOnlySequence<byte>` memory** | Copying every incoming chunk upfront would defeat zero-copy `ReadOnlySpan<byte>` streaming | Documented single-owner buffer contract: callers must not mutate chunk memory while `PushAsync` is executing |
| **Unsigned `<InternalsVisibleTo Include="WSAS.Tests" />`** | Required by `AGENTS.md` to unit-test `internal` algorithms/services without widening them to `public` | Acceptable within a closed solution; strong-name signing would be required if untrusted third-party assemblies ran in-process |
| **`default(Result<TErr, TVal>)`** | C# `struct` value types always allow `default(T)` without invoking constructors | Documented on `Result<,>` (`Ok`/`Err` constructors required; `WSAS.Core` never returns `default`) |
| **Full-trust JIT reflection** | Standard .NET JIT runtime allows `BindingFlags.NonPublic` field access in full-trust processes | Mitigated structurally in Native AOT / trimmed deployments where internal metadata is stripped |

Enforcing this trust boundary means internal components cannot be customized or mocked by external hosts through DI, and unit tests in `WSAS.Tests` rely on `InternalsVisibleTo`. In exchange, `WSAS.Core` maintains strong invariants regardless of how callers configure or drive `IWeatherAggregator`.
