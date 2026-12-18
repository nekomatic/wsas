using System.IO.Pipelines;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Logging;
using WSAS.Common.Abstractions;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Common.Primitives;
using WSAS.Core;
using WSAS.Core.Configuration;
using WSAS.Tests.Core.TestDoubles;

namespace WSAS.Tests.Core;

[TestClass]
public sealed class WsasCoreFactoryTests
{
    private sealed class CountingConfiguration(IWsasCoreConfiguration inner) : IWsasCoreConfiguration
    {
        public int InitialCapacityReads { get; private set; }
        public int MaxUniqueStationsReads { get; private set; }
        public int MaxLineBytesReads { get; private set; }
        public int RoundingModeReads { get; private set; }
        public int MaxRecordsReads { get; private set; }
        public int MaxActiveSessionsReads { get; private set; }

        public int InitialCapacity
        {
            get
            {
                InitialCapacityReads++;
                return inner.InitialCapacity;
            }
        }

        public int MaxUniqueStations
        {
            get
            {
                MaxUniqueStationsReads++;
                return inner.MaxUniqueStations;
            }
        }

        public int MaxLineBytes
        {
            get
            {
                MaxLineBytesReads++;
                return inner.MaxLineBytes;
            }
        }

        public MidpointRounding RoundingMode
        {
            get
            {
                RoundingModeReads++;
                return inner.RoundingMode;
            }
        }

        public long MaxRecords
        {
            get
            {
                MaxRecordsReads++;
                return inner.MaxRecords;
            }
        }

        public int MaxActiveSessions
        {
            get
            {
                MaxActiveSessionsReads++;
                return inner.MaxActiveSessions;
            }
        }
    }

    [TestMethod(DisplayName = "Creates an isolated IWeatherAggregatorFactory with NullLoggerFactory fallback using default configuration.")]
    public void CreateAggregatorFactory_DefaultOverload_CreatesWorkingFactory()
    {
        IWeatherAggregatorFactory factory = PipeTestHelper.RequireFactory();

        using IWeatherAggregator session = PipeTestHelper.RequireSession(factory, "req-factory-01");
        Assert.AreEqual("req-factory-01", session.CorrelationId);
    }

    [TestMethod(DisplayName = "Logs core factory initialization (1009) and session lifecycle events (1000) to the caller-supplied ILoggerFactory.")]
    public void CreateAggregatorFactory_WithLoggerFactory_LogsInitializationAndSessionCreation()
    {
        var loggerFactory = new RecordingLoggerFactory();
        IWeatherAggregatorFactory factory = PipeTestHelper.RequireFactory(loggerFactory);

        Assert.IsTrue(loggerFactory.Entries.Any(e => e.EventId.Id == 1009 && e.Level == LogLevel.Information));

        using IWeatherAggregator session = PipeTestHelper.RequireSession(factory, "req-logged-01");

        Assert.IsTrue(loggerFactory.Entries.Any(e => e.EventId.Id == 1000 && e.Message.Contains("req-logged-01")));
    }

    [TestMethod(DisplayName = "Returns InvalidConfiguration error, logs EventId 1013, and fails validation without throwing when configuration is null.")]
    public void CreateAndValidate_NullConfiguration_ReturnsInvalidConfigurationWithoutThrowing()
    {
        var loggerFactory = new RecordingLoggerFactory();
        IWsasCoreConfiguration nullConfig = null!;

        Result<AggregationError, IWeatherAggregatorFactory> createResult =
            WsasCoreFactory.CreateAggregatorFactory(nullConfig, loggerFactory);

        Assert.IsTrue(createResult.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.InvalidConfiguration, err.Code);
        Assert.IsFalse(string.IsNullOrWhiteSpace(err.Message));
        Assert.IsTrue(loggerFactory.Entries.Any(e => e.EventId.Id == 1013 && e.Level == LogLevel.Error));

        Assert.IsFalse(WsasCoreFactory.TryValidateConfiguration(nullConfig, out string? validationError));
        Assert.IsFalse(string.IsNullOrWhiteSpace(validationError));
    }

