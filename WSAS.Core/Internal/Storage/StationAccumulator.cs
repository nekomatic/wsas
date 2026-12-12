using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core.Internal.Math;
using WSAS.Core.Internal.Models;
using WSAS.Core.Internal.Normalization;
using WSAS.Core.Options;

namespace WSAS.Core.Internal.Storage;

internal sealed class StationAccumulator : IStationAccumulator
{
    private const int DefaultAverageKeyBytes = 24;

    private readonly IStationNameNormalizer _normalizer;
    private readonly WsasCoreOptions _options;
    private readonly ulong _hashSeed;

    private int[]? _buckets;
    private StationSlot[]? _slots;
    private byte[]? _keyArena;
    private string[]? _camelCaseNames;

    private int _bucketCount;
    private int _bucketMask;
    private int _slotCapacity;
    private int _count;
    private int _keyArenaLength;
    private bool _disposed;

    internal StationAccumulator(IStationNameNormalizer normalizer, WsasCoreOptions options)
    {
        _normalizer = normalizer;
        _options = options;
        // Per-session random seed prevents hash-flooding collisions.
        _hashSeed = (ulong)Random.Shared.NextInt64();

        _slotCapacity = options.InitialCapacity;
        _bucketCount = ComputeInitialBucketCount(options.InitialCapacity);
        // Power-of-2 bitmask turns 64-bit hashes into bucket indexes.
        _bucketMask = _bucketCount - 1;

        _buckets = ArrayPool<int>.Shared.Rent(_bucketCount);
        Array.Clear(_buckets, 0, _bucketCount);

        _slots = ArrayPool<StationSlot>.Shared.Rent(_slotCapacity);
        _camelCaseNames = ArrayPool<string>.Shared.Rent(_slotCapacity);

        int initialArenaSize = (int)System.Math.Min(
            int.MaxValue,
            System.Math.Max(256L, (long)_slotCapacity * DefaultAverageKeyBytes));
        _keyArena = ArrayPool<byte>.Shared.Rent(initialArenaSize);
    }

    public int Count => _disposed ? 0 : _count;

    public bool IsDisposed => _disposed;

