using System.Buffers;
using WSAS.Common.Errors;

namespace WSAS.Core.Internal.Parsing;

internal interface IJsonlLineConsumer
{
    bool TryConsumeLine(
        ReadOnlySpan<byte> lineSpan,
        Span<byte> unescapeScratch,
        long physicalLineNumber,
        out AggregationError error);
}

internal static class JsonlFramingAlgorithms
{
    public const int StackCopyThreshold = 1_024;

    public static ReadOnlySpan<byte> TrimTrailingCr(ReadOnlySpan<byte> lineSpan)
        => !lineSpan.IsEmpty && lineSpan[^1] == (byte)'\r'
            ? lineSpan[..^1]
            : lineSpan;

    public static bool ShouldSkipEmptyLine(ReadOnlySpan<byte> lineSpan)
        => lineSpan.IsEmpty;

    public static bool ProcessChunk<TConsumer>(
        ReadOnlySequence<byte> utf8Chunk,
        bool isCompleted,
        int maxLineBytes,
        Span<byte> unescapeScratch,
        ref long physicalLineNumber,
        ref long recordsProcessed,
        ref bool hasUnconsumedTail,
        out SequencePosition consumed,
        ref TConsumer consumer,
        out AggregationError error)
        where TConsumer : IJsonlLineConsumer
    {
        error = default;
        consumed = utf8Chunk.Start;

        var reader = new SequenceReader<byte>(utf8Chunk);
        while (reader.TryReadTo(out ReadOnlySequence<byte> lineSequence, (byte)'\n', advancePastDelimiter: true))
        {
            physicalLineNumber++;
            if (!TryDispatchLine(
                    lineSequence,
                    stripTrailingCr: true,
                    maxLineBytes,
                    unescapeScratch,
                    physicalLineNumber,
                    ref recordsProcessed,
                    ref consumer,
                    out error))
            {
                return false;
            }
        }

        consumed = reader.Position;
        ReadOnlySequence<byte> remaining = utf8Chunk.Slice(consumed);

        if (isCompleted)
        {
            if (!remaining.IsEmpty)
            {
                physicalLineNumber++;
                if (!TryDispatchLine(
                        remaining,
                        stripTrailingCr: false,
                        maxLineBytes,
                        unescapeScratch,
                        physicalLineNumber,
                        ref recordsProcessed,
                        ref consumer,
                        out error))
                {
                    return false;
                }

                consumed = utf8Chunk.End;
            }

            hasUnconsumedTail = false;
            return true;
        }

        if (remaining.Length > maxLineBytes)
        {
            error = new AggregationError(
                AggregationErrorCode.LineTooLong,
                $"Line exceeds maximum allowed length of {maxLineBytes} bytes.",
                physicalLineNumber + 1);
            return false;
        }

        hasUnconsumedTail = !remaining.IsEmpty;
        return true;
    }

    public static bool TryDispatchLine<TConsumer>(
        ReadOnlySequence<byte> lineSequence,
        bool stripTrailingCr,
        int maxLineBytes,
        Span<byte> unescapeScratch,
        long physicalLineNumber,
        ref long recordsProcessed,
        ref TConsumer consumer,
        out AggregationError error)
        where TConsumer : IJsonlLineConsumer
    {
        if (lineSequence.Length > maxLineBytes)
        {
            error = new AggregationError(
                AggregationErrorCode.LineTooLong,
                $"Line exceeds maximum allowed length of {maxLineBytes} bytes.",
                physicalLineNumber);
            return false;
        }

        if (lineSequence.IsSingleSegment)
        {
            ReadOnlySpan<byte> span = stripTrailingCr
                ? TrimTrailingCr(lineSequence.FirstSpan)
                : lineSequence.FirstSpan;

            return TryForwardNonEmptyLine(
                span,
                unescapeScratch,
                physicalLineNumber,
                ref recordsProcessed,
                ref consumer,
                out error);
        }

        int lineLength = (int)lineSequence.Length;
        if (lineLength <= StackCopyThreshold)
        {
            Span<byte> stackLine = stackalloc byte[lineLength];
            lineSequence.CopyTo(stackLine);
            ReadOnlySpan<byte> span = stripTrailingCr
                ? TrimTrailingCr(stackLine)
                : stackLine;

            return TryForwardNonEmptyLine(
                span,
                unescapeScratch,
                physicalLineNumber,
                ref recordsProcessed,
                ref consumer,
                out error);
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(lineLength);
        try
        {
            Span<byte> rentedSpan = rented.AsSpan(0, lineLength);
            lineSequence.CopyTo(rentedSpan);
            ReadOnlySpan<byte> span = stripTrailingCr
                ? TrimTrailingCr(rentedSpan)
                : rentedSpan;

            return TryForwardNonEmptyLine(
                span,
                unescapeScratch,
                physicalLineNumber,
                ref recordsProcessed,
                ref consumer,
                out error);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: false);
        }
    }

    private static bool TryForwardNonEmptyLine<TConsumer>(
        ReadOnlySpan<byte> lineSpan,
        Span<byte> unescapeScratch,
        long physicalLineNumber,
        ref long recordsProcessed,
        ref TConsumer consumer,
        out AggregationError error)
        where TConsumer : IJsonlLineConsumer
    {
        if (ShouldSkipEmptyLine(lineSpan))
        {
            error = default;
            return true;
        }

        if (!consumer.TryConsumeLine(lineSpan, unescapeScratch, physicalLineNumber, out error))
        {
            return false;
        }

        recordsProcessed++;
        return true;
    }
}