    [TestMethod(DisplayName = "Returns InvalidConfiguration error and logs EventId 1013 when CreateAggregatorFactory receives out-of-range configuration values.")]
    [DataRow(0, 100, 128, MidpointRounding.AwayFromZero, 1)]
    [DataRow(101, 100, 128, MidpointRounding.AwayFromZero, 1)]
    [DataRow(1, 0, 128, MidpointRounding.AwayFromZero, 1)]
    [DataRow(1, 10, 127, MidpointRounding.AwayFromZero, 1)]
    [DataRow(1, 10, 128, MidpointRounding.ToZero, 1)]
    [DataRow(1, 10, 128, MidpointRounding.AwayFromZero, 0)]
    public void CreateAggregatorFactory_InvalidConfiguration_ReturnsInvalidConfigurationError(
        int initialCapacity,
        int maxUniqueStations,
        int maxLineBytes,
        MidpointRounding roundingMode,
        int maxActiveSessions)
    {
        var loggerFactory = new RecordingLoggerFactory();
        var invalid = new MutableTestCoreConfiguration
        {
            InitialCapacity = initialCapacity,
            MaxUniqueStations = maxUniqueStations,
            MaxLineBytes = maxLineBytes,
            RoundingMode = roundingMode,
            MaxActiveSessions = maxActiveSessions
        };

        Result<AggregationError, IWeatherAggregatorFactory> createResult =
            WsasCoreFactory.CreateAggregatorFactory(invalid, loggerFactory);

        Assert.IsTrue(createResult.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.InvalidConfiguration, err.Code);
        Assert.IsFalse(string.IsNullOrWhiteSpace(err.Message));
        Assert.IsTrue(loggerFactory.Entries.Any(e => e.EventId.Id == 1013 && e.Level == LogLevel.Error));
    }

    [TestMethod(DisplayName = "Returns InvalidConfiguration error and fails validation without throwing when a caller configuration getter throws.")]
    public void CreateAndValidate_ThrowingConfigurationGetter_ReturnsInvalidConfigurationWithoutThrowing()
    {
        var loggerFactory = new RecordingLoggerFactory();
        var faulty = new ThrowingConfiguration();

        Result<AggregationError, IWeatherAggregatorFactory> createResult =
            WsasCoreFactory.CreateAggregatorFactory(faulty, loggerFactory);

        Assert.IsTrue(createResult.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.InvalidConfiguration, err.Code);
        Assert.IsTrue(loggerFactory.Entries.Any(e => e.EventId.Id == 1013 && e.Level == LogLevel.Error));

        Assert.IsFalse(WsasCoreFactory.TryValidateConfiguration(faulty, out string? validationError));
        Assert.IsFalse(string.IsNullOrWhiteSpace(validationError));
    }

    [TestMethod(DisplayName = "Clones every IWsasCoreConfiguration property exactly once during creation and validation.")]
    public void CreateAndValidate_ReadsEachPropertyExactlyOnce()
    {
        var inner = new MutableTestCoreConfiguration();
        var countingCreate = new CountingConfiguration(inner);

        Assert.IsTrue(WsasCoreFactory.CreateAggregatorFactory(countingCreate).TryGetValue(out _));

        Assert.AreEqual(1, countingCreate.InitialCapacityReads);
        Assert.AreEqual(1, countingCreate.MaxUniqueStationsReads);
        Assert.AreEqual(1, countingCreate.MaxLineBytesReads);
        Assert.AreEqual(1, countingCreate.RoundingModeReads);
        Assert.AreEqual(1, countingCreate.MaxRecordsReads);
        Assert.AreEqual(1, countingCreate.MaxActiveSessionsReads);

        var countingValidate = new CountingConfiguration(inner);
        Assert.IsTrue(WsasCoreFactory.TryValidateConfiguration(countingValidate, out string? error));
        Assert.IsNull(error);
        Assert.AreEqual(1, countingValidate.InitialCapacityReads);
        Assert.AreEqual(1, countingValidate.MaxUniqueStationsReads);
        Assert.AreEqual(1, countingValidate.MaxLineBytesReads);
        Assert.AreEqual(1, countingValidate.RoundingModeReads);
        Assert.AreEqual(1, countingValidate.MaxRecordsReads);
        Assert.AreEqual(1, countingValidate.MaxActiveSessionsReads);
    }

