using System.CommandLine;
using WSAS.Core.StressTests.Execution;

namespace WSAS.Core.StressTests.Cli;

internal static class StressCliCommandFactory
{
    private const int DefaultSessions = 1;
    private const long DefaultItems = 1_000_000;
    private const int DefaultConcurrency = 1;
    private const int DefaultChunkBytes = 65_536;
    private const int MinChunkBytes = 512;

    public static RootCommand BuildRootCommand()
    {
        Option<string?> stationsFileOption = new("--stations-file", "-f")
        {
            Description = "Optional path to an external UTF-8 stations file. Omit to use the baked-in stations.txt dataset.",
        };
        stationsFileOption.Validators.Add(result =>
        {
            string? path = result.GetValueOrDefault<string?>();
            if (path is null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                result.AddError("--stations-file must be a non-empty file path when specified.");
            }
            else if (!File.Exists(path))
            {
                result.AddError($"Stations file does not exist: '{path}'.");
            }
        });

        Option<int> rawStationsOption = new("--raw-stations", "-r")
        {
            Description = "Number of raw station entries to randomly select per session from the stations dataset.",
            Required = true,
        };
        rawStationsOption.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int>() < 1)
            {
                result.AddError("--raw-stations must be >= 1.");
            }
        });

        Option<int> sessionsOption = new("--sessions", "-s")
        {
            Description = "Number of IWeatherAggregator sessions to execute.",
            DefaultValueFactory = static _ => DefaultSessions,
        };
        sessionsOption.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int>() < 1)
            {
                result.AddError("--sessions must be >= 1.");
            }
        });

        Option<long> itemsOption = new("--items", "-n")
        {
            Description = "Number of randomized JSONL measurement items to stream per session.",
            DefaultValueFactory = static _ => DefaultItems,
        };
        itemsOption.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<long>() < 1)
            {
                result.AddError("--items must be >= 1.");
            }
        });

        Option<int> concurrencyOption = new("--concurrency", "-c")
        {
            Description = "Maximum number of sessions executed concurrently.",
            DefaultValueFactory = static _ => DefaultConcurrency,
        };
        concurrencyOption.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int>() < 1)
            {
                result.AddError("--concurrency must be >= 1.");
            }
        });

        Option<int> chunkBytesOption = new("--chunk-bytes", "-b")
        {
            Description = "Reusable chunk buffer size in bytes for streaming into PushAsync.",
            DefaultValueFactory = static _ => DefaultChunkBytes,
        };
        chunkBytesOption.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int>() < MinChunkBytes)
            {
                result.AddError($"--chunk-bytes must be >= {MinChunkBytes}.");
            }
        });

        Option<int?> seedOption = new("--seed")
        {
            Description = "Optional PRNG seed for reproducible runs. Omit for randomized seeding.",
        };

        Option<bool> printResultsOption = new("--print-results", "-p")
        {
            Description = "Print the sorted JSONL station results (stationName, min, mean, max) after each session summary.",
            DefaultValueFactory = static _ => true,
        };

        RootCommand rootCommand = new("Standalone WSAS.Core streaming aggregation stress runner.")
        {
            stationsFileOption,
            rawStationsOption,
            sessionsOption,
            itemsOption,
            concurrencyOption,
            chunkBytesOption,
            seedOption,
            printResultsOption,
        };

        rootCommand.SetAction(async (parseResult, cancellationToken) =>
        {
            StressRunOptions options = new(
                StationsFile: parseResult.GetValue(stationsFileOption),
                RawStations: parseResult.GetRequiredValue(rawStationsOption),
                Sessions: parseResult.GetValue(sessionsOption),
                Items: parseResult.GetValue(itemsOption),
                Concurrency: parseResult.GetValue(concurrencyOption),
                ChunkBytes: parseResult.GetValue(chunkBytesOption),
                Seed: parseResult.GetValue(seedOption),
                PrintResults: parseResult.GetValue(printResultsOption));

            SessionStressRunner runner = new();
            return await runner.RunAsync(options, cancellationToken).ConfigureAwait(false);
        });

        return rootCommand;
    }
}
