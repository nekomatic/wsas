using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using WSAS.Common.Primitives;
using WSAS.Core.Services.Experiments.Configuration;
using WSAS.Core.Services.Experiments.Parsing;
using WSAS.Core.Services.Experiments.Primitives;
using WSAS.Core.Services.Experiments.Storage;

namespace WSAS.Core.Services.Experiments.Pipeline;

/*
Method Dependency Tree for JsonlPipeline.ProcessAsync
=================================================================

JsonlPipeline.ProcessAsync(PipeReader, CancellationToken, completeReader, enableMetrics)
|-- PipeReader.TryRead / PipeReader.ReadAsync [only async boundary]
|-- JsonlProcessor.ProcessSequence(in ReadOnlySequence<byte>, isFinalBlock)
|   |-- JsonlProcessor.SkipBlankLines(ref SequenceReader<byte>)
|   \-- JsonlProcessor.ProcessRecord(ref SequenceReader<byte>, ...)
|       |-- 1. ParseHead
|       |      \-- JsonlRecordParser.ParseHead
|       |          \-- MatchLiteral ('{"stationName":"')
|       |-- 2. ParseStationName
|       |      \-- StationNameNormalizer.ParseAndNormalize
|       |          |-- ReadByte (NeedMoreData/EOF + MaxLineBytes guard)
|       |          |-- ReadNextRune
|       |          |   |-- ReadJsonEscapeRune
|       |          |   |   \-- ReadUnicodeEscapeRune
|       |          |   |       |-- ReadHex4 -> TryParseHexDigit
|       |          |   |       \-- ReadLowSurrogateRune -> ExpectByte, ReadHex4
|       |          |   |-- Direct ASCII Rune (< 0x80)
|       |          |   \-- ReadMultiByteUtf8Rune -> ReadByte, Rune.DecodeFromUtf8
|       |          \-- NormalizeRune (Camel Case, preserving apostrophes)
|       |-- 3. ParseMid
|       |      \-- JsonlRecordParser.ParseMid
|       |          \-- MatchLiteral (',"temperature":')
|       |-- 4. ParseTemperature
|       |      \-- TemperatureParser.ParseTenths
|       |          |-- ReadOptionalSign ('-')
|       |          |-- ReadIntegerPartAndDot -> ReadDigit, ReadByte, TryDigit
|       |          |-- ReadDigit (fractional digit)
|       |          \-- ValidateTerminator (1-byte peek for '}' or ',')
|       |-- 5. ParseTail
|       |      \-- JsonlRecordParser.ParseTail ('}' + '\n' | '\r\n' | EOF)
|       \-- 6. StationStore.RecordReading
|              \-- CollectionsMarshal.GetValueRefOrAddDefault (AlternateLookup<ReadOnlySpan<char>>) -> StationMeasurementState.Create / Apply
|-- PipeReader.AdvanceTo(consumed, examined)
|-- JsonlProcessor.BuildSummary (on readResult.IsCompleted)
|   \-- StationStore.BuildSortedSummaries
|       \-- StationMeasurementState.ToSummary -> RoundMeanTenths
\-- JsonlPipeline.CompleteQuietly (finally, when completeReader == true) -> PipeReader.Complete

Shared Leaf Types (zero internal dependencies):
- Configuration: PipelineConstants, PipelineOptions
- Primitives: PipelineErrorCode, PipelineError, PipelineResult, ParseStep<TVal>
- Storage: StationMeasurementState, StationSummary, PipelineSummary
*/
internal sealed class JsonlPipeline
{
    private readonly PipelineOptions _options;
    private readonly JsonlRecordParser _recordParser;
    private readonly StationNameNormalizer _stationNameNormalizer;
    private readonly TemperatureParser _temperatureParser;

    public JsonlPipeline(PipelineOptions? options = null)
        : this(
            options ?? PipelineOptions.Default,
            new JsonlRecordParser(),
            new StationNameNormalizer(),
            new TemperatureParser())
    {
    }

    public JsonlPipeline(
        PipelineOptions options,
        JsonlRecordParser recordParser,
        StationNameNormalizer stationNameNormalizer,
        TemperatureParser temperatureParser)
    {
        _options = options.Normalize();
        _recordParser = recordParser;
        _stationNameNormalizer = stationNameNormalizer;
        _temperatureParser = temperatureParser;
    }

    // Uses ValueTask to avoid allocating a Task when execution completes synchronously
    // (e.g., null reader, pre-canceled token, or fully buffered PipeReader via TryRead).
    public async ValueTask<Result<PipelineError, PipelineSummary>> ProcessAsync(
        PipeReader reader,
        CancellationToken cancellationToken = default,
        bool completeReader = true,
        bool enableMetrics = false,
        bool rethrowIoExceptions = false)
    {
        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (reader is null)
        {
            return PipelineResult.InternalInvariantViolation<PipelineSummary>("PipeReader cannot be null.");
        }

        var processor = new JsonlProcessor(
            _options,
            _recordParser,
            _stationNameNormalizer,
            _temperatureParser);

        long parseAndAccumulateTicks = 0;

        try
        {
            while (true)
            {
                if (cancellationToken.IsCancellationRequested)
                    return PipelineResult.Canceled<PipelineSummary>();

                if (!reader.TryRead(out ReadResult readResult))
                {
                    try
                    {
                        readResult = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return PipelineResult.Canceled<PipelineSummary>();
                    }
                    catch (IOException ex) when (!rethrowIoExceptions)
                    {
                        return cancellationToken.IsCancellationRequested
                            ? PipelineResult.Canceled<PipelineSummary>()
                            : PipelineResult.StreamReadFailed<PipelineSummary>($"Stream read failed: {ex.Message}");
                    }
                }

                ReadOnlySequence<byte> buffer = readResult.Buffer;

                if (readResult.IsCanceled)
                {
                    reader.AdvanceTo(buffer.Start, buffer.Start);
                    return PipelineResult.Canceled<PipelineSummary>();
                }

                long chunkStart = enableMetrics ? Stopwatch.GetTimestamp() : 0;

                // {"stationName":"Hamburg","temperature":12.0}\n{"stationName":"Ber
                //                                              ^                  ^
                //                                           consumed           examined (buffer.End)
                Result<PipelineError, Unit> chunkResult
                    = processor.ProcessSequence(in buffer, readResult.IsCompleted, out SequencePosition consumed, out SequencePosition examined);

                if (enableMetrics)
                {
                    parseAndAccumulateTicks += Stopwatch.GetTimestamp() - chunkStart;
                }

                reader.AdvanceTo(consumed, examined);

                if (chunkResult.TryGetError(out PipelineError error))
                {
                    return error.ToErr<PipelineSummary>();
                }

                if (readResult.IsCompleted)
                {
                    PipelineSummary summary = processor.BuildSummary(parseAndAccumulateTicks);
                    return PipelineResult.Ok(summary);
                }
            }
        }
        finally
        {
            if (completeReader)
            {
                CompleteQuietly(reader);
            }
        }
    }

    private static void CompleteQuietly(PipeReader reader)
    {
        try
        {
            reader.Complete();
        }
        catch (Exception)
        {
            // Suppress completion exceptions so ProcessAsync always returns Result<PipelineError, PipelineSummary>.
        }
    }
}
