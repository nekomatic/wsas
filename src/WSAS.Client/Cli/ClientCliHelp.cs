using System.Reflection;

namespace WSAS.Client.Cli;

internal static class ClientCliHelp
{
    public static string GetUsageText() =>
        """
        Usage:
          WSASClient [options]

        Options:
          -c, --config <file>             Path to JSON configuration file. CLI options override JSON values.
          -u, --url <uri>                 Service base URL (auto-appends /api/weather/aggregate or .../metrics) or full endpoint URL.
          -k, --api-key, --token <value>  API key / token sent in the authentication header.
          -n, --measurements, --count <N> Number of JSONL measurements (1..1,000,000,000; raw int or <int>k / <int>m).
          -o, --output <file>             Optional output file path to save returned JSONL results in addition to stdout.
          --metrics[=true|false]          Target POST /api/weather/aggregate/metrics to collect and return timing metrics. [default: false]
          --disable-measurements-count-check[=true|false]
                                          Disable client lower (1) and upper (1000m) bounds checks (still rejects < 0). [default: false]
          --api-key-header <name>         HTTP header name for the API key. [default: X-Api-Key]
          -b, --chunk-bytes <bytes>       Reusable streaming upload buffer size in bytes (512..4,194,304). [default: 65536]
          --seed <int>                    Optional 32-bit PRNG seed for deterministic measurement generation.
          --timeout-seconds <seconds>     HTTP request timeout in seconds (0 = infinite, max 86400). [default: 0]
          -?, -h, --help                  Show help and usage information.
          --version                       Show version information.
        """;

    public static string GetVersionText()
    {
        Assembly assembly = typeof(ClientCliHelp).Assembly;
        string? infoVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            int plusIndex = infoVersion.IndexOf('+');
            return plusIndex > 0 ? infoVersion[..plusIndex] : infoVersion;
        }

        return assembly.GetName().Version?.ToString() ?? "1.0.0";
    }
}
