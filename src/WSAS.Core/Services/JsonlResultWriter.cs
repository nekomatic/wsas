using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Options;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core.Algorithms;
using WSAS.Core.Models;
using WSAS.Core.Options;
using WSAS.Core.Services.Abstractions;

namespace WSAS.Core.Services;

internal sealed class JsonlResultWriter : IJsonlResultWriter
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false,
        SkipValidation = false
    };

    private readonly int _flushBatchSize;

    internal JsonlResultWriter(IOptions<WsasCoreOptions> options)
    {
        _flushBatchSize = options.Value.FlushBatchSize;
    }

    public async ValueTask<Result<AggregationError, Unit>> WriteAsync(
        ReadOnlyMemory<StationAggregateEntry> aggregates,
        PipeWriter output,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.Canceled,
                "Result writing was canceled."));
        }

        try
        {
            if (aggregates.IsEmpty)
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
                if (!TryWriteSingleLine(writer, output, aggregates.Span[i]))
                {
                    return Result<AggregationError, Unit>.Err(new AggregationError(
                        AggregationErrorCode.UnexpectedFailure,
                        $"Failed to format temperature values for station '{aggregates.Span[i].StationName}'."));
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

    private static bool TryWriteSingleLine(Utf8JsonWriter writer, PipeWriter output, in StationAggregateEntry aggregate)
    {
        Span<byte> numberBuffer = stackalloc byte[Measurements.MaxFormattedByteLength];

        writer.Reset();
        writer.WriteStartObject();
        writer.WriteString("stationName"u8, aggregate.StationName);

        if (!TryWriteTenthsProperty(writer, "min"u8, aggregate.MinTenths, numberBuffer) ||
            !TryWriteTenthsProperty(writer, "mean"u8, aggregate.MeanTenths, numberBuffer) ||
            !TryWriteTenthsProperty(writer, "max"u8, aggregate.MaxTenths, numberBuffer))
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
    private static bool TryWriteTenthsProperty(
        Utf8JsonWriter writer,
        ReadOnlySpan<byte> propertyNameUtf8,
        short tenths,
        Span<byte> numberBuffer)
    {
        writer.WritePropertyName(propertyNameUtf8);
        if (!Measurements.TryFormatTenths(tenths, numberBuffer, out int written))
        {
            return false;
        }

        writer.WriteRawValue(numberBuffer[..written], skipInputValidation: true);
        return true;
    }
}
