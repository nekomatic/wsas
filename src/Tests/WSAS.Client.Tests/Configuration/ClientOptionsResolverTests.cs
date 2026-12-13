using WSAS.Client.Cli;
using WSAS.Client.Configuration;
using WSAS.Client.Tests.Infrastructure;

namespace WSAS.Client.Tests.Configuration;

// Intentionally uses InMemoryClientFileSystem instead of the real OS filesystem to avoid leaving artifacts on disk
// that are not automatically torn down (unlike regular CI/build pipelines where the filesystem is ephemeral), and to
// keep config tests fast and isolated—even though real disk tests would additionally exercise OS path permissions and
// file-system error codes (covered by SystemClientFileSystem and end-to-end client runs).
[TestClass]
public sealed class ClientOptionsResolverTests
{
    private const string VirtualDir = "virtual-client-cfg";
    private readonly InMemoryClientFileSystem _fs = new();

    [TestMethod(DisplayName = "Resolves JSON config values with comments, trailing commas, k/m strings, and URL auto-pathing.")]
    public void TryResolve_ValidJsonConfigOnly_AppliesDefaultsAndAutoPath()
    {
        string configPath = WriteConfig(
            """
            {
              // Comments and trailing commas are permitted
              "url": "http://localhost:5000",
              "apiKey": "config-secret",
              "measurements": "25k",
              "seed": 7,
            }
            """);

        bool ok = ClientOptionsResolver.TryResolve(new ClientCliInput(ConfigPath: configPath), out ClientOptions? options, out IReadOnlyList<string> errors, _fs);

        Assert.IsTrue(ok, string.Join("; ", errors));
        Assert.IsNotNull(options);
        Assert.AreEqual("http://localhost:5000/api/weather/aggregate", options.EndpointUri.AbsoluteUri);
        Assert.AreEqual("config-secret", options.ApiKey);
        Assert.AreEqual(ClientOptions.DefaultApiKeyHeader, options.ApiKeyHeader);
        Assert.AreEqual(25_000L, options.Measurements);
        Assert.IsNull(options.OutputFilePath);
        Assert.AreEqual(ClientOptions.DefaultChunkBytes, options.ChunkBytes);
        Assert.AreEqual(7, options.Seed);
        Assert.AreEqual(Timeout.InfiniteTimeSpan, options.Timeout);
        Assert.IsFalse(options.Metrics);
        Assert.IsFalse(options.DisableMeasurementsCountCheck);
    }

    [TestMethod(DisplayName = "Overrides every JSON config property when explicitly provided via CLI arguments.")]
    public void TryResolve_CliOverridesJsonConfig_PrefersCliValues()
    {
        string configPath = WriteConfig(
            """
            {
              "url": "http://config-host:5000",
              "apiKey": "config-key",
              "apiKeyHeader": "X-Config-Key",
              "measurements": 1000,
              "outputFile": "from-config.jsonl",
              "chunkBytes": 4096,
              "seed": 11,
              "timeoutSeconds": 60
            }
            """);
        string overrideOutput = Path.Combine(VirtualDir, "cli-out.jsonl");
        var cli = new ClientCliInput(
            ConfigPath: configPath,
            Url: "http://cli-host:8081/custom/ingest",
            ApiKey: "cli-key",
            ApiKeyHeader: "X-Cli-Key",
            Measurements: "5m",
            OutputFile: overrideOutput,
            ChunkBytes: 16_384,
            Seed: 99,
            TimeoutSeconds: 0);

        bool ok = ClientOptionsResolver.TryResolve(cli, out ClientOptions? options, out IReadOnlyList<string> errors, _fs);

        Assert.IsTrue(ok, string.Join("; ", errors));
        Assert.IsNotNull(options);
        Assert.AreEqual("http://cli-host:8081/custom/ingest", options.EndpointUri.AbsoluteUri);
        Assert.AreEqual("cli-key", options.ApiKey);
        Assert.AreEqual("X-Cli-Key", options.ApiKeyHeader);
        Assert.AreEqual(5_000_000L, options.Measurements);
        Assert.AreEqual(Path.GetFullPath(overrideOutput), options.OutputFilePath);
        Assert.AreEqual(16_384, options.ChunkBytes);
        Assert.AreEqual(99, options.Seed);
        Assert.AreEqual(Timeout.InfiniteTimeSpan, options.Timeout);
    }

