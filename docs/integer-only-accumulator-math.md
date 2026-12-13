# Integer-Only Accumulator Math

This document explains how `StationStats`, `StationAccumulator`, `Measurements`, and `JsonlResultWriter` compute exact `min`, `mean`, and `max` temperatures across up to `1,000,000,000` records using pure integer fixed-point tenths arithmetic.

## Fixed-Point Accumulation Lifecycle

```mermaid
flowchart LR
    Raw["UTF-8 bytes: '-12.3'"] --> Parse["Measurements.TryParseTenths -> short -123"]
    Parse --> InPlace["In-place update on _slots[slotIndex].Stats"]
    InPlace -->|"Repeat row"| Sum["SumTenths += -123, Count += 1, Min/Max"]
    Sum -->|"EOF once per station"| Mean["TryComputeMeanTenths (integer division + 2*|rem| rounding)"]
    Mean --> Format["TryFormatTenths -> stackalloc byte[5] -> Utf8JsonWriter.WriteRawValue -> PipeWriter"]
```

Every valid input temperature lies in `[-99.9, 99.9]` with exactly one fractional digit. Multiplying by `10` maps the entire domain losslessly onto signed integers in `[-999, 999]` (tenths of a degree Celsius).

Because `StationStats` is stored inline as a value type inside `StationSlot` inside the pooled `_slots` array, repeat updates mutate `_slots[slotIndex].Stats` directly in memory (`Record(short tenths)`) with zero boxing, cloning, or heap allocation.

## Accumulator Layout and Overflow Bounds

```mermaid
flowchart TD
    MaxRows["Max measurements = 1,000,000,000 (10^9)"] --> MaxAbs["Max abs tenths = 999"]
    MaxAbs --> WorstSum["Worst-case abs SumTenths = 9.99 x 10^11"]
    WorstSum --> Int64["long (Int64) max = 9.22 x 10^18 (~9,232,600x headroom)"]
    WorstSum --> Int32["int (Int32) max = 2.15 x 10^9 (overflows at ~2.15M max-temp rows)"]
```

`StationStats` uses `[StructLayout(LayoutKind.Sequential)]` and packs four fields into `24` bytes (`8 + 8 + 2 + 2` + `4` bytes alignment padding), fitting cleanly inside a single 64-byte CPU cache line.

| Field | CLR Type | Valid / Safe Range | Role in `StationStats` |
|---|---|---|---|
| `SumTenths` | `long` (`Int64`) | `+/- 9.22 x 10^18` (max needed: `9.99 x 10^11`) | Exact running sum in tenths without overflow |
| `Count` | `long` (`Int64`) | `1 .. 10^9` (max `9.22 x 10^18`) | Number of measurements for the station |
| `MinTenths` | `short` (`Int16`) | `-999 .. 999` | Minimum observed temperature in tenths |
| `MaxTenths` | `short` (`Int16`) | `-999 .. 999` | Maximum observed temperature in tenths |

Initializing `StationStats.Create(firstTenths)` directly from the first measurement prevents the classic bug where initializing `Max = 0` breaks stations with exclusively negative temperatures. `StationStats.Merge(in StationStats other)` also makes cross-accumulator aggregation associative via simple integer additions and `min`/`max` comparisons.

## Exact EOF Mean Rounding and `.0` Output Formatting

```mermaid
flowchart TD
    Div["quotient = SumTenths / Count, remainder = SumTenths % Count"] --> RemZero{"remainder == 0?"}
    RemZero -->|"Yes"| Exact["meanTenths = (short)quotient"]
    RemZero -->|"No"| DoubleRem["absRemDoubled = 2 * |remainder|"]
    DoubleRem --> Mode{"RoundingMode"}
    Mode -->|"AwayFromZero"| AFZ{"absRemDoubled >= Count?"}
    Mode -->|"ToEven"| TE{"absRemDoubled > Count or (tie and quotient odd)?"}
    AFZ -->|"Yes"| Step["quotient += remainder > 0 ? 1 : -1"]
    TE -->|"Yes"| Step
    AFZ -->|"No"| Out["Measurements.TryFormatTenths -> Utf8JsonWriter.WriteRawValue"]
    TE -->|"No"| Out
    Exact --> Out
    Step --> Out
```

Mean division executes **once per unique station** at stream completion (`StationAccumulator.BuildSortedResults`), never inside the per-measurement hot loop. Unsigned `ulong` comparison (`absRemDoubled` vs. `Count`) prevents signed overflow when doubling `remainder`, and deterministic `AwayFromZero` or `ToEven` rounding is applied purely with integer arithmetic.

On output, `JsonlResultWriter` formats each `short` value via `Measurements.TryFormatTenths` into a 5-byte stack buffer (`stackalloc byte[5]`, sized for `"-99.9"`) and emits it with `Utf8JsonWriter.WriteRawValue(..., skipInputValidation: true)`. This zero-allocation path guarantees trailing `.0` precision (emitting `12.0` instead of `12`) and handles negative values between `-0.9` and `-0.1` cleanly without losing the `-` sign (`-5 / 10 == 0`).

## Why Integer-Only Math and Rejected Alternatives

```mermaid
flowchart LR
    Target["Requirements: exact 0.1 steps, 10^9 rows, fast hot loop, small RAM"] --> Chosen["Chosen: Fixed-point long SumTenths + long Count"]
    Target -.->|"Rejected"| Alt1["IEEE-754 double sum"]
    Target -.->|"Rejected"| Alt2["Welford online running mean"]
    Target -.->|"Rejected"| Alt3["128-bit decimal accumulator"]
    Target -.->|"Rejected"| Alt4["1,999-bucket frequency histogram"]
    Target -.->|"Rejected"| Alt5["32-bit int SumTenths"]
```

All rejected alternatives below were evaluated during design and intentionally excluded from `StationStats`:

| Approach | How It Works | Status | Reason Chosen or Rejected |
|---|---|---|---|
| **Fixed-point `long` tenths (`StationStats`)** | Integer `long` sum/count + `short` min/max in `24` B | **Chosen** | Exact base-10 arithmetic, single-cycle CPU integer `add`, 9.2M x overflow headroom, trivially mergeable; trade-off: coupled to 1-decimal `[-99.9, 99.9]` scale |
| **32-bit `int` sum** | Same tenths scaling stored in `Int32` | Rejected | Overflows `2,147,483,647` after ~2.15M consecutive `99.9` (`999`) measurements |
| **IEEE-754 `double` sum** | Accumulates `double` values directly | Rejected | `0.1` has no exact binary representation; `10^9` additions introduce cumulative floating-point drift and rounding ambiguity |
| **Welford's online mean** | Updates `mean += (x - mean) / n` on every measurement | Rejected | Executes `1,000,000,000` floating-point divisions, accumulates division rounding error, and complicates merging partial accumulators |
| **128-bit `decimal` sum** | Stores and adds .NET `decimal` per station | Rejected | Uses slower software-emulated 128-bit arithmetic on every row; `TenthsToDecimal` is used only at the final `TryReadResults` boundary |
| **1,999-bucket histogram** | Stores an array of `1,999` counters (`-999..999`) per station | Rejected | Consumes ~8-16 KB per station (~800 MB-1.6 GB at `100,000` stations) versus `24` B (`~2.4` MB), destroying CPU cache locality |
