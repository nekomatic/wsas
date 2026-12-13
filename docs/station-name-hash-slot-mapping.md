# Station Name Hash-Slot Mapping

This document describes how `StationName`, `StationNameNormalizer`, `StationHashTable`, `StationSlot`, and `StationAccumulator` fold raw UTF-8 station names case-insensitively and map them to a unique, dense position in the session's stations store without per-lookup heap allocations or high-level .NET dictionary APIs.

## Lookup and Slot Resolution Mechanism

```mermaid
flowchart TD
    In["utf8StationName (ReadOnlySpan)"] --> Fold["TryFoldToUtf8 into stackalloc byte[256]"]
    Fold -->|"ASCII fast path"| Hash["ComputeHash: FNV-1a (per-session seed) + Murmur3 finalizer"]
    Fold -->|"byte >= 0x80"| Unicode["FoldUnicodeUtf8: Rune.ToLowerInvariant + 1-to-1 space"]
    Unicode --> Hash
    Hash --> Mask["startBucket = (int)hash & _bucketMask"]
    Mask --> Probe{"_buckets[bucketIndex] == 0?"}
    Probe -->|"Yes (Miss)"| Insert["InsertNewStation: grow/rehash if >50% load, append _keyArena, write _slots[_count] & _camelCaseNames[_count]"]
    Insert --> StoreIdx["Re-probe empty bucket (FindEmptyBucketIndex) -> _buckets[bucketIndex] = slotIndex + 1"]
    Probe -->|"No (slotIndex = val - 1)"| Verify{"slot.Hash == hash && slot.KeyLength == len && keyArena.SequenceEqual(foldedKey)?"}
    Verify -->|"Yes (Hit)"| Update["_slots[slotIndex].Stats.Record(tenths) (zero-copy)"]
    Verify -->|"No (Collision)"| Next["bucketIndex = (bucketIndex + 1) & _bucketMask"]
    Next --> Probe
```

Guaranteeing fast calculation of a unique slot position in the session store relies on four deterministic steps:

1. **Stack-only canonical folding (`StationName.TryFoldToUtf8`):** Raw UTF-8 bytes are folded onto `stackalloc byte[256]`. Pure ASCII names take a single-pass loop (`A..Z` lowered via `b | 0x20`, ASCII `\t..\r` mapped 1-to-1 to `' '` `0x20`); multi-byte UTF-8 names fall back to `Rune.DecodeFromUtf8` + `Rune.ToLowerInvariant` + `Rune.IsWhiteSpace`.
2. **Seeded 64-bit hashing with avalanche (`StationName.ComputeHash`):** `StationAccumulator` generates a per-session random 64-bit `_hashSeed` (`Random.Shared.NextInt64()`), hashes the folded UTF-8 span with FNV-1a (`14695981039346656037UL ^ seed`), and runs a Murmur3 64-bit finalizer so short or similar station names distribute uniformly and resist hash-flooding attacks.
3. **Power-of-2 bitmask indexing (`StationHashTable.FindSlotIndex`):** Bucket count is always a power of 2 (`BitOperations.RoundUpToPowerOf2((ulong)Math.Max(2, initialCapacity) * 2UL)`, capped at `MaxBucketCount = 1 << 30`), turning the 64-bit hash into a bucket index with a single bitwise AND (`(int)hash & _bucketMask`) instead of integer division (`%`).
4. **1-based sentinel and ordered uniqueness check:** `_buckets` stores `slotIndex + 1` (`0` means empty, avoiding explicit `-1` initialization via `Array.Clear`). On a non-empty bucket, uniqueness is verified in cheapest-first order: 64-bit `slot.Hash == hash`, then `slot.KeyLength == foldedKey.Length`, and finally zero-copy `keyArena.Slice(slot.KeyOffset, slot.KeyLength).SequenceEqual(foldedKey)`. Linear probing wraps around `(bucketIndex + 1) & _bucketMask` and is guaranteed fast because `ShouldGrowBuckets` maintains `<= 50%` load factor.

## Pooled Array Layout and Zero-Copy Boundaries