    [TestMethod(DisplayName = "Accepts integer measurements in JSON config and preserves explicit upper boundary 1000m.")]
    public void TryResolve_JsonIntegerAndMaxBoundary_Succeeds()
    {
        string configPath = WriteConfig(
            """
            {
              "url": "http://localhost:5000/api/weather/aggregate",
              "apiKey": "secret",
              "measurements": 1000000000
            }
            """);

        bool ok = ClientOptionsResolver.TryResolve(new ClientCliInput(ConfigPath: configPath), out ClientOptions? options, out _, _fs);
        Assert.IsTrue(ok);
        Assert.IsNotNull(options);
        Assert.AreEqual(1_000_000_000L, options.Measurements);

        bool shorthandMaxOk = ClientOptionsResolver.TryResolve(
            new ClientCliInput(ConfigPath: configPath, Measurements: "1000m"),
            out ClientOptions? shorthandOptions,
            out _,
            _fs);
        Assert.IsTrue(shorthandMaxOk);
        Assert.IsNotNull(shorthandOptions);
        Assert.AreEqual(1_000_000_000L, shorthandOptions.Measurements);
    }

    [TestMethod(DisplayName = "Rejects missing, malformed, non-object, unknown-property, and wrong-type JSON config files.")]
    [DataRow("{ invalid json")]
    [DataRow("[]")]
    [DataRow("null")]
    [DataRow("""{"url":"http://localhost:5000","unknownField":123}""")]
    [DataRow("""{"url":"http://localhost:5000","apiKey":"k","measurements":true}""")]
    [DataRow("""{"url":"http://localhost:5000","apiKey":"k","measurements":12.5}""")]
    [DataRow("""{"url":"http://localhost:5000","apiKey":"k","chunkBytes":"not-an-int"}""")]
    public void TryResolve_InvalidJsonConfigContent_ReturnsFalseWithError(string jsonContent)
    {
        string configPath = WriteConfig(jsonContent);

        bool ok = ClientOptionsResolver.TryResolve(new ClientCliInput(ConfigPath: configPath), out _, out IReadOnlyList<string> errors, _fs);

        Assert.IsFalse(ok);
        Assert.IsNotEmpty(errors);
    }

    [TestMethod(DisplayName = "Rejects a nonexistent configuration file path.")]
    public void TryResolve_MissingConfigFile_ReturnsFalse()
    {
        string missingPath = Path.Combine(VirtualDir, "does-not-exist.json");

        bool ok = ClientOptionsResolver.TryResolve(new ClientCliInput(ConfigPath: missingPath), out _, out IReadOnlyList<string> errors, _fs);

        Assert.IsFalse(ok);
        Assert.IsNotEmpty(errors);
    }