    [TestMethod(DisplayName = "Preserves cloned factory settings when caller mutates the input configuration DTO after creation.")]
    public async Task CreateAggregatorFactory_MutatingInputDtoAfterCreation_DoesNotAffectSessions()
    {
        var dto = new MutableTestCoreConfiguration
        {
            InitialCapacity = 2,
            MaxUniqueStations = 10,
            MaxLineBytes = 256,
            RoundingMode = MidpointRounding.AwayFromZero,
            MaxActiveSessions = 4
        };

        IWeatherAggregatorFactory factory = PipeTestHelper.RequireFactory(dto);

        // Mutate the consumer DTO aggressively (including invalid capacity and different rounding/line limits).
        dto.InitialCapacity = 999;
        dto.MaxUniqueStations = 1;
        dto.MaxLineBytes = 128;
        dto.RoundingMode = MidpointRounding.ToEven;
        dto.MaxActiveSessions = 0;

        await using IWeatherAggregator session = PipeTestHelper.RequireSession(factory, "req-immutable");
        // First line is 137 bytes (> mutated 128, <= cloned 256) with a valid 100-byte station name.
        string payload =
            $"{{\"stationName\":\"{new string('S', 100)}\",\"temperature\":-99.9}}\n" +
            "{\"stationName\":\"Half\",\"temperature\":0.0}\n" +
            "{\"stationName\":\"Half\",\"temperature\":0.1}\n";

        PipeReader reader = PipeTestHelper.CreateChunkedReader(payload, 32);
        Assert.IsTrue((await session.ProcessAsync(reader)).TryGetValue(out AggregationResult result));
        await reader.CompleteAsync();

        Assert.AreEqual(2, result.UniqueStations);
        Assert.AreEqual("Half", result.Stations[0].StationName);
        Assert.AreEqual(0.0m, result.Stations[0].Min);
        Assert.AreEqual(0.1m, result.Stations[0].Mean);
        Assert.AreEqual(0.1m, result.Stations[0].Max);
    }

    [TestMethod(DisplayName = "Exports only IWsasCoreConfiguration and WsasCoreFactory publicly from WSAS.Core.")]
    public void AssemblyExportedTypes_ExposesOnlyApprovedPublicSurface()
    {
        string[] exportedTypeNames = typeof(WsasCoreFactory).Assembly
            .GetExportedTypes()
            .Select(t => t.FullName!)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        string[] expected =
        [
            typeof(IWsasCoreConfiguration).FullName!,
            typeof(WsasCoreFactory).FullName!
        ];
        Array.Sort(expected, StringComparer.Ordinal);

        CollectionAssert.AreEqual(expected, exportedTypeNames);
        Assert.IsNull(typeof(IWsasCoreConfiguration).GetField("MinLineBytes", BindingFlags.Public | BindingFlags.Static));
    }

    [TestMethod(DisplayName = "Completes session lifecycle cleanly without leaking state when caller-supplied ILogger throws.")]
    public async Task CreateAggregatorFactory_ThrowingLogger_DoesNotBreakSessionLifecycle()
    {
        IWeatherAggregatorFactory factory = PipeTestHelper.RequireFactory(new ThrowingLoggerFactory());

        await using IWeatherAggregator session = PipeTestHelper.RequireSession(factory, "req-throwing-logger", enableMetrics: true);
        PipeReader reader = PipeTestHelper.CreateChunkedReader("{\"stationName\":\"hamburg\",\"temperature\":12.0}\n", 16);

        Assert.IsTrue((await session.ProcessAsync(reader)).TryGetValue(out AggregationResult result));
        await reader.CompleteAsync();

        Assert.AreEqual(1L, result.LinesProcessed);
        Assert.AreEqual(1, result.UniqueStations);
        Assert.AreEqual("Hamburg", result.Stations[0].StationName);
    }

    private sealed class ThrowingConfiguration : IWsasCoreConfiguration
    {
        public int InitialCapacity => throw new InvalidOperationException("Simulated faulty configuration getter.");
        public int MaxUniqueStations => 100;
        public int MaxLineBytes => 1024;
        public MidpointRounding RoundingMode => MidpointRounding.AwayFromZero;
        public long MaxRecords => 1_000_000_000L;
        public int MaxActiveSessions => 1_024;
    }

    private sealed class ThrowingLoggerFactory : ILoggerFactory
    {
        public void AddProvider(ILoggerProvider provider)
        {
        }

        public ILogger CreateLogger(string categoryName) => new ThrowingLogger();

        public void Dispose()
        {
        }

        private sealed class ThrowingLogger : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
                => throw new InvalidOperationException("Simulated untrusted logger failure.");
        }
    }
}
