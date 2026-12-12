using System.Diagnostics.CodeAnalysis;
using System.Text;
using WSAS.Client.Cli;
using WSAS.Client.Configuration;
using WSAS.Client.Http;

namespace WSAS.Client;

[SuppressMessage("ReSharper", "MethodHasAsyncOverload")]
internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        ClientCliParseResult parseResult = ClientCliParser.Parse(args);
        if (!parseResult.IsSuccess)
        {
            WriteErrors(Console.Error, parseResult.Errors);
            Console.Error.WriteLine("Run with '--help' for usage information.");
            return ExitCodes.ConfigurationError;
        }

        if (parseResult.ShowHelp)
        {
            Console.Out.WriteLine(ClientCliHelp.GetUsageText());
            return ExitCodes.Success;
        }

        if (parseResult.ShowVersion)
        {
            Console.Out.WriteLine(ClientCliHelp.GetVersionText());
            return ExitCodes.Success;
        }

        if (!ClientOptionsResolver.TryResolve(parseResult.Input, out ClientOptions? options, out IReadOnlyList<string> errors))
        {
            WriteErrors(Console.Error, errors);
            return ExitCodes.ConfigurationError;
        }

        using var shutdown = new GracefulShutdownScope(Console.Error);
        int exitCode = await WeatherClientRunner
            .RunAsync(options!, Console.Out, Console.Error, shutdown.Token)
            .ConfigureAwait(false);

        return shutdown.IsCancellationRequested ? ExitCodes.Canceled : exitCode;
    }

    private static void WriteErrors(TextWriter stderr, IReadOnlyList<string> errors)
    {
        foreach (string error in errors)
        {
            stderr.WriteLine($"Error: {error}");
        }
    }
}