    [TestMethod(DisplayName = "Rejects missing required fields and out-of-bounds parameter values.")]
    [DataRow(null, "k", "X-Api-Key", "10", null, 65536, 0)]
    [DataRow("ftp://localhost:5000", "k", "X-Api-Key", "10", null, 65536, 0)]
    [DataRow("https://localhost:5000", "k", "X-Api-Key", "10", null, 65536, 0)]
    [DataRow("http://localhost:5000", "", "X-Api-Key", "10", null, 65536, 0)]
    [DataRow("http://localhost:5000", "bad\r\nkey", "X-Api-Key", "10", null, 65536, 0)]
    [DataRow("http://localhost:5000", "k", "Bad Header", "10", null, 65536, 0)]
    [DataRow("http://localhost:5000", "k", "X-Api-Key", "0k", null, 65536, 0)]
    [DataRow("http://localhost:5000", "k", "X-Api-Key", "-5m", null, 65536, 0)]
    [DataRow("http://localhost:5000", "k", "X-Api-Key", "1001m", null, 65536, 0)]
    [DataRow("http://localhost:5000", "k", "X-Api-Key", "10", "", 65536, 0)]
    [DataRow("http://localhost:5000", "k", "X-Api-Key", "10", null, 511, 0)]
    [DataRow("http://localhost:5000", "k", "X-Api-Key", "10", null, 4_194_305, 0)]
    [DataRow("http://localhost:5000", "k", "X-Api-Key", "10", null, 65536, -1)]
    [DataRow("http://localhost:5000", "k", "X-Api-Key", "10", null, 65536, 86_401)]
    public void TryResolve_OutOfBoundsOrInvalidOptions_ReturnsValidationErrors(
        string? url,
        string? apiKey,
        string? apiKeyHeader,
        string? measurements,
        string? outputFile,
        int chunkBytes,
        int timeoutSeconds)
    {
        var cli = new ClientCliInput(
            Url: url,
            ApiKey: apiKey,
            ApiKeyHeader: apiKeyHeader,
            Measurements: measurements,
            OutputFile: outputFile,
            ChunkBytes: chunkBytes,
            TimeoutSeconds: timeoutSeconds);

        bool ok = ClientOptionsResolver.TryResolve(cli, out _, out IReadOnlyList<string> errors, _fs);

        Assert.IsFalse(ok);
        Assert.IsNotEmpty(errors);
    }

    [TestMethod(DisplayName = "Rejects an output file path that points to an existing directory.")]
    public void TryResolve_OutputPathIsExistingDirectory_ReturnsValidationError()
    {
        _fs.AddDirectory(VirtualDir);
        var cli = new ClientCliInput(
            Url: "http://localhost:5000",
            ApiKey: "secret",
            Measurements: "100",
            OutputFile: VirtualDir);

        bool ok = ClientOptionsResolver.TryResolve(cli, out _, out IReadOnlyList<string> errors, _fs);

        Assert.IsFalse(ok);
        Assert.IsNotEmpty(errors);
    }

    [TestMethod(DisplayName = "Resolves metrics endpoint path from JSON metrics setting and CLI --metrics overrides.")]
    public void TryResolve_MetricsPrecedenceAndUrlResolution_AppliesExpectedEndpoint()
    {
        string defaultMetricsConfig = WriteConfig(
            """
            {
              "url": "http://localhost:5000",
              "apiKey": "secret",
              "measurements": "100k",
              "metrics": false
            }
            """);

        Assert.IsTrue(ClientOptionsResolver.TryResolve(
            new ClientCliInput(ConfigPath: defaultMetricsConfig, Metrics: true),
            out ClientOptions? promoted,
            out IReadOnlyList<string> promotedErrors,
            _fs), string.Join("; ", promotedErrors));
        Assert.IsNotNull(promoted);
        Assert.IsTrue(promoted.Metrics);
        Assert.AreEqual("http://localhost:5000/api/weather/aggregate/metrics", promoted.EndpointUri.AbsoluteUri);

        string enabledMetricsConfig = WriteConfig(
            """
            {
              "url": "http://localhost:5000/api/weather/aggregate",
              "apiKey": "secret",
              "measurements": "100k",
              "metrics": true
            }
            """);

        Assert.IsTrue(ClientOptionsResolver.TryResolve(
            new ClientCliInput(ConfigPath: enabledMetricsConfig),
            out ClientOptions? fromJson,
            out IReadOnlyList<string> jsonErrors,
            _fs), string.Join("; ", jsonErrors));
        Assert.IsNotNull(fromJson);
        Assert.IsTrue(fromJson.Metrics);
        Assert.AreEqual("http://localhost:5000/api/weather/aggregate/metrics", fromJson.EndpointUri.AbsoluteUri);

        Assert.IsTrue(ClientOptionsResolver.TryResolve(
            new ClientCliInput(ConfigPath: enabledMetricsConfig, Metrics: false),
            out ClientOptions? overriddenFalse,
            out IReadOnlyList<string> overrideErrors,
            _fs), string.Join("; ", overrideErrors));
        Assert.IsNotNull(overriddenFalse);
        Assert.IsFalse(overriddenFalse.Metrics);
        Assert.AreEqual("http://localhost:5000/api/weather/aggregate", overriddenFalse.EndpointUri.AbsoluteUri);
    }

