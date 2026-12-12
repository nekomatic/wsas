using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipelines;
using System.Security.Cryptography;
using WSAS.Common.Abstractions;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Common.Primitives;
using WSAS.Core.Configuration;
using WSAS.Core.StressTests.Cli;
using WSAS.Core.StressTests.Data;

namespace WSAS.Core.StressTests.Execution;

internal sealed class SessionStressRunner
{
    private readonly Lock _outputLock = new();

    public async Task<int> RunAsync(StressRunOptions options, CancellationToken cancellationToken)
    {
        bool loaded = string.IsNullOrWhiteSpace(options.StationsFile)
            ? StationFileLoader.TryLoadBakedInPreEncodedPrefixes(out byte[][] allStationPrefixes, out string? loadError)
            : StationFileLoader.TryLoadPreEncodedPrefixes(options.StationsFile, out allStationPrefixes, out loadError);

        if (!loaded)
        {
            await Console.Error.WriteLineAsync(loadError).ConfigureAwait(false);
            return 1;
        }

        string sourceLabel = string.IsNullOrWhiteSpace(options.StationsFile)
            ? "embedded stations.txt"
            : $"'{options.StationsFile}'";

        if (options.RawStations > allStationPrefixes.Length)
        {
            await Console.Error.WriteLineAsync(
                $"Requested --raw-stations ({options.RawStations}) exceeds available non-empty entries ({allStationPrefixes.Length}) in {sourceLabel}.")
                .ConfigureAwait(false);
            return 1;
        }

        var coreConfiguration = new StressCoreConfiguration(
            MaxUniqueStations: Math.Max(IWsasCoreConfiguration.DefaultMaxUniqueStations, options.RawStations));
        IWeatherAggregatorFactory aggregatorFactory = WsasCoreFactory.CreateAggregatorFactory(coreConfiguration);

        int failed = 0;
        ParallelOptions parallelOptions = new()
        {
            MaxDegreeOfParallelism = options.Concurrency,
            CancellationToken = cancellationToken,
        };

        try
        {
            await Parallel.ForEachAsync(
                Enumerable.Range(1, options.Sessions),
                parallelOptions,
                async (sessionIndex, ct) =>
                {
                    bool ok = await RunSingleSessionAsync(
                        aggregatorFactory,
                        allStationPrefixes,
                        options,
                        sessionIndex,
                        ct).ConfigureAwait(false);

                    if (!ok)
                    {
                        Interlocked.Exchange(ref failed, 1);
                    }
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return 130;
        }

        return failed == 0 ? 0 : 1;
    }

    private sealed record StressCoreConfiguration(
        int MaxUniqueStations,
        int InitialCapacity = IWsasCoreConfiguration.DefaultInitialCapacity,
        int MaxLineBytes = IWsasCoreConfiguration.DefaultMaxLineBytes,
        MidpointRounding RoundingMode = IWsasCoreConfiguration.DefaultRoundingMode,
        int FlushBatchSize = IWsasCoreConfiguration.DefaultFlushBatchSize) : IWsasCoreConfiguration;

    private async Task<bool> RunSingleSessionAsync(
        IWeatherAggregatorFactory aggregatorFactory,
        byte[][] allStationPrefixes,
        StressRunOptions options,
        int sessionIndex,
        CancellationToken cancellationToken)
    {
        // ReSharper disable once ConvertTypeCheckPatternToNullCheck
        int sessionSeed = options.Seed is int seed
            ? HashCode.Combine(seed, sessionIndex)
            : RandomNumberGenerator.GetInt32(int.MinValue, int.MaxValue);

        Random random = new(sessionSeed);
        byte[][] sampledPrefixes = StationFileLoader.SampleWithoutReplacement(
            allStationPrefixes,
            options.RawStations,
            random);

        JsonlMeasurementChunkGenerator generator = new(sampledPrefixes, random);
        byte[] chunkBuffer = ArrayPool<byte>.Shared.Rent(options.ChunkBytes);

        try
        {
            long remainingItems = options.Items;
            long totalItemBytes = 0;
            int tailLength = 0;

            long startTimestamp = Stopwatch.GetTimestamp();

            await using IWeatherAggregator session = aggregatorFactory.Create($"stress-{sessionIndex}");

            while (remainingItems > 0 || tailLength > 0)
            {
                int written = 0;
                if (remainingItems > 0)
                {
                    written = generator.FillChunk(
                        chunkBuffer.AsSpan(tailLength, options.ChunkBytes - tailLength),
                        ref remainingItems,
                        out long chunkItemBytes);
                    totalItemBytes += chunkItemBytes;
                }

                int totalBuffered = tailLength + written;
                if (totalBuffered == 0)
                {
                    WriteError(
                        $"Session '{session.CorrelationId}' failed: chunk buffer ({options.ChunkBytes} bytes) is too small to hold the next generated JSONL item.");
                    return false;
                }

                bool isCompleted = remainingItems == 0;
                ReadOnlySequence<byte> chunk = new(chunkBuffer, 0, totalBuffered);

                Result<AggregationError, SequencePosition> pushResult = await session
                    .PushAsync(chunk, isCompleted, cancellationToken)
                    .ConfigureAwait(false);

                if (!pushResult.TryGetValue(out SequencePosition consumedPosition))
                {
                    pushResult.TryGetError(out AggregationError pushError);
                    WriteError(
                        $"Session '{session.CorrelationId}' PushAsync failed ({pushError.Code} at line {pushError.LineNumber}): {pushError.Message}");
                    return false;
                }

                int consumedBytes = (int)chunk.GetOffset(consumedPosition);
                int remainingTail = totalBuffered - consumedBytes;
                if (remainingTail > 0 && consumedBytes > 0)
                {
                    Buffer.BlockCopy(chunkBuffer, consumedBytes, chunkBuffer, 0, remainingTail);
                }

                tailLength = remainingTail;

                if (isCompleted && tailLength > 0)
                {
                    WriteError(
                        $"Session '{session.CorrelationId}' ended with {tailLength} unconsumed trailing bytes.");
                    return false;
                }
            }

            Result<AggregationError, AggregationSummary> completeResult = await session
                .CompleteAsync(cancellationToken)
                .ConfigureAwait(false);

            if (!completeResult.TryGetValue(out AggregationSummary aggregationSummary))
            {
                completeResult.TryGetError(out AggregationError completeError);
                WriteError(
                    $"Session '{session.CorrelationId}' CompleteAsync failed ({completeError.Code}): {completeError.Message}");
                return false;
            }

            if (aggregationSummary.LinesProcessed != options.Items)
            {
                WriteError(
                    $"Session '{session.CorrelationId}' processed {aggregationSummary.LinesProcessed} items, expected {options.Items}.");
                return false;
            }

            using MemoryStream? capturedResults = options.PrintResults ? new MemoryStream() : null;
            Stream destinationStream = capturedResults ?? Stream.Null;
            PipeWriter resultWriter = PipeWriter.Create(destinationStream, new StreamPipeWriterOptions(leaveOpen: true));

            Result<AggregationError, Unit> writeResult = await session
                .WriteResultsAsync(resultWriter, cancellationToken)
                .ConfigureAwait(false);

            await resultWriter.CompleteAsync().ConfigureAwait(false);

            if (writeResult.TryGetError(out AggregationError writeError))
            {
                WriteError(
                    $"Session '{session.CorrelationId}' WriteResultsAsync failed ({writeError.Code}): {writeError.Message}");
                return false;
            }

            TimeSpan elapsed = Stopwatch.GetElapsedTime(startTimestamp);
            long avgItemBytes = (long)Math.Round(
                (double)totalItemBytes / options.Items,
                MidpointRounding.AwayFromZero);
            double avgTimePerItemNs = elapsed.TotalNanoseconds / options.Items;

            SessionSummary summary = new(
                session.CorrelationId,
                aggregationSummary.LinesProcessed,
                avgItemBytes,
                elapsed,
                avgTimePerItemNs);

            string? jsonlResults = capturedResults is not null && capturedResults.Length > 0
                ? System.Text.Encoding.UTF8.GetString(
                    capturedResults.GetBuffer(),
                    0,
                    checked((int)capturedResults.Length))
                : null;

            WriteSessionOutput(summary, jsonlResults);
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunkBuffer, clearArray: false);
        }
    }

    private void WriteSessionOutput(SessionSummary summary, string? jsonlResults)
    {
        string line = string.Create(
            CultureInfo.InvariantCulture,
            $"session={summary.SessionId} | items={summary.Items} | avg_item_bytes={summary.AverageItemBytes} | total_time={summary.TotalTime:c} | avg_time_per_item={summary.AverageTimePerItemNanoseconds:F2} ns");

        lock (_outputLock)
        {
            Console.Out.WriteLine(line);
            if (jsonlResults is not null)
            {
                Console.Out.Write(jsonlResults);
            }
        }
    }

    private void WriteError(string message)
    {
        lock (_outputLock)
        {
            Console.Error.WriteLine(message);
        }
    }
}
