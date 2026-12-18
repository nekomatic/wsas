using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Common.Primitives;
using WSAS.Service.Configuration;
using WSAS.Service.Options;

namespace WSAS.Service.Serialization;

/// <summary>
/// Streams sorted <see cref="StationAggregateResult"/> entries and optional trailing metrics
/// as compact UTF-8 JSON Lines (JSONL) directly into a <see cref="PipeWriter"/>.
/// </summary>
internal sealed class JsonlResultWriter
{
    // Worst-case decimal.MinValue formatted with "F1" is 32 UTF-8 bytes; 36 guarantees TryFormat always succeeds.
    private const int MaxFormattedDecimalBytes = 36;
    private const string TemperatureFormat = "F1";
    private const string FlushCanceledMessage = "Result writing flush was canceled.";

    private static ReadOnlySpan<byte> StationNamePropertyUtf8 => "stationName"u8;
    private static ReadOnlySpan<byte> MinPropertyUtf8 => "min"u8;
    private static ReadOnlySpan<byte> MeanPropertyUtf8 => "mean"u8;
    private static ReadOnlySpan<byte> MaxPropertyUtf8 => "max"u8;

    // Preserve literal UTF-8 station names while escaping JSON syntax/control characters.
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly int _flushBatchSize;

    internal JsonlResultWriter(int flushBatchSize)
    {
        _flushBatchSize = flushBatchSize > 0 ? flushBatchSize : WsasCoreOptions.DefaultFlushBatchSize;
    }

    /// <summary>
    /// Writes all station aggregates as newline-delimited JSON objects, flushing every configured batch.
    /// </summary>
    public async ValueTask<Result<AggregationError, Unit>> WriteAsync(
        ImmutableArray<StationAggregateResult> aggregates,
        PipeWriter output,
        CancellationToken cancellationToken = default)
    {
        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (output is null)
        {
            return Err(AggregationErrorCode.InvalidState, "Destination PipeWriter must not be null.");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Err(AggregationErrorCode.Canceled, "Result writing was canceled.");
        }

        try
        {
            if (aggregates.IsDefaultOrEmpty)
            {
                FlushResult emptyFlush = await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                return emptyFlush.IsCanceled ? Err(AggregationErrorCode.Canceled, FlushCanceledMessage) : Ok();
            }

            // PipeWriter implements IBufferWriter<byte>, so Utf8JsonWriter disposal is purely synchronous.
            using var writer = new Utf8JsonWriter(output, WriterOptions);

            for (int i = 0; i < aggregates.Length; i++)
            {
                WriteSingleLine(writer, output, aggregates[i]);

                bool isBatchBoundary = (i + 1) % _flushBatchSize == 0;
                bool isLastItem = i == aggregates.Length - 1;
                if (!isBatchBoundary && !isLastItem)
                {
                    continue;
                }

                FlushResult flush = await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                if (flush.IsCanceled)
                {
                    return Err(AggregationErrorCode.Canceled, FlushCanceledMessage);
                }

                if (flush.IsCompleted)
                {
                    return Ok();
                }
            }

            return Ok();
        }
        catch (OperationCanceledException)
        {
            return Err(AggregationErrorCode.Canceled, "Result writing was canceled.");
        }
    }

    /// <summary>
    /// Appends the trailing metrics JSON object terminated by LF directly to <paramref name="output"/>.
    /// </summary>
    public void WriteMetricsLine(PipeWriter output, AggregateMetricsLine metricsLine)
    {
        using (var jsonWriter = new Utf8JsonWriter(output))
        {
            JsonSerializer.Serialize(
                jsonWriter,
                metricsLine,
                WsasServiceJsonContext.Default.AggregateMetricsLine);
        }

        AppendNewline(output);
    }

    private static void WriteSingleLine(Utf8JsonWriter writer, PipeWriter output, in StationAggregateResult aggregate)
    {
        Span<byte> numberBuffer = stackalloc byte[MaxFormattedDecimalBytes];

        writer.Reset();
        writer.WriteStartObject();
        writer.WriteString(StationNamePropertyUtf8, aggregate.StationName);
        WriteDecimalProperty(writer, MinPropertyUtf8, aggregate.Min, numberBuffer);
        WriteDecimalProperty(writer, MeanPropertyUtf8, aggregate.Mean, numberBuffer);
        WriteDecimalProperty(writer, MaxPropertyUtf8, aggregate.Max, numberBuffer);
        writer.WriteEndObject();
        writer.Flush();

        AppendNewline(output);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteDecimalProperty(
        Utf8JsonWriter writer,
        ReadOnlySpan<byte> propertyNameUtf8,
        decimal value,
        Span<byte> numberBuffer)
    {
        writer.WritePropertyName(propertyNameUtf8);

        // Normalize -0.0m to 0.0m and format with mandatory invariant 1 fractional digit.
        decimal normalized = value == 0m ? 0m : value;
        bool formatted = normalized.TryFormat(numberBuffer, out int written, TemperatureFormat, CultureInfo.InvariantCulture);
        Debug.Assert(formatted, "MaxFormattedDecimalBytes (36) must fit any F1-formatted decimal.");

        writer.WriteRawValue(numberBuffer.Slice(0, written), skipInputValidation: true);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AppendNewline(PipeWriter output)
    {
        Span<byte> newline = output.GetSpan(1);
        newline[0] = WsasServiceConstants.NewlineByte;
        output.Advance(1);
    }

    private static Result<AggregationError, Unit> Ok()
        => Result<AggregationError, Unit>.Ok(Unit.Value);

    private static Result<AggregationError, Unit> Err(AggregationErrorCode code, string message)
        => Result<AggregationError, Unit>.Err(new AggregationError(code, message));
}
