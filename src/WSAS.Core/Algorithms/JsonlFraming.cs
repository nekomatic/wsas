using System.Buffers;
using WSAS.Common.Errors;
using WSAS.Core.Configuration;
using WSAS.Core.Services;
using WSAS.Core.Services.Abstractions;

namespace WSAS.Core.Algorithms;

internal static class JsonlFraming
{
    internal const int StackCopyThreshold = 1_024;

    private static ReadOnlySpan<byte> TrimTrailingCr(ReadOnlySpan<byte> lineSpan)
        => !lineSpan.IsEmpty && lineSpan[^1] == (byte)'\r'
            ? lineSpan[..^1]
            : lineSpan;

    private static bool ShouldSkipEmptyLine(ReadOnlySpan<byte> lineSpan)
        => lineSpan.IsEmpty;

    internal static bool ProcessChunk<TConsumer>(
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
        => ProcessChunk(
            utf8Chunk,
            isCompleted,
            maxLineBytes,
            IWsasCoreConfiguration.DefaultMaxRecords,
            WsasCoreBufferPools.Default.LineBuffers,
            unescapeScratch,
            ref physicalLineNumber,
            ref recordsProcessed,
            ref hasUnconsumedTail,
            out consumed,
            ref consumer,
            out error);

    internal static bool ProcessChunk<TConsumer>(
        ReadOnlySequence<byte> utf8Chunk,
        bool isCompleted,
        int maxLineBytes,
        long maxRecords,
        Span<byte> unescapeScratch,
        ref long physicalLineNumber,
        ref long recordsProcessed,
        ref bool hasUnconsumedTail,
        out SequencePosition consumed,
        ref TConsumer consumer,
        out AggregationError error)
        where TConsumer : IJsonlLineConsumer
        => ProcessChunk(
            utf8Chunk,
            isCompleted,
            maxLineBytes,
            maxRecords,
            WsasCoreBufferPools.Default.LineBuffers,
            unescapeScratch,
            ref physicalLineNumber,
            ref recordsProcessed,
            ref hasUnconsumedTail,
            out consumed,
            ref consumer,
            out error);

    internal static bool ProcessChunk<TConsumer>(
        ReadOnlySequence<byte> utf8Chunk,
        bool isCompleted,
        int maxLineBytes,
        long maxRecords,
        ArrayPool<byte> lineBufferPool,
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
                    maxRecords,
                    lineBufferPool,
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
                        maxRecords,
                        lineBufferPool,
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

    private static bool TryDispatchLine<TConsumer>(
        ReadOnlySequence<byte> lineSequence,
        bool stripTrailingCr,
        int maxLineBytes,
        long maxRecords,
        ArrayPool<byte> lineBufferPool,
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
                maxRecords,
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
                maxRecords,
                unescapeScratch,
                physicalLineNumber,
                ref recordsProcessed,
                ref consumer,
                out error);
        }

        byte[] rented = lineBufferPool.Rent(lineLength);
        try
        {
            Span<byte> rentedSpan = rented.AsSpan(0, lineLength);
            lineSequence.CopyTo(rentedSpan);
            ReadOnlySpan<byte> span = stripTrailingCr
                ? TrimTrailingCr(rentedSpan)
                : rentedSpan;

            return TryForwardNonEmptyLine(
                span,
                maxRecords,
                unescapeScratch,
                physicalLineNumber,
                ref recordsProcessed,
                ref consumer,
                out error);
        }
        finally
        {
            lineBufferPool.Return(rented, clearArray: false);
        }
    }

    private static bool TryForwardNonEmptyLine<TConsumer>(
        ReadOnlySpan<byte> lineSpan,
        long maxRecords,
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

        if (recordsProcessed >= maxRecords)
        {
            error = new AggregationError(
                AggregationErrorCode.RecordLimitExceeded,
                $"Record count exceeds maximum allowed limit of {maxRecords} records.",
                physicalLineNumber);
            return false;
        }

        if (!consumer.TryConsumeLine(lineSpan, unescapeScratch, physicalLineNumber, out error))
        {
            return false;
        }

        recordsProcessed++;
        return true;
    }
}
