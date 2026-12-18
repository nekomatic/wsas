using System.Buffers;
using WSAS.Common.Primitives;
using WSAS.Core.Services.Experiments.Configuration;
using WSAS.Core.Services.Experiments.Parsing;
using WSAS.Core.Services.Experiments.Primitives;
using WSAS.Core.Services.Experiments.Storage;

namespace WSAS.Core.Services.Experiments.Pipeline;

internal sealed class JsonlProcessor
{
    private const byte LF = (byte)'\n';
    private const byte CR = (byte)'\r';
    private const byte Space = (byte)' ';
    private const byte HorizontalTab = (byte)'\t';

    private readonly PipelineOptions _options;
    private readonly JsonlRecordParser _recordParser;
    private readonly StationNameNormalizer _stationNameNormalizer;
    private readonly TemperatureParser _temperatureParser;
    private readonly StationStore _store;

    private long _lineNumber;
    private long _linesProcessed;

    public JsonlProcessor(PipelineOptions? options = null)
        : this(
            options ?? PipelineOptions.Default,
            new JsonlRecordParser(),
            new StationNameNormalizer(),
            new TemperatureParser())
    {
    }

    public JsonlProcessor(
        PipelineOptions options,
        JsonlRecordParser recordParser,
        StationNameNormalizer stationNameNormalizer,
        TemperatureParser temperatureParser,
        StationStore? store = null)
    {
        _options = options.Normalize();
        _recordParser = recordParser;
        _stationNameNormalizer = stationNameNormalizer;
        _temperatureParser = temperatureParser;
        _store = store ?? new StationStore(_options.MaxUniqueStations, _options.InitialStationCapacity);
    }

    public Result<PipelineError, Unit> ProcessSequence(
        in ReadOnlySequence<byte> buffer,
        bool isFinalBlock,
        out SequencePosition consumed,
        out SequencePosition examined)
    {
        var seqReader = new SequenceReader<byte>(buffer);
        Span<char> normalizedCharsScratch = stackalloc char[PipelineConstants.MaxStationNameChars];

        while (!seqReader.End)
        {
            ParseStep<Unit> blankStep = SkipBlankLines(ref seqReader, isFinalBlock);
            switch (blankStep.Status)
            {
                case ParseStepStatus.Ok:
                    break;

                case ParseStepStatus.NeedMoreData:
                    consumed = seqReader.Position;
                    examined = buffer.End;
                    return PipelineResult.Ok();

                case ParseStepStatus.Error:
                default:
                    consumed = seqReader.Position;
                    examined = seqReader.Position;
                    return blankStep.Error.ToErr<Unit>();
            }

            if (seqReader.End)
            {
                break;
            }

            SequencePosition recordStart = seqReader.Position;
            long recordStartConsumed = seqReader.Consumed;

            ParseStep<Unit> recordStep = ProcessRecord(ref seqReader, isFinalBlock, recordStartConsumed, normalizedCharsScratch);
            switch (recordStep.Status)
            {
                case ParseStepStatus.Ok:
                    break;

                case ParseStepStatus.NeedMoreData:
                    // Incomplete record at the end of the chunk: rewind consumed to recordStart and wait for more bytes.
                    consumed = recordStart;
                    examined = buffer.End;
                    return PipelineResult.Ok();

                case ParseStepStatus.Error:
                default:
                    consumed = seqReader.Position;
                    examined = seqReader.Position;
                    return recordStep.Error.ToErr<Unit>();
            }
        }

        consumed = seqReader.Position;
        examined = buffer.End;
        return PipelineResult.Ok();
    }

    public PipelineSummary BuildSummary(long parseAndAccumulateTicks = 0)
        => new(_linesProcessed, _store.BuildSortedSummaries(_options.RoundingMode), parseAndAccumulateTicks);

    private ParseStep<Unit> SkipBlankLines(ref SequenceReader<byte> reader, bool isFinalBlock)
    {
        while (!reader.End)
        {
            // RFC 8259 defines only SP (0x20) and HTAB (0x09) as horizontal JSON whitespace;
            // LF/CR are handled below for line numbering, and all other whitespace fails as MalformedJson.
            long wsCount = reader.AdvancePastAny(Space, HorizontalTab);
            if (wsCount > _options.MaxLineBytes)
            {
                return ParseStep<Unit>.Err(
                    PipelineErrorCode.LineTooLong,
                    $"Line exceeds maximum permitted length of {_options.MaxLineBytes} bytes.",
                    _lineNumber + 1);
            }

            if (!reader.TryPeek(out byte next))
            {
                if (isFinalBlock)
                {
                    if (!_options.SkipWhitespaceOnlyLines && wsCount > 0)
                    {
                        reader.Rewind(wsCount);
                    }

                    return ParseStep<Unit>.Ok(Unit.Value);
                }

                // Trailing horizontal whitespace without EOL may precede non-blank data in the next chunk.
                reader.Rewind(wsCount);
                return ParseStep<Unit>.NeedMoreData();
            }

            switch (next)
            {
                case LF:
                    if (!_options.SkipWhitespaceOnlyLines && wsCount > 0)
                    {
                        reader.Rewind(wsCount);
                        return ParseStep<Unit>.Ok(Unit.Value);
                    }

                    reader.Advance(1);
                    _lineNumber++;
                    continue;

                case CR:
                    reader.Advance(1);
                    if (!reader.TryPeek(out byte afterCr))
                    {
                        if (isFinalBlock)
                        {
                            if (!_options.SkipWhitespaceOnlyLines && wsCount > 0)
                            {
                                reader.Rewind(wsCount + 1);
                                return ParseStep<Unit>.Ok(Unit.Value);
                            }

                            _lineNumber++;
                            return ParseStep<Unit>.Ok(Unit.Value);
                        }

                        reader.Rewind(wsCount + 1);
                        return ParseStep<Unit>.NeedMoreData();
                    }

                    if (afterCr == LF)
                    {
                        if (!_options.SkipWhitespaceOnlyLines && wsCount > 0)
                        {
                            reader.Rewind(wsCount + 1);
                            return ParseStep<Unit>.Ok(Unit.Value);
                        }

                        reader.Advance(1);
                        _lineNumber++;
                        continue;
                    }

                    // Standalone '\r' followed by non-'\n' is not a blank line; rewind so ParseHead rejects it.
                    reader.Rewind(wsCount + 1);
                    return ParseStep<Unit>.Ok(Unit.Value);

                default:
                    // Non-blank token: rewind leading horizontal whitespace so ParseHead sees the full line.
                    if (wsCount > 0)
                    {
                        reader.Rewind(wsCount);
                    }

                    return ParseStep<Unit>.Ok(Unit.Value);
            }
        }

        return ParseStep<Unit>.Ok(Unit.Value);
    }

