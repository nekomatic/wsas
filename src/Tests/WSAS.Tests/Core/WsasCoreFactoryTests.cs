using System.Buffers;
using System.IO.Pipelines;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Logging;
using WSAS.Common.Abstractions;
using WSAS.Common.Models;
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
        public int FlushBatchSizeReads { get; private set; }
        public int MaxRecordsReads { get; private set; }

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

        public int FlushBatchSize
        {
            get
            {
                FlushBatchSizeReads++;
                return inner.FlushBatchSize;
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
    }

    [TestMethod(DisplayName = "Creates an isolated IWeatherAggregatorFactory with NullLoggerFactory fallback using default configuration.")]
    public void CreateAggregatorFactory_DefaultOverload_CreatesWorkingFactory()
    {
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory();

        using IWeatherAggregator session = factory.Create("req-factory-01");
        Assert.AreEqual("req-factory-01", session.CorrelationId);
    }

    [TestMethod(DisplayName = "Logs session lifecycle events to the caller-supplied ILoggerFactory when provided.")]
    public void CreateAggregatorFactory_WithLoggerFactory_LogsSessionCreation()
    {
        var loggerFactory = new RecordingLoggerFactory();
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory(loggerFactory);

        using IWeatherAggregator session = factory.Create("req-logged-01");

        Assert.IsTrue(loggerFactory.Entries.Any(e => e.EventId.Id == 1000 && e.Message.Contains("req-logged-01")));
    }

    [TestMethod(DisplayName = "Throws ArgumentNullException when null configuration is passed to factory or validation.")]
    public void CreateAndValidate_NullConfiguration_ThrowsArgumentNullException()
    {
        IWsasCoreConfiguration nullConfig = null!;
        Assert.ThrowsExactly<ArgumentNullException>(() => WsasCoreFactory.CreateAggregatorFactory(nullConfig));
        Assert.ThrowsExactly<ArgumentNullException>(() => WsasCoreFactory.TryValidateConfiguration(nullConfig, out _));
    }

    [TestMethod(DisplayName = "Throws ArgumentException when CreateAggregatorFactory receives out-of-range configuration values.")]
    [DataRow(0, 100, 128, MidpointRounding.AwayFromZero, 1)]
    [DataRow(101, 100, 128, MidpointRounding.AwayFromZero, 1)]
    [DataRow(1, 0, 128, MidpointRounding.AwayFromZero, 1)]
    [DataRow(1, 10, 127, MidpointRounding.AwayFromZero, 1)]
    [DataRow(1, 10, 128, MidpointRounding.ToZero, 1)]
    [DataRow(1, 10, 128, MidpointRounding.AwayFromZero, 0)]
    public void CreateAggregatorFactory_InvalidConfiguration_ThrowsArgumentException(
        int initialCapacity,
        int maxUniqueStations,
        int maxLineBytes,
        MidpointRounding roundingMode,
        int flushBatchSize)
    {
        var invalid = new MutableTestCoreConfiguration
        {
            InitialCapacity = initialCapacity,
            MaxUniqueStations = maxUniqueStations,
            MaxLineBytes = maxLineBytes,
            RoundingMode = roundingMode,
            FlushBatchSize = flushBatchSize
        };

        Assert.ThrowsExactly<ArgumentException>(() => WsasCoreFactory.CreateAggregatorFactory(invalid));
    }

    [TestMethod(DisplayName = "Clones every IWsasCoreConfiguration property exactly once during creation and validation.")]
    public void CreateAndValidate_ReadsEachPropertyExactlyOnce()
    {
        var inner = new MutableTestCoreConfiguration();
        var countingCreate = new CountingConfiguration(inner);

        _ = WsasCoreFactory.CreateAggregatorFactory(countingCreate);

        Assert.AreEqual(1, countingCreate.InitialCapacityReads);
        Assert.AreEqual(1, countingCreate.MaxUniqueStationsReads);
        Assert.AreEqual(1, countingCreate.MaxLineBytesReads);
        Assert.AreEqual(1, countingCreate.RoundingModeReads);
        Assert.AreEqual(1, countingCreate.FlushBatchSizeReads);
        Assert.AreEqual(1, countingCreate.MaxRecordsReads);

        var countingValidate = new CountingConfiguration(inner);
        Assert.IsTrue(WsasCoreFactory.TryValidateConfiguration(countingValidate, out string? error));
        Assert.IsNull(error);
        Assert.AreEqual(1, countingValidate.InitialCapacityReads);
        Assert.AreEqual(1, countingValidate.MaxUniqueStationsReads);
        Assert.AreEqual(1, countingValidate.MaxLineBytesReads);
        Assert.AreEqual(1, countingValidate.RoundingModeReads);
        Assert.AreEqual(1, countingValidate.FlushBatchSizeReads);
        Assert.AreEqual(1, countingValidate.MaxRecordsReads);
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
            FlushBatchSize = 2
        };

        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory(dto);

        // Mutate the consumer DTO aggressively (including invalid capacity and different rounding/line limits).
        dto.InitialCapacity = 999;
        dto.MaxUniqueStations = 1;
        dto.MaxLineBytes = 128;
        dto.RoundingMode = MidpointRounding.ToEven;
        dto.FlushBatchSize = 0;

        await using IWeatherAggregator session = factory.Create("req-immutable");
        // First line is 137 bytes (> mutated 128, <= cloned 256) with a valid 100-byte station name.
        byte[] payload = Encoding.UTF8.GetBytes(
            $"{{\"stationName\":\"{new string('S', 100)}\",\"temperature\":-99.9}}\n" +
            "{\"stationName\":\"Half\",\"temperature\":0.0}\n" +
            "{\"stationName\":\"Half\",\"temperature\":0.1}\n");

        Assert.IsTrue((await session.PushAsync(new ReadOnlySequence<byte>(payload), isCompleted: true)).TryGetValue(out _));
        Assert.IsTrue((await session.CompleteAsync()).TryGetValue(out AggregationSummary summary));
        Assert.AreEqual(2, summary.UniqueStations);

        var pipe = new Pipe();
        Assert.IsTrue((await session.WriteResultsAsync(pipe.Writer)).TryGetValue(out _));
        await pipe.Writer.CompleteAsync();

        using var reader = new StreamReader(pipe.Reader.AsStream(), Encoding.UTF8);
        string[] lines = (await reader.ReadToEndAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.HasCount(2, lines);
        Assert.Contains("\"stationName\":\"Half\",\"min\":0.0,\"mean\":0.1,\"max\":0.1", lines[0]);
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
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory(new ThrowingLoggerFactory());

        await using IWeatherAggregator session = factory.Create("req-throwing-logger", enableMetrics: true);
        byte[] payload = "hamburg"u8.Length > 0
            ? "{\"stationName\":\"hamburg\",\"temperature\":12.0}\n"u8.ToArray()
            : [];

        Assert.IsTrue((await session.PushAsync(new ReadOnlySequence<byte>(payload), isCompleted: true)).TryGetValue(out _));
        Assert.IsTrue((await session.CompleteAsync()).TryGetValue(out AggregationSummary summary));
        Assert.AreEqual(new AggregationSummary(1, 1), summary);

        var pipe = new Pipe();
        Assert.IsTrue((await session.WriteResultsAsync(pipe.Writer)).TryGetValue(out _));
        await pipe.Writer.CompleteAsync();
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
