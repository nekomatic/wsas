using System.Diagnostics;
using WSAS.Common.Models;
using WSAS.Service.Serialization;

namespace WSAS.Service.Endpoints;

/// <summary>
/// Immutable <see cref="Stopwatch"/> timestamp tracker for <c>/api/weather/aggregate/metrics</c>.
/// No-ops all timestamp reads when <see cref="Enabled"/> is <c>false</c>.
/// </summary>
internal readonly struct RequestTimingTracker
{
    private readonly long _requestStartTicks;
    private readonly long _payloadDeliveredTicks;
    private readonly long _responseStartTicks;

    private RequestTimingTracker(
        bool enabled,
        long requestStartTicks,
        long payloadDeliveredTicks,
        long responseStartTicks)
    {
        Enabled = enabled;
        _requestStartTicks = requestStartTicks;
        _payloadDeliveredTicks = payloadDeliveredTicks;
        _responseStartTicks = responseStartTicks;
    }

    /// <summary>Indicates whether per-request timing capture and trailing metrics emission are active.</summary>
    public bool Enabled { get; }

    /// <summary>Starts tracking a new request, capturing the initial timestamp only when enabled.</summary>
    public static RequestTimingTracker Start(bool enabled)
        => new(enabled, enabled ? Stopwatch.GetTimestamp() : 0, 0, 0);

    /// <summary>Returns a copy recording when the request payload finished streaming through the core.</summary>
    public RequestTimingTracker WithPayloadDelivered()
        => Enabled
            ? new(true, _requestStartTicks, Stopwatch.GetTimestamp(), _responseStartTicks)
            : this;

    /// <summary>Returns a copy recording when JSONL response serialization began.</summary>
    public RequestTimingTracker WithResponseStart()
        => Enabled
            ? new(true, _requestStartTicks, _payloadDeliveredTicks, Stopwatch.GetTimestamp())
            : this;

    /// <summary>Computes the final end-to-end HTTP and core timing metrics snapshot.</summary>
    public AggregateResponseMetrics BuildMetrics(string correlationId, in AggregationMetrics coreMetrics)
    {
        long responseWrittenTicks = Stopwatch.GetTimestamp();
        double responseGenerationMs = Stopwatch.GetElapsedTime(_responseStartTicks, responseWrittenTicks).TotalMilliseconds;
        double payloadDeliveryMs = Stopwatch.GetElapsedTime(_requestStartTicks, _payloadDeliveredTicks).TotalMilliseconds;
        double responseHandlingMs = Stopwatch.GetElapsedTime(_payloadDeliveredTicks, responseWrittenTicks).TotalMilliseconds;
        double totalRequestMs = Stopwatch.GetElapsedTime(_requestStartTicks, responseWrittenTicks).TotalMilliseconds;
        double totalSessionMs = coreMetrics.PayloadWallMs + responseGenerationMs;

        return new AggregateResponseMetrics(
            correlationId,
            coreMetrics.RecordsProcessed,
            coreMetrics.UniqueStations,
            payloadDeliveryMs,
            coreMetrics.PayloadWallMs,
            coreMetrics.ParseAndAccumulateMs,
            coreMetrics.AvgRecordNs,
            responseGenerationMs,
            totalSessionMs,
            responseHandlingMs,
            totalRequestMs);
    }
}