    private readonly record struct RecordParseContext(
        bool IsFinalBlock,
        long LineNumber,
        long RecordStartConsumed,
        int MaxLineBytes);

    private ParseStep<Unit> ProcessRecord(
        ref SequenceReader<byte> reader,
        bool isFinalBlock,
        long recordStartConsumed,
        scoped Span<char> normalizedCharsScratch)
    {
        var context = new RecordParseContext(
            isFinalBlock,
            _lineNumber + 1,
            recordStartConsumed,
            _options.MaxLineBytes);

        if (_linesProcessed >= _options.MaxRecords)
        {
            return ParseStep<Unit>.Err(
                PipelineErrorCode.RecordLimitExceeded,
                $"Record count exceeds configured limit of {_options.MaxRecords}.",
                context.LineNumber);
        }

        // 1. Head: match and consume '{"stationName":"'; expects Ok (reader positioned at station value start) or propagates NeedMoreData/MalformedJson.
        if (!ParseHead(ref reader, in context).TryUnwrap(out _, out ParseStep<Unit> failure))
            return failure;

        // 2. Station name: decode JSON escapes/UTF-8 up to closing '"' and normalize to Camel Case into normalizedCharsScratch;
        //    expects stationCharLength (1..100 UTF-8 bytes) or propagates NeedMoreData/InvalidStationName/LineTooLong.
        if (!ParseStationName(ref reader, in context, normalizedCharsScratch).TryUnwrap(out int stationCharLength, out failure))
            return failure;

        // 3. Mid: match and consume ',"temperature":'; expects Ok (reader positioned at temperature value start) or propagates NeedMoreData/MalformedJson.
        if (!ParseMid(ref reader, in context).TryUnwrap(out _, out failure))
            return failure;

        // 4. Temperature: parse fixed-point [-99.9, 99.9] with 1 fractional digit;
        //    expects signed temperatureTenths (-999..999) or propagates NeedMoreData/InvalidTemperature.
        if (!ParseTemperature(ref reader, in context).TryUnwrap(out short temperatureTenths, out failure))
            return failure;

        // 5. Tail: match '}' followed by '\n', '\r\n', or EOF (enforcing MaxLineBytes);
        //    expects Ok (reader advanced to next record) or propagates NeedMoreData/MalformedJson/LineTooLong.
        if (!ParseTail(ref reader, in context).TryUnwrap(out _, out failure))
            return failure;

        // 6. Store: locate (or create) the station slot case-insensitively and apply temperatureTenths in place.
        if (!_store.RecordReading(
                normalizedCharsScratch.Slice(0, stationCharLength),
                temperatureTenths,
                context.LineNumber).TryUnwrap(out _, out PipelineError storeError))
        {
            return ParseStep<Unit>.Err(storeError);
        }

        _lineNumber = context.LineNumber;
        _linesProcessed++;
        return ParseStep<Unit>.Ok(Unit.Value);
    }

    private ParseStep<Unit> ParseHead(ref SequenceReader<byte> reader, in RecordParseContext context)
        => _recordParser.ParseHead(ref reader, context.IsFinalBlock, context.LineNumber);

    private ParseStep<int> ParseStationName(
        ref SequenceReader<byte> reader,
        in RecordParseContext context,
        scoped Span<char> normalizedCharsScratch)
        => _stationNameNormalizer.ParseAndNormalize(
            ref reader,
            context.IsFinalBlock,
            normalizedCharsScratch,
            context.LineNumber,
            context.RecordStartConsumed,
            context.MaxLineBytes);

    private ParseStep<Unit> ParseMid(ref SequenceReader<byte> reader, in RecordParseContext context)
        => _recordParser.ParseMid(ref reader, context.IsFinalBlock, context.LineNumber);

    private ParseStep<short> ParseTemperature(ref SequenceReader<byte> reader, in RecordParseContext context)
        => _temperatureParser.ParseTenths(ref reader, context.IsFinalBlock, context.LineNumber);

    private ParseStep<Unit> ParseTail(ref SequenceReader<byte> reader, in RecordParseContext context)
        => _recordParser.ParseTail(
            ref reader,
            context.IsFinalBlock,
            context.LineNumber,
            context.RecordStartConsumed,
            context.MaxLineBytes);
}
