using System.CommandLine;
using WSAS.Core.StressTests.Cli;

RootCommand rootCommand = StressCliCommandFactory.BuildRootCommand();
return await rootCommand.Parse(args).InvokeAsync().ConfigureAwait(false);
