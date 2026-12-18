using System.Collections.Concurrent;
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
    private static WeatherAggregatorFactory CreateFactory(int maxActiveSessions = IWsasCoreConfiguration.DefaultMaxActiveSessions)
    {
        var options = new WsasCoreConfigurationSnapshot(maxActiveSessions: maxActiveSessions);
        var pipeline = new JsonlPipeline(
            new PipelineOptions(options.MaxLineBytes, options.MaxUniqueStations, options.MaxRecords, options.InitialCapacity, options.RoundingMode, SkipWhitespaceOnlyLines: false),
            new JsonlRecordParser(),
            new StationNameNormalizer(),
            new TemperatureParser());

        return new WeatherAggregatorFactory(pipeline, options, new RecordingLoggerFactory());
    }

    [TestMethod(DisplayName = "Returns InvalidCorrelationId error when correlation ID is null, empty, whitespace-only, or control-character-only.")]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("\r\n\t")]
    [DataRow("\u0000\u001F\u007F")]
    public void Create_BlankOrControlOnlyCorrelationId_ReturnsInvalidCorrelationId(string? invalidId)
    {
        WeatherAggregatorFactory factory = CreateFactory();

        Result<AggregationError, IWeatherAggregator> result = factory.Create(invalidId!);

        Assert.IsTrue(result.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.InvalidCorrelationId, err.Code);
        Assert.AreEqual(0, factory.ActiveSessionCount);
    }

    [TestMethod(DisplayName = "Returns DuplicateCorrelationId while a session is active and allows reuse after disposal.")]
    public void Create_DuplicateActiveCorrelationId_RejectsUntilDisposed()
    {
        WeatherAggregatorFactory factory = CreateFactory();

        IWeatherAggregator first = PipeTestHelper.RequireSession(factory, "req-dup-01");
        Assert.AreEqual(1, factory.ActiveSessionCount);

        Result<AggregationError, IWeatherAggregator> duplicate = factory.Create("req-dup-01");
        Assert.IsTrue(duplicate.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.DuplicateCorrelationId, err.Code);
        Assert.AreEqual(1, factory.ActiveSessionCount);

        first.Dispose();
        Assert.AreEqual(0, factory.ActiveSessionCount);

        using IWeatherAggregator reused = PipeTestHelper.RequireSession(factory, "req-dup-01");
        Assert.AreEqual("req-dup-01", reused.CorrelationId);
        Assert.AreEqual(1, factory.ActiveSessionCount);
    }

    [TestMethod(DisplayName = "Returns sanitized ActiveSessionLimitExceeded when concurrent active sessions reach MaxActiveSessions.")]
    public void Create_ExceedsMaxActiveSessions_ReturnsSanitizedActiveSessionLimitExceeded()
    {
        WeatherAggregatorFactory factory = CreateFactory(maxActiveSessions: 2);

        IWeatherAggregator s1 = PipeTestHelper.RequireSession(factory, "req-1");
        IWeatherAggregator s2 = PipeTestHelper.RequireSession(factory, "req-2");
        Assert.AreEqual(2, factory.ActiveSessionCount);

        Result<AggregationError, IWeatherAggregator> third = factory.Create("req-3");
        Assert.IsTrue(third.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.ActiveSessionLimitExceeded, err.Code);
        Assert.AreEqual(CoreErrorMapper.SanitizedActiveSessionLimitMessage, err.Message);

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
