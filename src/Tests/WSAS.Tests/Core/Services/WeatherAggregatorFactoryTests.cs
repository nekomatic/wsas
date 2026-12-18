using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using WSAS.Common.Abstractions;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core.Configuration;
using WSAS.Core.Errors;
using WSAS.Core.Services;
using WSAS.Core.Services.Experiments.Configuration;
using WSAS.Core.Services.Experiments.Parsing;
using WSAS.Core.Services.Experiments.Pipeline;
using WSAS.Tests.Core.TestDoubles;

namespace WSAS.Tests.Core.Services;

[TestClass]
public sealed class WeatherAggregatorFactoryTests
{
    private static (WeatherAggregatorFactory Factory, RecordingLoggerFactory LoggerFactory) CreateFactoryWithLogs(
        int maxActiveSessions = IWsasCoreConfiguration.DefaultMaxActiveSessions)
    {
        var loggerFactory = new RecordingLoggerFactory();
        var options = new WsasCoreConfigurationSnapshot(maxActiveSessions: maxActiveSessions);
        var pipeline = new JsonlPipeline(
            new PipelineOptions(options.MaxLineBytes, options.MaxUniqueStations, options.MaxRecords, options.InitialCapacity, options.RoundingMode, SkipWhitespaceOnlyLines: false),
            new JsonlRecordParser(),
            new StationNameNormalizer(),
            new TemperatureParser());

        return (new WeatherAggregatorFactory(pipeline, options, loggerFactory), loggerFactory);
    }

    private static WeatherAggregatorFactory CreateFactory(int maxActiveSessions = IWsasCoreConfiguration.DefaultMaxActiveSessions)
        => CreateFactoryWithLogs(maxActiveSessions).Factory;

    [TestMethod(DisplayName = "Returns InvalidCorrelationId and logs EventId 1010 with '<invalid>' placeholder when correlation ID is blank or control-only.")]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("\r\n\t")]
    [DataRow("\u0000\u001F\u007F")]
    public void Create_BlankOrControlOnlyCorrelationId_ReturnsInvalidCorrelationId(string? invalidId)
    {
        (WeatherAggregatorFactory factory, RecordingLoggerFactory logs) = CreateFactoryWithLogs();

        Result<AggregationError, IWeatherAggregator> result = factory.Create(invalidId!);

        Assert.IsTrue(result.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.InvalidCorrelationId, err.Code);
        Assert.AreEqual(0, factory.ActiveSessionCount);
        Assert.IsTrue(logs.Entries.Any(e =>
            e.EventId.Id == 1010 &&
            e.Level == LogLevel.Warning &&
            e.Message.Contains("<invalid>") &&
            e.Message.Contains("InvalidCorrelationId")));
    }

    [TestMethod(DisplayName = "Returns DuplicateCorrelationId with EventId 1010 while active and allows reuse after disposal.")]
    public void Create_DuplicateActiveCorrelationId_RejectsUntilDisposed()
    {
        (WeatherAggregatorFactory factory, RecordingLoggerFactory logs) = CreateFactoryWithLogs();

        IWeatherAggregator first = PipeTestHelper.RequireSession(factory, "req-dup-01");
        Assert.AreEqual(1, factory.ActiveSessionCount);

        Result<AggregationError, IWeatherAggregator> duplicate = factory.Create("req-dup-01");
        Assert.IsTrue(duplicate.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.DuplicateCorrelationId, err.Code);
        Assert.AreEqual(1, factory.ActiveSessionCount);
        Assert.IsTrue(logs.Entries.Any(e =>
            e.EventId.Id == 1010 &&
            e.Message.Contains("req-dup-01") &&
            e.Message.Contains("DuplicateCorrelationId")));

        first.Dispose();
        Assert.AreEqual(0, factory.ActiveSessionCount);

        using IWeatherAggregator reused = PipeTestHelper.RequireSession(factory, "req-dup-01");
        Assert.AreEqual("req-dup-01", reused.CorrelationId);
        Assert.AreEqual(1, factory.ActiveSessionCount);
    }

    [TestMethod(DisplayName = "Returns sanitized ActiveSessionLimitExceeded while logging exact active count and limit under EventId 1010.")]
    public void Create_ExceedsMaxActiveSessions_ReturnsSanitizedActiveSessionLimitExceeded()
    {
        (WeatherAggregatorFactory factory, RecordingLoggerFactory logs) = CreateFactoryWithLogs(maxActiveSessions: 2);

        IWeatherAggregator s1 = PipeTestHelper.RequireSession(factory, "req-1");
        IWeatherAggregator s2 = PipeTestHelper.RequireSession(factory, "req-2");
        Assert.AreEqual(2, factory.ActiveSessionCount);

        Result<AggregationError, IWeatherAggregator> third = factory.Create("req-3");
        Assert.IsTrue(third.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.ActiveSessionLimitExceeded, err.Code);
        Assert.AreEqual(CoreErrorMapper.SanitizedActiveSessionLimitMessage, err.Message);
        Assert.IsTrue(logs.Entries.Any(e =>
            e.EventId.Id == 1010 &&
            e.Message.Contains("req-3") &&
            e.Message.Contains("ActiveSessionLimitExceeded") &&
            e.Message.Contains("(2)")));

        s1.Dispose();
        Assert.AreEqual(1, factory.ActiveSessionCount);

        using IWeatherAggregator s3 = PipeTestHelper.RequireSession(factory, "req-3");
        Assert.AreEqual(2, factory.ActiveSessionCount);
        s2.Dispose();
    }

    [TestMethod(DisplayName = "Sanitizes control characters and clamps overly long correlation IDs supplied by callers.")]
    public void Create_WithControlCharsOrLongCorrelationId_SanitizesAndClamps()
    {
        WeatherAggregatorFactory factory = CreateFactory();

        using IWeatherAggregator sControl = PipeTestHelper.RequireSession(factory, "req\r\nforged\0id");
        using IWeatherAggregator sLong = PipeTestHelper.RequireSession(factory, new string('x', WeatherAggregatorFactory.MaxCorrelationIdLength + 32));

        Assert.AreEqual("req__forged_id", sControl.CorrelationId);
        Assert.AreEqual(WeatherAggregatorFactory.MaxCorrelationIdLength, sLong.CorrelationId.Length);
    }

    [TestMethod(DisplayName = "Tracks active sessions accurately under concurrent Create and Dispose calls without leaking slots.")]
    public async Task Create_ConcurrentCreateAndDispose_TracksSlotsThreadSafely()
    {
        WeatherAggregatorFactory factory = CreateFactory(maxActiveSessions: 64);
        var ids = new ConcurrentBag<string>();

        Task[] tasks = Enumerable.Range(0, 8)
            .Select(worker => Task.Run(() =>
            {
                for (int i = 0; i < 50; i++)
                {
                    string cid = $"w-{worker}-{i}";
                    using IWeatherAggregator session = PipeTestHelper.RequireSession(factory, cid);
                    ids.Add(session.CorrelationId);
                }
            }))
            .ToArray();

        await Task.WhenAll(tasks);

        Assert.AreEqual(400, ids.Count);
        Assert.AreEqual(400, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.AreEqual(0, factory.ActiveSessionCount);
    }
}
