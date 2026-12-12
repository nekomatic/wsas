using System.CommandLine;
using System.Text;
using WSAS.Core.StressTests.Cli;

Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

RootCommand rootCommand = StressCliCommandFactory.BuildRootCommand();
return await rootCommand.Parse(args).InvokeAsync().ConfigureAwait(false);
