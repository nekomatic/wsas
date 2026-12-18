using System.Collections.Immutable;
using System.Globalization;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Common.Primitives;

namespace WSAS.Service.Serialization;

internal sealed class JsonlResultWriter
{
    private const int MaxFormattedDecimalBytes = 32;

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false,
        SkipValidation = false
    };

    private readonly int _flushBatchSize;

    internal JsonlResultWriter(int flushBatchSize)
    {
        _flushBatchSize = flushBatchSize > 0 ? flushBatchSize : 256;
    }

    public async ValueTask<Result<AggregationError, Unit>> WriteAsync(
        ImmutableArray<StationAggregateResult> aggregates,
        PipeWriter output,
        CancellationToken cancellationToken = default)
    {
        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (output is null)
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.InvalidState,
                "Destination PipeWriter must not be null."));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.Canceled,
                "Result writing was canceled."));
        }

        try
        {
            if (aggregates.IsDefaultOrEmpty)
            {
                FlushResult emptyFlush = await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                return emptyFlush.IsCanceled
                    ? Result<AggregationError, Unit>.Err(new AggregationError(
                        AggregationErrorCode.Canceled,
                        "Result writing flush was canceled."))
                    : Result<AggregationError, Unit>.Ok(Unit.Value);
            }

            await using var writer = new Utf8JsonWriter(output, WriterOptions);
            int writtenSinceFlush = 0;

            for (int i = 0; i < aggregates.Length; i++)
            {
                if (!TryWriteSingleLine(writer, output, aggregates[i]))
                {
                    return Result<AggregationError, Unit>.Err(new AggregationError(
                        AggregationErrorCode.UnexpectedFailure,
                        "Failed to format aggregation result."));
                }

                writtenSinceFlush++;
                if (writtenSinceFlush < _flushBatchSize)
                {
                    continue;
                }

                writtenSinceFlush = 0;
                FlushResult flush = await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                if (flush.IsCanceled)
                {
                    return Result<AggregationError, Unit>.Err(new AggregationError(
                        AggregationErrorCode.Canceled,
                        "Result writing flush was canceled."));
                }

                if (flush.IsCompleted)
                {
                    return Result<AggregationError, Unit>.Ok(Unit.Value);
                }
            }

            if (writtenSinceFlush == 0)
            {
                return Result<AggregationError, Unit>.Ok(Unit.Value);
            }

            FlushResult finalFlush = await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            return finalFlush.IsCanceled
                ? Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.Canceled,
                    "Result writing final flush was canceled."))
                : Result<AggregationError, Unit>.Ok(Unit.Value);
        }
        catch (OperationCanceledException)
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.Canceled,
                "Result writing was canceled."));
        }
    }

    private static bool TryWriteSingleLine(Utf8JsonWriter writer, PipeWriter output, in StationAggregateResult aggregate)
    {
        Span<byte> numberBuffer = stackalloc byte[MaxFormattedDecimalBytes];

        writer.Reset();
        writer.WriteStartObject();
        writer.WriteString("stationName"u8, aggregate.StationName);

        if (!TryWriteDecimalProperty(writer, "min"u8, aggregate.Min, numberBuffer) ||
            !TryWriteDecimalProperty(writer, "mean"u8, aggregate.Mean, numberBuffer) ||
            !TryWriteDecimalProperty(writer, "max"u8, aggregate.Max, numberBuffer))
        {
            return false;
        }

        writer.WriteEndObject();
        writer.Flush();

        Span<byte> newline = output.GetSpan(1);
        newline[0] = (byte)'\n';
        output.Advance(1);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryWriteDecimalProperty(
        Utf8JsonWriter writer,
        ReadOnlySpan<byte> propertyNameUtf8,
        decimal value,
        Span<byte> numberBuffer)
    {
        writer.WritePropertyName(propertyNameUtf8);

        // Normalize -0.0m to 0.0m and format with mandatory invariant 1 fractional digit.
        decimal normalized = value == 0m ? 0m : value;
        if (!normalized.TryFormat(numberBuffer, out int written, "F1", CultureInfo.InvariantCulture))
        {
            return false;
        }

        writer.WriteRawValue(numberBuffer[..written], skipInputValidation: true);
        return true;
    }
}