    public Result<AggregationError, Unit> TryRecord(
        ReadOnlySpan<byte> utf8StationName,
        short temperatureTenths,
        long lineNumber = 0)
    {
        if (_disposed)
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.InvalidState,
                "Cannot record measurements into a disposed accumulator.",
                lineNumber));
        }

        if (!TemperatureMath.IsValidTenths(temperatureTenths))
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.InvalidTemperature,
                $"Temperature tenths value {temperatureTenths} is outside [{TemperatureMath.MinValidTenths}, {TemperatureMath.MaxValidTenths}].",
                lineNumber));
        }

        // Fold to lowercase UTF-8 on the stack for zero-allocation lookup.
        Span<byte> foldedBuffer = stackalloc byte[StationNameNormalizer.MaxFoldedByteBufferSize];
        Result<AggregationError, int> foldResult = _normalizer.TryFoldToUtf8(utf8StationName, foldedBuffer, lineNumber);
        if (!foldResult.TryGetValue(out int foldedLen))
        {
            return foldResult.TryGetError(out AggregationError foldErr)
                ? Result<AggregationError, Unit>.Err(foldErr)
                : Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.UnexpectedFailure,
                    "Unexpected folding failure.",
                    lineNumber));
        }

        ReadOnlySpan<byte> foldedKey = foldedBuffer[..foldedLen];
        ulong hash = _normalizer.ComputeHash(foldedKey, _hashSeed);
        int[] buckets = _buckets!;
        StationSlot[] slots = _slots!;
        byte[] keyArena = _keyArena!;

        // Open-addressing probe loop using 1-based slot indexes (0 = empty bucket).
        int bucketIndex = (int)hash & _bucketMask;
        while (true)
        {
            int slotIndexPlusOne = buckets[bucketIndex];
            if (slotIndexPlusOne == 0)
            {
                return InsertNewStation(
                    utf8StationName,
                    foldedKey,
                    hash,
                    StationStats.Create(temperatureTenths),
                    preNormalizedCamelCase: null,
                    lineNumber);
            }

            // Collision detection: verify full hash, key length, and exact folded bytes.
            ref StationSlot slot = ref slots[slotIndexPlusOne - 1];
            if (slot.Hash == hash &&
                slot.KeyLength == foldedLen &&
                keyArena.AsSpan(slot.KeyOffset, slot.KeyLength).SequenceEqual(foldedKey))
            {
                slot.Stats.Record(temperatureTenths);
                return Result<AggregationError, Unit>.Ok(Unit.Value);
            }

            // Hash collision or key mismatch: probe next bucket with wrap-around.
            bucketIndex = (bucketIndex + 1) & _bucketMask;
        }
    }

    public Result<AggregationError, Unit> TryMergeFrom(IStationAccumulator other)
    {
        if (_disposed)
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.InvalidState,
                "Cannot merge into a disposed accumulator."));
        }

        if (other is not StationAccumulator source || source._disposed)
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.InvalidState,
                "Source accumulator is incompatible or disposed."));
        }

        if (ReferenceEquals(this, source))
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.InvalidState,
                "Cannot merge an accumulator into itself."));
        }

        StationSlot[] otherSlots = source._slots!;
        byte[] otherArena = source._keyArena!;
        string[] otherNames = source._camelCaseNames!;
        int otherCount = source._count;

        for (int i = 0; i < otherCount; i++)
        {
            ref readonly StationSlot otherSlot = ref otherSlots[i];
            ReadOnlySpan<byte> foldedKey = otherArena.AsSpan(otherSlot.KeyOffset, otherSlot.KeyLength);
            ulong hash = _normalizer.ComputeHash(foldedKey, _hashSeed);

            int[] buckets = _buckets!;
            StationSlot[] slots = _slots!;
            byte[] keyArena = _keyArena!;

            int bucketIndex = (int)hash & _bucketMask;
            bool merged = false;
            while (true)
            {
                int slotIndexPlusOne = buckets[bucketIndex];
                if (slotIndexPlusOne == 0)
                {
                    break;
                }

                // Collision detection: verify full hash, key length, and exact folded bytes.
                ref StationSlot slot = ref slots[slotIndexPlusOne - 1];
                if (slot.Hash == hash &&
                    slot.KeyLength == foldedKey.Length &&
                    keyArena.AsSpan(slot.KeyOffset, slot.KeyLength).SequenceEqual(foldedKey))
                {
                    slot.Stats.Merge(in otherSlot.Stats);
                    merged = true;
                    break;
                }

                // Hash collision or key mismatch: probe next bucket with wrap-around.
                bucketIndex = (bucketIndex + 1) & _bucketMask;
            }

            if (!merged)
            {
                Result<AggregationError, Unit> insertResult = InsertNewStation(
                    ReadOnlySpan<byte>.Empty,
                    foldedKey,
                    hash,
                    otherSlot.Stats,
                    otherNames[i],
                    lineNumber: 0);
                if (insertResult.TryGetError(out AggregationError err))
                {
                    return Result<AggregationError, Unit>.Err(err);
                }
            }
        }

        return Result<AggregationError, Unit>.Ok(Unit.Value);
    }

    public Result<AggregationError, StationAggregateEntry[]> BuildSortedResults()
    {
        if (_disposed)
        {
            return Result<AggregationError, StationAggregateEntry[]>.Err(new AggregationError(
                AggregationErrorCode.InvalidState,
                "Cannot build results from a disposed accumulator."));
        }

        if (_count == 0)
        {
            return Result<AggregationError, StationAggregateEntry[]>.Ok([]);
        }

        var results = new StationAggregateEntry[_count];
        StationSlot[] slots = _slots!;
        string[] names = _camelCaseNames!;
        MidpointRounding roundingMode = _options.RoundingMode;

        for (int i = 0; i < _count; i++)
        {
            ref readonly StationStats stats = ref slots[i].Stats;
            if (!stats.TryComputeMeanTenths(roundingMode, out short meanTenths))
            {
                return Result<AggregationError, StationAggregateEntry[]>.Err(new AggregationError(
                    AggregationErrorCode.InvalidState,
                    $"Failed to compute mean for station '{names[i]}'."));
            }

            results[i] = new StationAggregateEntry(
                names[i],
                stats.MinTenths,
                meanTenths,
                stats.MaxTenths);
        }

        Array.Sort(results, static (a, b) => StringComparer.Ordinal.Compare(a.StationName, b.StationName));
        return Result<AggregationError, StationAggregateEntry[]>.Ok(results);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_buckets is not null)
        {
            ArrayPool<int>.Shared.Return(_buckets, clearArray: false);
            _buckets = null;
        }

        if (_slots is not null)
        {
            ArrayPool<StationSlot>.Shared.Return(_slots, clearArray: false);
            _slots = null;
        }

        if (_keyArena is not null)
        {
            ArrayPool<byte>.Shared.Return(_keyArena, clearArray: false);
            _keyArena = null;
        }

        if (_camelCaseNames is not null)
        {
            // Clear string references before returning the pooled array so GC can collect them.
            if (_count > 0)
            {
                Array.Clear(_camelCaseNames, 0, _count);
            }

            ArrayPool<string>.Shared.Return(_camelCaseNames, clearArray: false);
            _camelCaseNames = null;
        }

        _count = 0;
        _keyArenaLength = 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private Result<AggregationError, Unit> InsertNewStation(
        ReadOnlySpan<byte> rawUtf8Name,
        ReadOnlySpan<byte> foldedKey,
        ulong hash,
        StationStats initialStats,
        string? preNormalizedCamelCase,
        long lineNumber)
    {
        if (_count >= _options.MaxUniqueStations)
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.StationCapacityExceeded,
                $"Exceeded maximum configured unique station limit ({_options.MaxUniqueStations}).",
                lineNumber));
        }

        string camelCaseName;
        if (preNormalizedCamelCase is not null)
        {
            camelCaseName = preNormalizedCamelCase;
        }
        else
        {
            Result<AggregationError, string> camelResult = _normalizer.TryToCamelCase(rawUtf8Name, lineNumber);
            if (!camelResult.TryGetValue(out string? normalized))
            {
                return camelResult.TryGetError(out AggregationError normErr)
                    ? Result<AggregationError, Unit>.Err(normErr)
                    : Result<AggregationError, Unit>.Err(new AggregationError(
                        AggregationErrorCode.UnexpectedFailure,
                        "Unexpected normalization failure.",
                        lineNumber));
            }

            camelCaseName = normalized;
        }

        if (_count >= _slotCapacity)
        {
            GrowSlots();
        }

        // Keep load factor <= 50% so probing always finds an empty bucket fast.
        if ((long)(_count + 1) * 2L > _bucketCount)
        {
            GrowBuckets();
        }

        int keyOffset = AppendKeyToArena(foldedKey);
        int slotIndex = _count;

        _slots![slotIndex] = new StationSlot(hash, keyOffset, foldedKey.Length, initialStats);
        _camelCaseNames![slotIndex] = camelCaseName;
        _count++;

        // Linear probing: place the new slot in the first empty bucket.
        int[] buckets = _buckets!;
        int bucketIndex = (int)hash & _bucketMask;
        while (buckets[bucketIndex] != 0)
        {
            bucketIndex = (bucketIndex + 1) & _bucketMask;
        }

        buckets[bucketIndex] = slotIndex + 1;
        return Result<AggregationError, Unit>.Ok(Unit.Value);
    }

    private int AppendKeyToArena(ReadOnlySpan<byte> foldedKey)
    {
        byte[] arena = _keyArena!;
        int required = _keyArenaLength + foldedKey.Length;
        if (required > arena.Length)
        {
            int newSize = arena.Length;
            while (newSize < required)
            {
                newSize = newSize <= int.MaxValue / 2 ? newSize * 2 : required;
            }

            byte[] newArena = ArrayPool<byte>.Shared.Rent(newSize);
            Buffer.BlockCopy(arena, 0, newArena, 0, _keyArenaLength);
            ArrayPool<byte>.Shared.Return(arena, clearArray: false);
            _keyArena = newArena;
            arena = newArena;
        }

        int offset = _keyArenaLength;
        foldedKey.CopyTo(arena.AsSpan(offset));
        _keyArenaLength += foldedKey.Length;
        return offset;
    }

    private void GrowSlots()
    {
        int newCapacity = (int)System.Math.Min(_options.MaxUniqueStations, (long)_slotCapacity * 2L);
        if (newCapacity <= _slotCapacity)
        {
            newCapacity = _slotCapacity + 1;
        }

        StationSlot[] newSlots = ArrayPool<StationSlot>.Shared.Rent(newCapacity);
        Array.Copy(_slots!, 0, newSlots, 0, _count);
        ArrayPool<StationSlot>.Shared.Return(_slots!, clearArray: false);
        _slots = newSlots;

        string[] newNames = ArrayPool<string>.Shared.Rent(newCapacity);
        Array.Copy(_camelCaseNames!, 0, newNames, 0, _count);
        Array.Clear(_camelCaseNames!, 0, _count);
        ArrayPool<string>.Shared.Return(_camelCaseNames!, clearArray: false);
        _camelCaseNames = newNames;

        _slotCapacity = newCapacity;
    }

    private void GrowBuckets()
    {
        int newBucketCount = _bucketCount * 2;
        int newMask = newBucketCount - 1;

        int[] newBuckets = ArrayPool<int>.Shared.Rent(newBucketCount);
        Array.Clear(newBuckets, 0, newBucketCount);

        // Rehash existing slots into the larger bucket array using their cached 64-bit hashes.
        StationSlot[] slots = _slots!;
        for (int i = 0; i < _count; i++)
        {
            int bucketIndex = (int)slots[i].Hash & newMask;
            while (newBuckets[bucketIndex] != 0)
            {
                bucketIndex = (bucketIndex + 1) & newMask;
            }

            newBuckets[bucketIndex] = i + 1;
        }

        ArrayPool<int>.Shared.Return(_buckets!, clearArray: false);
        _buckets = newBuckets;
        _bucketCount = newBucketCount;
        _bucketMask = newMask;
    }

    private static int ComputeInitialBucketCount(int initialCapacity)
    {
        // Round 2x initial capacity up to a power of 2 for <= 50% starting load.
        ulong minBuckets = (ulong)System.Math.Max(2, initialCapacity) * 2UL;
        ulong rounded = BitOperations.RoundUpToPowerOf2(minBuckets);
        return (int)System.Math.Min(rounded, 1UL << 30);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StationSlot
    {
        public readonly ulong Hash;
        public readonly int KeyOffset;
        public readonly int KeyLength;
        public StationStats Stats;

        public StationSlot(ulong hash, int keyOffset, int keyLength, StationStats stats)
        {
            Hash = hash;
            KeyOffset = keyOffset;
            KeyLength = keyLength;
            Stats = stats;
        }
    }
}
