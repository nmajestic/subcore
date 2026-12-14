using System.CommandLine;
using Subcore.Cli;
using Subcore.Cli.Commands;
using Subcore.Core;

var root = new RootCommand("Development kit for RimWorld 1.7 mods on Linux.");
GlobalOptions.AddTo(root);
ModCommands.AddTo(root);
root.Subcommands.Add(ConfigCommand.Create());

try
{
    return root.Parse(args).Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
}
catch (SubcoreException e)
{
    Console.Error.WriteLine($"error: {e.Message}");
    return 1;
}
