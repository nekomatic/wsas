using System.IO.Pipelines;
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

            using var writer = new Utf8JsonWriter(output, WriterOptions);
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
                if (writtenSinceFlush >= _flushBatchSize)
                {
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
        Span<byte> numberBuffer = stackalloc byte[TemperatureMath.MaxFormattedByteLength];

        writer.Reset(output);
        writer.WriteStartObject();
        writer.WriteString("stationName"u8, aggregate.StationName);

        writer.WritePropertyName("min"u8);
        if (!TemperatureMath.TryFormatTenths(aggregate.MinTenths, numberBuffer, out int minLen))
        {
            return false;
        }
        writer.WriteRawValue(numberBuffer[..minLen], skipInputValidation: true);

        writer.WritePropertyName("mean"u8);
        if (!TemperatureMath.TryFormatTenths(aggregate.MeanTenths, numberBuffer, out int meanLen))
        {
            return false;
        }
        writer.WriteRawValue(numberBuffer[..meanLen], skipInputValidation: true);

        writer.WritePropertyName("max"u8);
        if (!TemperatureMath.TryFormatTenths(aggregate.MaxTenths, numberBuffer, out int maxLen))
        {
            return false;
        }
        writer.WriteRawValue(numberBuffer[..maxLen], skipInputValidation: true);

        writer.WriteEndObject();
        writer.Flush();

        Span<byte> newline = output.GetSpan(1);
        newline[0] = (byte)'\n';
        output.Advance(1);
        return true;
    }
}
