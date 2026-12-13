using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace WSAS.Client.Cli;

internal static class ClientCliParser
{
    private enum OptionKind
    {
        Config,
        Url,
        ApiKey,
        ApiKeyHeader,
        Measurements,
        OutputFile,
        ChunkBytes,
        Seed,
        TimeoutSeconds,
        Metrics,
        DisableMeasurementsCountCheck
    }

    public static ClientCliParseResult Parse(string[] args)
    {
        bool showHelp = false;
        bool showVersion = false;
        var seen = new HashSet<OptionKind>();
        var errors = new List<string>();
        ClientCliInput input = new();

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (!arg.StartsWith('-'))
            {
                errors.Add($"Unexpected positional argument '{arg}'.");
                continue;
            }

            (string name, string? inlineValue) = SplitOptionToken(arg);
            if (name is "-?" or "-h" or "--help")
            {
                if (inlineValue is not null)
                    errors.Add($"Option '{name}' does not take a value.");
                showHelp = true;
                continue;
            }

            if (name == "--version")
            {
                if (inlineValue is not null)
                    errors.Add($"Option '{name}' does not take a value.");
                showVersion = true;
                continue;
            }

            if (!TryMapOption(name, out OptionKind kind))
            {
                errors.Add($"Unknown option '{name}'.");
                continue;
            }

            if (!seen.Add(kind))
            {
                errors.Add($"Duplicate option '{name}'. Specify each option at most once on the command line.");
                if (!IsBooleanFlagOption(kind) && inlineValue is null && i + 1 < args.Length)
                    i++;
                continue;
            }

            if (IsBooleanFlagOption(kind))
            {
                if (TryParseBooleanFlag(name, inlineValue, errors, out bool flagValue))
                {
                    input = kind switch
                    {
                        OptionKind.Metrics => input with { Metrics = flagValue },
                        OptionKind.DisableMeasurementsCountCheck => input with { DisableMeasurementsCountCheck = flagValue },
                        _ => input
                    };
                }

                continue;
            }

            if (!TryConsumeValue(args, ref i, name, inlineValue, errors, out string? rawValue))
                continue;

            input = ApplyOption(input, kind, name, rawValue, errors);
        }

        return new ClientCliParseResult(showHelp, showVersion, input, errors);
    }

    private static (string Name, string? InlineValue) SplitOptionToken(string arg)
    {
        int eqIndex = arg.IndexOf('=');
        return eqIndex > 0 ? (arg[..eqIndex], arg[(eqIndex + 1)..]) : (arg, null);
    }

    private static bool TryMapOption(string name, out OptionKind kind)
    {
        switch (name)
        {
            case "-c":
            case "--config":
                kind = OptionKind.Config;
                return true;
            case "-u":
            case "--url":
                kind = OptionKind.Url;
                return true;
            case "-k":
            case "--api-key":
            case "--token":
                kind = OptionKind.ApiKey;
                return true;
            case "--api-key-header":
                kind = OptionKind.ApiKeyHeader;
                return true;
            case "-n":
            case "--measurements":
            case "--count":
                kind = OptionKind.Measurements;
                return true;
            case "-o":
            case "--output":
                kind = OptionKind.OutputFile;
                return true;
            case "-b":
            case "--chunk-bytes":
                kind = OptionKind.ChunkBytes;
                return true;
            case "--seed":
                kind = OptionKind.Seed;
                return true;
            case "--timeout-seconds":
                kind = OptionKind.TimeoutSeconds;
                return true;
            case "--metrics":
                kind = OptionKind.Metrics;
                return true;
            case "--disable-measurements-count-check":
                kind = OptionKind.DisableMeasurementsCountCheck;
                return true;
            default:
                kind = default;
                return false;
        }
    }

    private static bool TryConsumeValue(
        string[] args,
        ref int index,
        string optionName,
        string? inlineValue,
        List<string> errors,
        [MaybeNullWhen(false)] out string value)
    {
        if (inlineValue is not null)
        {
            value = inlineValue;
            return true;
        }

        if (index + 1 >= args.Length)
        {
            errors.Add($"Missing value for option '{optionName}'.");
            value = null!;
            return false;
        }

        index++;
        value = args[index];
        return true;
    }

    private static ClientCliInput ApplyOption(
        ClientCliInput input,
        OptionKind kind,
        string optionName,
        string rawValue,
        List<string> errors) => kind switch
    {
        OptionKind.Config => input with { ConfigPath = rawValue },
        OptionKind.Url => input with { Url = rawValue },
        OptionKind.ApiKey => input with { ApiKey = rawValue },
        OptionKind.ApiKeyHeader => input with { ApiKeyHeader = rawValue },
        OptionKind.Measurements => input with { Measurements = rawValue },
        OptionKind.OutputFile => input with { OutputFile = rawValue },
        OptionKind.ChunkBytes => TryParseInt(optionName, rawValue, errors, out int cb) ? input with { ChunkBytes = cb } : input,
        OptionKind.Seed => TryParseInt(optionName, rawValue, errors, out int seed) ? input with { Seed = seed } : input,
        OptionKind.TimeoutSeconds => TryParseInt(optionName, rawValue, errors, out int ts) ? input with { TimeoutSeconds = ts } : input,
        _ => input
    };

    private static bool TryParseInt(string optionName, string rawValue, List<string> errors, out int parsed)
    {
        if (int.TryParse(rawValue, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out parsed))
            return true;

        errors.Add($"Option '{optionName}' expects a 32-bit integer value, got '{rawValue}'.");
        return false;
    }

    private static bool IsBooleanFlagOption(OptionKind kind) =>
        kind is OptionKind.Metrics or OptionKind.DisableMeasurementsCountCheck;

    private static bool TryParseBooleanFlag(string optionName, string? inlineValue, List<string> errors, out bool value)
    {
        if (inlineValue is null)
        {
            value = true;
            return true;
        }

        if (bool.TryParse(inlineValue, out value))
            return true;

        errors.Add($"Option '{optionName}' expects a boolean value ('true' or 'false'), got '{inlineValue}'.");
        return false;
    }
}
