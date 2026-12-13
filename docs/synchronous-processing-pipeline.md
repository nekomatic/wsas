# Synchronous Core Processing Pipeline

This document explains why `WSAS.Core` processes every incoming chunk synchronously inside `WeatherAggregatorSession`, how synchronous `ref struct` propagation enables zero-copy execution, and why high-level async-per-record or Reactive Extensions (Rx) APIs are deliberately avoided.

## Async I/O Boundary vs. Synchronous Hot Path

```mermaid
sequenceDiagram
    participant Kestrel as Kestrel / BodyReader
    participant Endpoint as WeatherAggregationEndpoints
    participant Session as WeatherAggregatorSession
    participant Core as JsonlFraming -> Parser -> Accumulator

    loop Until ReadResult.IsCompleted
        Endpoint->>Kestrel: await reader.ReadAsync(ct) [Async I/O]
        Kestrel-->>Endpoint: ReadOnlySequence buffer
        Endpoint->>Session: PushAsync(buffer, isCompleted, ct)
        Session->>Core: JsonlFraming.ProcessChunk (Synchronous)
        loop For each line in buffer
            Core->>Core: JsonlRecordParser.TryParseLine (ReadOnlySpan)
            Core->>Core: StationAccumulator.TryRecord (stackalloc + ref slot)
        end
        Session-->>Endpoint: ValueTask.FromResult(Ok(consumed)) [Zero await]
        Endpoint->>Kestrel: reader.AdvanceTo(consumed, end)
    end
    Endpoint->>Session: CompleteAsync(ct) -> BuildSortedResults (Synchronous)
    Endpoint->>Session: WriteResultsAsync(Response.BodyWriter, ct)
    Session->>Kestrel: JsonlResultWriter.WriteAsync -> await FlushAsync [Async I/O]
    Endpoint->>Kestrel: await Response.BodyWriter.CompleteAsync(ct) [Async I/O]
```

In `WSAS.Service`, asynchronous `await` occurs **only at true network I/O boundaries**: reading chunks from `HttpContext.Request.BodyReader` (`PipeReader.ReadAsync`), flushing sorted output batches to `HttpContext.Response.BodyWriter` (`PipeWriter.FlushAsync` / `CompleteAsync`), and serializing `/health` or `ProblemDetails` JSON responses (`JsonSerializer.SerializeAsync`).

Once `ReadAsync` delivers an in-memory `ReadOnlySequence<byte>`, `WeatherAggregatorSession.PushAsync` executes the entire framing, parsing, folding, hashing, and accumulation chain **synchronously** on the current thread and returns `ValueTask.FromResult(...)` with zero state-machine allocations or thread hops. `CompleteAsync` likewise finalizes and sorts results synchronously before returning `ValueTask.FromResult(...)`.

## How Synchronous Execution Enables Zero-Copy (`ref struct` Spans)

```mermaid
flowchart LR
    Seq["ReadOnlySequence<byte> (SequenceReader)"] -->|"Sync call"| Frame["JsonlFraming (FirstSpan / stackalloc / WsasCoreBufferPools.LineBuffers)"]
    Frame -->|"Sync ref struct param"| Parse["JsonlRecordParser (Utf8JsonReader + ValueSpan)"]
    Parse -->|"Sync out ReadOnlySpan"| Accum["StationAccumulator (stackalloc fold + SequenceEqual)"]
```

In C# and .NET, `ReadOnlySpan<byte>`, `Span<byte>`, `SequenceReader<byte>`, and `Utf8JsonReader` are **`ref struct`** stack-only types. Keeping the core pipeline synchronous is what makes zero-copy span passing physically possible across all four stages:

| Language / Runtime Constraint | Synchronous `WSAS.Core` Pipeline | Per-Record `async` / Channels / Rx |
|---|---|---|
| `ref struct` (`ReadOnlySpan<byte>`, `stackalloc`) | Passed directly down the call stack with zero heap copies | Cannot cross `await` or be used as `T` in `IObservable<T>`, `Channel<T>`, or `IAsyncEnumerable<T>` |
| Per-line buffer lifetime | Points straight into `PipeReader`, `stackalloc` (`<= 1,024` B), or a private `WsasCoreBufferPools.LineBuffers` array (`> 1,024` B) for the duration of the synchronous call | Must copy each line into `byte[]` or `string` (`10^9` allocations) to survive async suspension or push callbacks |
| `IJsonlLineConsumer` dispatch | Generic struct (`struct SessionLineConsumer`) passed by `ref` and devirtualized/inlined by JIT | Interface/delegate/observer virtual dispatch + closure captures per record |

## Why Avoid Reactive Extensions (Rx), Channels, and Per-Record Async

```mermaid
flowchart TD
    Req["Up to 1,000,000,000 lines per request"] --> Sync["Synchronous in-chunk loop + ValueTask.FromResult"]
    Req -.->|"Avoided"| Rx["Reactive Extensions (IObservable / IObserver)"]
    Req -.->|"Avoided"| Chan["System.Threading.Channels / TPL Dataflow"]
    Req -.->|"Avoided"| AsyncRow["Per-line async / IAsyncEnumerable pipeline"]
```

High-level reactive and async streaming frameworks solve multi-producer scheduling, time-windowing, and fan-out/fan-in event routing. Using them for a single-stream, CPU-bound aggregation hot path introduces severe costs with no benefit:

| Aspect | Chosen Synchronous Pipeline (`WeatherAggregatorSession`) | Reactive Extensions (`IObservable<T>`) / Channels / Per-Record `async` |
|---|---|---|
| Overhead at `10^9` records | Plain loop + struct method calls; zero per-row allocations | `OnNext` / channel write / `ValueTask` state machines multiplied `1,000,000,000` times |
| Backpressure | Natural: `IngestStreamAsync` processes the current buffer before calling `reader.ReadAsync()` again | Requires bounded `Channel` buffering, `ObserveOn`/`SubscribeOn` schedulers, or explicit queue sizing |
| Error propagation | Explicit `Result<AggregationError, T>` return value stops immediately at the exact `lineNumber` | Exception-based `OnError` callbacks or channel completion plumbing |
| Dependencies & Native AOT | Zero third-party libraries; trivial ahead-of-time compilation (`IsAotCompatible=true`) | Adds `System.Reactive` / Dataflow graph overhead and reflection/dynamic dispatch surfaces |
| Trade-off (Con) | Single-threaded CPU execution per HTTP request | Can fan out stages across threads (unneeded when network + 1 core already saturate single-request I/O or multiple requests run concurrently across Kestrel workers) |

Note on `IWeatherAggregator` method names: `PushAsync` and `CompleteAsync` expose `ValueTask` signatures at the `WSAS.Common` contract boundary so future implementations could perform asynchronous work (e.g., disk spill) without breaking `WSAS.Service`, while the current in-memory engine completes synchronously via `ValueTask.FromResult`.