    [TestMethod(DisplayName = "Enforces 1..1000m by default, allows 0 and >1000m when disableMeasurementsCountCheck is true, and always rejects negative values.")]
    public void TryResolve_DisableMeasurementsCountCheck_ControlsUpperAndLowerBoundsButRejectsNegative()
    {
        // Default (false) rejects 0 and 2000m.
        Assert.IsFalse(ClientOptionsResolver.TryResolve(
            new ClientCliInput(Url: "http://localhost:5000", ApiKey: "secret", Measurements: "0"),
            out _,
            out _,
            _fs));
        Assert.IsFalse(ClientOptionsResolver.TryResolve(
            new ClientCliInput(Url: "http://localhost:5000", ApiKey: "secret", Measurements: "2000m"),
            out _,
            out _,
            _fs));

        // JSON config disableMeasurementsCountCheck=true allows both 0 and 2000m.
        string configAllowBounds = WriteConfig(
            """
            {
              "url": "http://localhost:5000",
              "apiKey": "secret",
              "measurements": "2000m",
              "disableMeasurementsCountCheck": true
            }
            """);

        Assert.IsTrue(ClientOptionsResolver.TryResolve(
            new ClientCliInput(ConfigPath: configAllowBounds),
            out ClientOptions? overMaxOptions,
            out IReadOnlyList<string> overMaxErrors,
            _fs), string.Join("; ", overMaxErrors));
        Assert.IsNotNull(overMaxOptions);
        Assert.IsTrue(overMaxOptions.DisableMeasurementsCountCheck);
        Assert.AreEqual(2_000_000_000L, overMaxOptions.Measurements);

        Assert.IsTrue(ClientOptionsResolver.TryResolve(
            new ClientCliInput(ConfigPath: configAllowBounds, Measurements: "0"),
            out ClientOptions? zeroOptions,
            out IReadOnlyList<string> zeroErrors,
            _fs), string.Join("; ", zeroErrors));
        Assert.IsNotNull(zeroOptions);
        Assert.AreEqual(0L, zeroOptions.Measurements);

        // CLI --disable-measurements-count-check=false overrides JSON true back to strict [1..1000m].
        Assert.IsFalse(ClientOptionsResolver.TryResolve(
            new ClientCliInput(ConfigPath: configAllowBounds, DisableMeasurementsCountCheck: false),
            out _,
            out _,
            _fs));

        // Negative values remain rejected even when disableMeasurementsCountCheck=true.
        Assert.IsFalse(ClientOptionsResolver.TryResolve(
            new ClientCliInput(ConfigPath: configAllowBounds, Measurements: "-1"),
            out _,
            out IReadOnlyList<string> negErrors,
            _fs));
        Assert.IsNotEmpty(negErrors);

        Assert.IsFalse(ClientOptionsResolver.TryResolve(
            new ClientCliInput(ConfigPath: configAllowBounds, Measurements: "-5m"),
            out _,
            out _,
            _fs));
    }

    private string WriteConfig(string json)
    {
        string path = Path.Combine(VirtualDir, $"{Guid.NewGuid():N}.json");
        _fs.WriteAllText(path, json);
        return path;
    }
}
