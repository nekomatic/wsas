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
| `WSAS.Common` | .NET 10 BCL only | Public contracts (`IWeatherAggregatorFactory`, `IWeatherAggregator`), `Result<TErr, TVal>`, `Unit`, `AggregationError`, `AggregationSummary`, `StationAggregateResult`, `AggregationMetrics` | ASP.NET Core, Kestrel, `System.Text.Json`, internal state types |
| `WSAS.Core` | `WSAS.Common`, `Microsoft.Extensions.Logging.Abstractions` | Isolated streaming engine (`WsasCoreFactory`, `IWsasCoreConfiguration`, `WeatherAggregatorSession`, `JsonlFraming`, `JsonlRecordParser`, `StationAccumulator`, `JsonlResultWriter`) | `HttpContext`, Kestrel limits, API-key middleware, `IConfiguration` binding |
| `WSAS.Service` | `WSAS.Common`, `WSAS.Core`, ASP.NET Core | Host configuration (`WsasCoreOptions`, `WsasStreamingOptions`), `X-Api-Key` auth middleware, Kestrel streaming limits, endpoints, RFC 9457 `ProblemDetails` mapping | Raw line framing, hash-table internals, fixed-point math |

This split lets `WSAS.Tests` and `WSAS.Core.StressTests` exercise the full aggregation engine directly in-process without starting Kestrel, while allowing `WSAS.Service` to stay a thin HTTP adapter.

## Trust Boundary: Why Core Does Not Trust Its Callers

```mermaid
sequenceDiagram
    participant Host as Caller (WSAS.Service / StressTests / Unknown Host)
    participant Factory as WsasCoreFactory (Public Boundary)
    participant Snapshot as WsasCoreConfigurationSnapshot (Internal Immutable)
    participant Validator as WsasCoreConfigurationValidator
    participant Session as WeatherAggregatorSession (Internal State Machine)

    Host->>Factory: CreateAggregatorFactory(IWsasCoreConfiguration)
    Note over Factory,Snapshot: Trust Boundary: Read each DTO property ONCE
    Factory->>Snapshot: CloneFrom(configuration)
    Snapshot->>Validator: TryValidate(snapshot)
    alt Invalid config
        Validator-->>Host: false / ArgumentException
    else Valid config
        Factory->>Session: Construct internal private pipeline (outside host DI)
        Host->>Session: PushAsync / CompleteAsync / WriteResultsAsync
        Note over Session: Enforces state machine, bounds, null guards, ArrayPool cleanup
    end
```

`WSAS.Core` treats every caller (`WSAS.Service`, `WSAS.Core.StressTests`, or any hypothetical external consumer) as **untrusted** across its public boundary. Callers can pass null arguments, mutable DTOs that change between validation and execution (TOCTOU), side-effecting property getters, out-of-order session calls, invalid buffer sizes, or adversarial input payloads.

## Concrete Hardening Mechanisms in `WSAS.Core`

```mermaid
flowchart LR
    Boundary["WSAS.Core Public Surface (2 types only)"] --> M1["Minimal Exports (internal by default)"]
    Boundary --> M2["Single-Read Defensive Config Cloning"]
    Boundary --> M3["Session State Machine and Null/Buffer Guards"]
    Boundary --> M4["Capacity Caps and Seeded Hash-Flooding Defense"]
    Boundary --> M5["Non-Throwing Hot Path via Result and Deterministic Dispose"]
```

| Hardening Control | Implementation in `WSAS.Core` | Attack / Misuse Prevented |
|---|---|---|
| **Minimal public surface** | Only `WsasCoreFactory` and `IWsasCoreConfiguration` are `public` (asserted by `WsasCoreFactoryTests`); all services/algorithms are `internal` (`InternalsVisibleTo` granted only to `WSAS.Tests`) | Prevents callers from replacing, subclassing, or mutating internal pipeline services via DI or direct instantiation |
| **No host DI registration of internals** | `WsasCoreFactory` constructs `StationNameNormalizer`, `JsonlRecordParser`, `JsonlResultWriter`, `StationAccumulatorFactory`, and `WeatherAggregatorFactory` privately | Eliminates service-locator tampering and keeps internal abstractions out of `IServiceCollection` |
| **Single-read defensive cloning (TOCTOU defense)** | `WsasCoreConfigurationSnapshot.CloneFrom` reads every `IWsasCoreConfiguration` property **exactly once** into an immutable internal object before `WsasCoreConfigurationValidator.TryValidate` runs | Blocks Time-of-Check to Time-of-Use races, post-startup configuration mutation, and inconsistent getter side effects |
| **Explicit lifecycle state machine** | `WeatherAggregatorSession` tracks `AcceptingInput -> Completed / Faulted / Disposed`; rejects `PushAsync` after `CompleteAsync` or `isCompleted: true`, rejects `WriteResultsAsync`/`TryReadResults` before `CompleteAsync`, and rejects unconsumed partial tails | Prevents silent state corruption from out-of-order API calls |
| **Defensive parameter and fallback checks** | `ArgumentNullException.ThrowIfNull` on configuration; fallback `wsas-{n}` `correlationId` when caller passes null/whitespace; null `PipeWriter` rejection in `WriteResultsAsync`; scratch/destination buffer length checks (`unescapeScratch`, `foldedBuffer`, `TryFormatTenths`) | Prevents `NullReferenceException`, buffer overruns, and blank log correlation IDs |
| **Resource-exhaustion and hash-flooding caps** | Enforces `MaxLineBytes`, `MaxRecords`, `MaxUniqueStations`, and per-session random `_hashSeed` (`Random.Shared.NextInt64()`) | Guards host RAM and protects `StationHashTable` against crafted `O(N^2)` collision payloads |
| **Deterministic cleanup and `Result` returns** | `FaultAndDispose` and `Dispose()` return pooled `ArrayPool<T>` arrays immediately (clearing `_camelCaseNames` refs); hot-path errors return `Result<AggregationError, T>` instead of throwing | Prevents `ArrayPool` leaks and exception-induced DoS on malformed input |
| **AOT and trim isolation** | `IsAotCompatible`, `EnableAotAnalyzer`, `EnableTrimAnalyzer`, and zero reflection | Guarantees predictable trimming and Native AOT behavior regardless of host settings |

### Trade-Offs of Strict Isolation

Enforcing this trust boundary means internal components cannot be customized or mocked by external hosts through DI, and unit tests in `WSAS.Tests` rely on `<InternalsVisibleTo Include="WSAS.Tests" />` inside `WSAS.Core.csproj` rather than widening internal types to `public`. In exchange, `WSAS.Core` maintains strong invariants regardless of how callers configure or drive `IWeatherAggregator`.
