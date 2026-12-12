using System.Diagnostics.CodeAnalysis;
using WSAS.Client.Cli;

namespace WSAS.Client.Tests.Cli;

[TestClass]
[SuppressMessage("ReSharper", "UseCollectionExpression")]
public sealed class ClientCliParserTests
{
    [TestMethod(DisplayName = "Parses all options across short, long, and equals syntax.")]
    public void Parse_AllOptionsShortLongAndEquals_PopulatesInputCleanly()
    {
        string[] args =
        [
            "--config=client.json",
            "-u", "http://localhost:5000",
            "--token", "secret-token",
            "--api-key-header=X-Custom-Key",
            "--count=25m",
            "-o", "out.jsonl",
            "-b", "32768",
            "--seed=42",
            "--timeout-seconds", "120"
        ];

        ClientCliParseResult result = ClientCliParser.Parse(args);

        Assert.IsTrue(result.IsSuccess);
        Assert.IsFalse(result.ShowHelp);
        Assert.IsFalse(result.ShowVersion);
        Assert.AreEqual("client.json", result.Input.ConfigPath);
        Assert.AreEqual("http://localhost:5000", result.Input.Url);
        Assert.AreEqual("secret-token", result.Input.ApiKey);
        Assert.AreEqual("X-Custom-Key", result.Input.ApiKeyHeader);
        Assert.AreEqual("25m", result.Input.Measurements);
        Assert.AreEqual("out.jsonl", result.Input.OutputFile);
        Assert.AreEqual(32768, result.Input.ChunkBytes);
        Assert.AreEqual(42, result.Input.Seed);
        Assert.AreEqual(120, result.Input.TimeoutSeconds);
    }

    [TestMethod(DisplayName = "Recognizes help and version switches without requiring other options.")]
    [DataRow("--help", true, false)]
    [DataRow("-h", true, false)]
    [DataRow("-?", true, false)]
    [DataRow("--version", false, true)]
    public void Parse_HelpAndVersionFlags_SetExpectedFlags(string flag, bool expectHelp, bool expectVersion)
    {
        ClientCliParseResult result = ClientCliParser.Parse([flag]);

        Assert.IsTrue(result.IsSuccess);
        Assert.AreEqual(expectHelp, result.ShowHelp);
        Assert.AreEqual(expectVersion, result.ShowVersion);
    }

    [TestMethod(DisplayName = "Leaves omitted options null so JSON configuration values are not overridden.")]
    public void Parse_SubsetOfOptions_LeavesUnsetFieldsNull()
    {
        ClientCliParseResult result = ClientCliParser.Parse(["-n", "10k"]);

        Assert.IsTrue(result.IsSuccess);
        Assert.AreEqual("10k", result.Input.Measurements);
        Assert.IsNull(result.Input.ConfigPath);
        Assert.IsNull(result.Input.Url);
        Assert.IsNull(result.Input.ApiKey);
        Assert.IsNull(result.Input.ApiKeyHeader);
        Assert.IsNull(result.Input.OutputFile);
        Assert.IsNull(result.Input.ChunkBytes);
        Assert.IsNull(result.Input.Seed);
        Assert.IsNull(result.Input.TimeoutSeconds);
    }

    [TestMethod(DisplayName = "Rejects unknown switches, missing values, positional args, duplicate aliases, and invalid integers.")]
    [DataRow(new[] { "--unknown", "1" })]
    [DataRow(new[] { "--url" })]
    [DataRow(new[] { "positional.json" })]
    [DataRow(new[] { "--api-key", "one", "--token", "two" })]
    [DataRow(new[] { "-n", "10", "--count", "20" })]
    [DataRow(new[] { "--chunk-bytes", "abc" })]
    [DataRow(new[] { "--seed", "12.5" })]
    [DataRow(new[] { "--timeout-seconds", "10s" })]
    public void Parse_InvalidArguments_ReturnsErrors(string[] args)
    {
        ClientCliParseResult result = ClientCliParser.Parse(args);

        Assert.IsFalse(result.IsSuccess);
        Assert.IsNotEmpty(result.Errors);
    }
}
