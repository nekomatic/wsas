using System.Buffers;
using WSAS.Common.Primitives;

namespace WSAS.Core.Services.Experiments;

internal sealed class ExperimentalJsonlProcessor
{
    private readonly PipelineOptions _options;

    private readonly ExperimentalStationStore _store;

    // +1 byte allows holding an optional trailing '\r' before stripping it.
    private readonly byte[] _multiSegmentScratch;

    private long _lineNumber;
    private long _linesProcessed;

    public ExperimentalJsonlProcessor(PipelineOptions options = default)
    {
        _options = options.Normalize();
        _store = new ExperimentalStationStore(_options.MaxUniqueStations);
        _multiSegmentScratch = new byte[_options.MaxLineBytes + PipelineConstants.CarriageReturnOverheadBytes];
    }

    public Result<PipelineError, Unit> ProcessSequence(
        in ReadOnlySequence<byte> buffer,
        bool isFinalBlock,
        out SequencePosition consumed,
        out SequencePosition examined)
    {
        var seqReader = new SequenceReader<byte>(buffer);
        Span<char> normalizedCharsScratch = stackalloc char[PipelineConstants.MaxStationNameChars];

        // scanning the data twice per each line, not ideal, but we do not have a stateful parser that could support resume semantics
        while (seqReader.TryReadTo(out ReadOnlySequence<byte> rawLine, (byte)'\n'))
        {
            _lineNumber++;

            if (!ProcessFramedLine(in rawLine, normalizedCharsScratch).TryUnwrap(out _, out PipelineError lineError))
            {
                consumed = seqReader.Position;
                examined = seqReader.Position;
                return lineError.ToErr<Unit>();
            }
        }

        // Fail fast if an incomplete line without '\n' already exceeds MaxLineBytes (+1 for optional '\r'):
        // ...prev line\n{"stationName":"VeryLongUnfinishedPayload...  (no '\n', Remaining > MaxLineBytes + 1)
        //               ^                                           ^
        //    seqReader.Position (consumed)                 buffer.End (examined)
        if (!isFinalBlock && seqReader.Remaining > _options.MaxLineBytes + PipelineConstants.CarriageReturnOverheadBytes)
        {
            consumed = seqReader.Position;
            examined = buffer.End;
            return PipelineResult.LineTooLong<Unit>(
                $"Line exceeds maximum permitted length of {_options.MaxLineBytes} bytes.",
                _lineNumber + 1);
        }

        // Handle the final record at EOF when there is no trailing '\n':
        // ...prev line\n{"stationName":"Hamburg","temperature":12.0}<EOF>
        //               ^                                           ^
        //       seqReader.Position                             buffer.End
        //               |-------------- trailingLine ---------------|
        if (isFinalBlock && seqReader.Remaining > 0)
        {
            ReadOnlySequence<byte> trailingLine = buffer.Slice(seqReader.Position);
            _lineNumber++;

            consumed = buffer.End;
            examined = buffer.End;

            if (!ProcessFramedLine(in trailingLine, normalizedCharsScratch).TryUnwrap(out _, out PipelineError trailingError))
            {
                return trailingError.ToErr<Unit>();
            }

            return PipelineResult.Ok();
        }

        consumed = seqReader.Position;
        examined = buffer.End;
        return PipelineResult.Ok();
    }

    public PipelineSummary BuildSummary()
        => new(_linesProcessed, _store.BuildSortedSummaries());

    private Result<PipelineError, Unit> ProcessFramedLine(
        in ReadOnlySequence<byte> rawLine,
        Span<char> normalizedCharsScratch)
    {
        ReadOnlySpan<byte> lineSpan;

        if (rawLine.IsSingleSegment)
        {
            lineSpan = rawLine.FirstSpan;
            if (!lineSpan.IsEmpty && lineSpan[lineSpan.Length - 1] == (byte)'\r')
            {
                lineSpan = lineSpan.Slice(0, lineSpan.Length - 1);
            }
        }
        else
        {
            long totalLength = rawLine.Length;
            if (totalLength > _multiSegmentScratch.Length)
            {
                return PipelineResult.LineTooLong<Unit>(
                    $"Line exceeds maximum permitted length of {_options.MaxLineBytes} bytes.",
                    _lineNumber);
            }

            rawLine.CopyTo(_multiSegmentScratch);
            int spanLength = (int)totalLength;
            if (spanLength > 0 && _multiSegmentScratch[spanLength - 1] == (byte)'\r')
            {
                spanLength--;
            }

            lineSpan = _multiSegmentScratch.AsSpan(0, spanLength);
        }

        if (IsBlankLine(lineSpan))
        {
            return PipelineResult.Ok();
        }

        if (lineSpan.Length > _options.MaxLineBytes)
        {
            return PipelineResult.LineTooLong<Unit>(
                $"Line exceeds maximum permitted length of {_options.MaxLineBytes} bytes.",
                _lineNumber);
        }

        if (_linesProcessed >= _options.MaxRecords)
        {
            return PipelineResult.RecordLimitExceeded<Unit>(
                $"Record count exceeds configured limit of {_options.MaxRecords}.",
                _lineNumber);
        }

        // Stage 1: Parse JSON structure into raw byte slices.
        if (!ExperimentalJsonlRecordParser.Parse(lineSpan, _lineNumber)
                .TryUnwrap(out RawRecordSlices raw, out PipelineError error))
        {
            return error.ToErr<Unit>();
        }

        // Stage 2: Decode and normalize station name into stack char buffer.
        if (!ExperimentalStationNameNormalizer.DecodeAndNormalize(
                raw.StationNameRaw.Slice(lineSpan),
                raw.StationNameIsEscaped,
                normalizedCharsScratch,
                _lineNumber).TryUnwrap(out int normalizedCharLength, out error))
        {
            return error.ToErr<Unit>();
        }

        // Stage 3: Decode fixed-point temperature tenths.
        if (!ExperimentalTemperatureParser.ParseTenths(raw.TemperatureRaw.Slice(lineSpan), _lineNumber)
                .TryUnwrap(out short temperatureTenths, out error))
        {
            return error.ToErr<Unit>();
        }

        // Stage 4: Locate station slot and apply reading in place.
        if (!_store.RecordReading(
                normalizedCharsScratch.Slice(0, normalizedCharLength),
                temperatureTenths,
                _lineNumber).TryUnwrap(out _, out error))
        {
            return error.ToErr<Unit>();
        }

        _linesProcessed++;
        return PipelineResult.Ok();
    }

    private static bool IsBlankLine(ReadOnlySpan<byte> line)
    {
        for (int i = 0; i < line.Length; i++)
        {
            byte b = line[i];
            if (b != (byte)' ' && b != (byte)'\t' && b != (byte)'\r')
            {
                return false;
            }
        }

        return true;
    }
}
