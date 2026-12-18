using System.Buffers;
using System.Runtime.CompilerServices;
using WSAS.Common.Primitives;
using WSAS.Core.Services.Experiments.Primitives;

namespace WSAS.Core.Services.Experiments.Parsing;

internal sealed class JsonlRecordParser
{
    private const byte LineFeed = (byte)'\n';
    private const byte CarriageReturn = (byte)'\r';
    private const byte CloseBrace = (byte)'}';

    private static ReadOnlySpan<byte> HeadPrefix => "{\"stationName\":\""u8;
    private static ReadOnlySpan<byte> MidDelimiter => ",\"temperature\":"u8;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ParseStep<Unit> ParseHead(
        ref SequenceReader<byte> reader,
        bool isFinalBlock,
        long lineNumber)
        => ParseHeadCore(ref reader, isFinalBlock, lineNumber);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ParseStep<Unit> ParseMid(
        ref SequenceReader<byte> reader,
        bool isFinalBlock,
        long lineNumber)
        => ParseMidCore(ref reader, isFinalBlock, lineNumber);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ParseStep<Unit> ParseTail(
        ref SequenceReader<byte> reader,
        bool isFinalBlock,
        long lineNumber,
        long recordStartConsumed,
        int maxLineBytes)
        => ParseTailCore(ref reader, isFinalBlock, lineNumber, recordStartConsumed, maxLineBytes);

    private static ParseStep<Unit> ParseHeadCore(
        ref SequenceReader<byte> reader,
        bool isFinalBlock,
        long lineNumber)
        => MatchLiteral(ref reader, HeadPrefix, isFinalBlock, lineNumber,
            "Line must start with compact JSON prefix '{\"stationName\":\"'.");

    private static ParseStep<Unit> ParseMidCore(
        ref SequenceReader<byte> reader,
        bool isFinalBlock,
        long lineNumber)
        => MatchLiteral(ref reader, MidDelimiter, isFinalBlock, lineNumber,
            "Expected compact separator ',\"temperature\":' immediately after 'stationName'.");

    private static ParseStep<Unit> ParseTailCore(
        ref SequenceReader<byte> reader,
        bool isFinalBlock,
        long lineNumber,
        long recordStartConsumed,
        int maxLineBytes)
    {
        if (!reader.TryRead(out byte close))
        {
            return isFinalBlock
                ? ParseStep<Unit>.Err(
                    PipelineErrorCode.MalformedJson,
                    "JSON object must end with '}' after 'temperature'.",
                    lineNumber)
                : ParseStep<Unit>.NeedMoreData();
        }

        if (close != CloseBrace)
        {
            return ParseStep<Unit>.Err(
                PipelineErrorCode.MalformedJson,
                "JSON object must end immediately with '}' after 'temperature'.",
                lineNumber);
        }

        if (reader.Consumed - recordStartConsumed > maxLineBytes)
        {
            return ParseStep<Unit>.Err(
                PipelineErrorCode.LineTooLong,
                $"Line exceeds maximum permitted length of {maxLineBytes} bytes.",
                lineNumber);
        }

        // After '}', expect '\n', '\r\n', or EOF (isFinalBlock).
        if (reader.End)
        {
            return isFinalBlock
                ? ParseStep<Unit>.Ok(Unit.Value)
                : ParseStep<Unit>.NeedMoreData();
        }

        reader.TryRead(out byte next);
        if (next == LineFeed)
        {
            return ParseStep<Unit>.Ok(Unit.Value);
        }

        if (next == CarriageReturn)
        {
            if (reader.End)
            {
                return isFinalBlock
                    ? ParseStep<Unit>.Ok(Unit.Value)
                    : ParseStep<Unit>.NeedMoreData();
            }

            reader.TryRead(out byte afterCr);
            if (afterCr == LineFeed)
            {
                return ParseStep<Unit>.Ok(Unit.Value);
            }

            return ParseStep<Unit>.Err(
                PipelineErrorCode.MalformedJson,
                "Carriage return after JSON object must be followed by '\\n'.",
                lineNumber);
        }

        return ParseStep<Unit>.Err(
            PipelineErrorCode.MalformedJson,
            "Unexpected trailing data after JSON object.",
            lineNumber);
    }

    private static ParseStep<Unit> MatchLiteral(
        ref SequenceReader<byte> reader,
        ReadOnlySpan<byte> expected,
        bool isFinalBlock,
        long lineNumber,
        string errorMessage)
    {
        if (reader.IsNext(expected, advancePast: true))
            return ParseStep<Unit>.Ok(Unit.Value);

        if (!isFinalBlock &&
            reader.Remaining < expected.Length &&
            reader.IsNext(expected.Slice(0, (int)reader.Remaining), advancePast: false))
        {
            return ParseStep<Unit>.NeedMoreData();
        }

        return ParseStep<Unit>.Err(PipelineErrorCode.MalformedJson, errorMessage, lineNumber);
    }
}
