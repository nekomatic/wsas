namespace WSAS.Client.Cli;

internal sealed record ClientCliParseResult(
    bool ShowHelp,
    bool ShowVersion,
    ClientCliInput Input,
    IReadOnlyList<string> Errors)
{
    public bool IsSuccess => Errors.Count == 0;
}