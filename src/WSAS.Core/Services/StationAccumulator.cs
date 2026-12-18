using System.Buffers;
using System.Runtime.CompilerServices;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core.Algorithms;
using WSAS.Core.Configuration;
using WSAS.Core.Models;
using WSAS.Core.Services.Abstractions;

namespace WSAS.Core.Services;

internal sealed class StationAccumulator : IStationAccumulator
{
    private const int DefaultAverageKeyBytes = 24;

    private readonly IStationNameNormalizer _normalizer;
    private readonly WsasCoreConfigurationSnapshot _options;
    private readonly WsasCoreBufferPools _pools;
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

    internal StationAccumulator(
        IStationNameNormalizer normalizer,
        WsasCoreConfigurationSnapshot options,
        WsasCoreBufferPools? bufferPools = null)
    {
        _normalizer = normalizer;
        _options = options;
        _pools = bufferPools ?? WsasCoreBufferPools.Default;
        // Per-session random seed prevents hash-flooding collisions.
        _hashSeed = (ulong)Random.Shared.NextInt64();

        _slotCapacity = options.InitialCapacity;
        _bucketCount = StationHashTable.ComputeInitialBucketCount(options.InitialCapacity);
        // Power-of-2 bitmask turns 64-bit hashes into bucket indexes.
        _bucketMask = _bucketCount - 1;

        try
        {
            _buckets = _pools.Buckets.Rent(_bucketCount);
            Array.Clear(_buckets, 0, _bucketCount);

            _slots = _pools.Slots.Rent(_slotCapacity);
            _camelCaseNames = _pools.Names.Rent(_slotCapacity);

            int initialArenaSize = (int)Math.Min(
                int.MaxValue,
                Math.Max(256L, (long)_slotCapacity * DefaultAverageKeyBytes));
            _keyArena = _pools.KeyArenas.Rent(initialArenaSize);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public int Count => _disposed ? 0 : _count;

    internal bool IsDisposed => _disposed;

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

        if (!Measurements.IsValidTenths(temperatureTenths))
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.ParserInvalidTemperature,
                $"Temperature tenths value {temperatureTenths} is outside [{Measurements.MinValidTenths}, {Measurements.MaxValidTenths}].",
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
        int slotOrBucket = StationHashTable.FindSlotIndex(
            _buckets.AsSpan(0, _bucketCount),
            _slots.AsSpan(0, _count),
            _keyArena.AsSpan(0, _keyArenaLength),
            _bucketMask,
            hash,
            foldedKey);

        if (slotOrBucket >= 0)
        {
            _slots![slotOrBucket].Stats.Record(temperatureTenths);
            return Result<AggregationError, Unit>.Ok(Unit.Value);
        }

        return InsertNewStation(
            utf8StationName,
            foldedKey,
            hash,
            StationStats.Create(temperatureTenths),
            preNormalizedCamelCase: null,
            lineNumber);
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

            int slotOrBucket = StationHashTable.FindSlotIndex(
                _buckets.AsSpan(0, _bucketCount),
                _slots.AsSpan(0, _count),
                _keyArena.AsSpan(0, _keyArenaLength),
                _bucketMask,
                hash,
                foldedKey);

            if (slotOrBucket >= 0)
            {
                _slots![slotOrBucket].Stats.Merge(in otherSlot.Stats);
                continue;
            }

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
            _pools.Buckets.Return(_buckets, clearArray: false);
            _buckets = null;
        }

        if (_slots is not null)
        {
            _pools.Slots.Return(_slots, clearArray: false);
            _slots = null;
        }

        if (_keyArena is not null)
        {
            if (_keyArenaLength > 0)
            {
                Array.Clear(_keyArena, 0, _keyArenaLength);
            }

            _pools.KeyArenas.Return(_keyArena, clearArray: false);
            _keyArena = null;
        }

        if (_camelCaseNames is not null)
        {
            // Clear string references before returning the pooled array so GC can collect them.
            if (_count > 0)
            {
                Array.Clear(_camelCaseNames, 0, _count);
            }

            _pools.Names.Return(_camelCaseNames, clearArray: false);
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
        if (StationHashTable.ShouldGrowBuckets(_count + 1, _bucketCount))
        {
            GrowBuckets();
        }

        int keyOffset = AppendKeyToArena(foldedKey);
        int slotIndex = _count;

        _slots![slotIndex] = new StationSlot(hash, keyOffset, foldedKey.Length, initialStats);
        _camelCaseNames![slotIndex] = camelCaseName;
        _count++;

        int bucketIndex = StationHashTable.FindEmptyBucketIndex(
            _buckets.AsSpan(0, _bucketCount),
            _bucketMask,
            hash);
        _buckets![bucketIndex] = slotIndex + 1;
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

            byte[] newArena = _pools.KeyArenas.Rent(newSize);
            Buffer.BlockCopy(arena, 0, newArena, 0, _keyArenaLength);
            if (_keyArenaLength > 0)
            {
                Array.Clear(arena, 0, _keyArenaLength);
            }

            _pools.KeyArenas.Return(arena, clearArray: false);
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
        int newCapacity = (int)Math.Min(_options.MaxUniqueStations, _slotCapacity * 2L);
        if (newCapacity <= _slotCapacity)
        {
            newCapacity = _slotCapacity + 1;
        }

        StationSlot[] newSlots = _pools.Slots.Rent(newCapacity);
        string[] newNames;
        try
        {
            newNames = _pools.Names.Rent(newCapacity);
        }
        catch
        {
            _pools.Slots.Return(newSlots, clearArray: false);
            throw;
        }

        Array.Copy(_slots!, 0, newSlots, 0, _count);
        _pools.Slots.Return(_slots!, clearArray: false);
        _slots = newSlots;

        Array.Copy(_camelCaseNames!, 0, newNames, 0, _count);
        Array.Clear(_camelCaseNames!, 0, _count);
        _pools.Names.Return(_camelCaseNames!, clearArray: false);
        _camelCaseNames = newNames;

        _slotCapacity = newCapacity;
    }

    private void GrowBuckets()
    {
        int newBucketCount = _bucketCount * 2;
        int newMask = newBucketCount - 1;

        int[] newBuckets = _pools.Buckets.Rent(newBucketCount);
        StationHashTable.RehashBuckets(
            _slots.AsSpan(0, _count),
            _count,
            newBuckets.AsSpan(0, newBucketCount),
            newMask);

        _pools.Buckets.Return(_buckets!, clearArray: false);
        _buckets = newBuckets;
        _bucketCount = newBucketCount;
        _bucketMask = newMask;
    }
}