```mermaid
flowchart LR
    B["_buckets (int[], 1-based)"] -->|"slotIndex = val - 1"| S["_slots (StationSlot[], dense 0.._count-1)"]
    S -->|"KeyOffset, KeyLength"| K["_keyArena (byte[], packed folded UTF-8)"]
    S -->|"same slotIndex"| C["_camelCaseNames (string[], materialized once on insert)"]
```

Instead of scattering per-station heap objects across memory, `StationAccumulator` rents four coordinated buffers from private per-factory `WsasCoreBufferPools` (`ArrayPool<T>.Create(...)`) and tracks active entries densely from `0` to `_count - 1`.

| Structure | Element Type | Steady-State Hit Cost | First-Insert Cost | Purpose |
|---|---|---|---|---|
| `_buckets` | `int` (`slotIndex + 1`) | 1-2 array reads (`<= 50%` load) | Writes `slotIndex + 1` | Open-addressing index table |
| `_slots` | `StationSlot` (`Hash`, `KeyOffset`, `KeyLength`, `Stats`) | Direct `ref` read + in-place `Stats.Record` | Appends 1 dense entry at `_count` | Cache-friendly lookup metadata + stats |
| `_keyArena` | `byte` (folded UTF-8) | Zero-copy `SequenceEqual` slice | Single byte copy at `_keyArenaLength` | Eliminates per-key heap `string` objects |
| `_camelCaseNames` | `string` (output name) | Not touched on hits | Single `TryToCamelCase` allocation (`stackalloc char[128]`) | Preserves Camel Case name once per station |

On repeat measurements (the overwhelming majority of up to `1,000,000,000` rows), zero bytes are copied or allocated on the managed heap: folding uses `stackalloc`, hashing reads the stack span, probing checks `_buckets` and `_slots`, and `SequenceEqual` reads `_keyArena` in place. On `Dispose()` (and when growing `_keyArena`), `_keyArena` bytes are cleared (`Array.Clear`) so stale station names never leak across sessions, `_camelCaseNames` references are cleared (`Array.Clear`) so GC can reclaim strings, and all four arrays return to the private `WsasCoreBufferPools` pools.

## Why Not High-Level .NET Framework APIs

```mermaid
flowchart TD
    Input["Raw UTF-8 Span from Parser"] --> Choice{"Collection Strategy"}
    Choice -->|"Dictionary / ConcurrentDictionary / AlternateLookup"| Transcode["UTF-8 -> UTF-16 char transcode every row + StringComparer mismatch"]
    Choice -->|"Custom Open-Addressing UTF-8 Store"| Direct["Direct UTF-8 stack fold + 64-bit hash + ArrayPool dense slots"]
```

High-level framework collections (`Dictionary<string, StationStats>`, `ConcurrentDictionary<string, StationStats>`, and .NET's `GetAlternateLookup<ReadOnlySpan<char>>()`) are built around UTF-16 `string`/`char` keys and general-purpose heap management rather than streaming UTF-8 byte spans:

| Criterion | Custom `StationAccumulator` + `StationHashTable` | `Dictionary<string, T>` / `AlternateLookup<ReadOnlySpan<char>>` | `ConcurrentDictionary<string, T>` |
|---|---|---|---|
| Encoding conversion on hot path | None; operates directly on UTF-8 `ReadOnlySpan<byte>` | Requires UTF-8 to UTF-16 `char` transcoding on every single row (`10^9` times) | Same UTF-16 requirement plus `string` allocation on lookup |
| Whitespace normalization semantics | 1-to-1 Unicode whitespace `Rune` -> `' '` (`0x20`) built into folding | `StringComparer.OrdinalIgnoreCase` treats `'\t'` and `'\u00A0'` as unequal to `' '` | Same `StringComparer` mismatch |
| Memory footprint and GC scanning | Packed UTF-8 `_keyArena` (`byte[]`) + unmanaged `StationSlot[]` via `ArrayPool<T>` | Stores UTF-16 `string` keys (`2x` ASCII bytes) with GC reference tracking per entry | Node-per-entry heap allocations + striped locks |
| Thread synchronization cost | Zero locking (single-writer per session) | Zero locking | Unnecessary lock/CAS overhead per row |
| Trade-off (Con) | Custom hash/rehash logic (~100 lines in `StationHashTable`) to maintain and test | Standard library type with zero custom hash code | Built-in concurrency |
