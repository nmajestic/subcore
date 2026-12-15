using System.CommandLine;
using System.CommandLine.Invocation;
using Subcore.Cli;
using Subcore.Cli.Commands;
using Subcore.Core.Patching;

if (args.Length == 1 && args[0] == TranspilerDryRunWorker.InternalFlag)
    return TranspilerDryRunWorker.RunFromStdin();

var root = new RootCommand("Development kit for RimWorld 1.7 mods on Linux.");
GlobalOptions.AddTo(root);
ModCommands.AddTo(root);
root.Subcommands.Add(LogCommand.Create());
root.Subcommands.Add(StopCommand.Create());
root.Subcommands.Add(ConfigCommand.Create());
root.Subcommands.Add(InstallCommand.Create());
root.Subcommands.Add(UpdateCommand.Create());
root.Subcommands.Add(UninstallCommand.Create());
root.Subcommands.Add(DoctorCommand.Create());
root.Subcommands.Add(IndexCommand.Create());
root.Subcommands.Add(SrcCommand.Create());
root.Subcommands.Add(DefCommand.Create());
root.Subcommands.Add(PatchCommand.Create());
root.Subcommands.Add(HarmonyCommand.Create());
root.Subcommands.Add(LinkCommand.Create());
root.Subcommands.Add(ScenarioCommand.Create());
root.Subcommands.Add(CaptureCommand.Create());
root.Subcommands.Add(DiffCommand.Create());
root.Subcommands.Add(NewCommand.Create());
root.Subcommands.Add(AdoptCommand.Create());
root.Subcommands.Add(LintCommand.Create());
root.Subcommands.Add(CompatCommand.Create());
root.Subcommands.Add(DocsCommand.Create());
root.Subcommands.Add(PublishCommand.Create());
root.Subcommands.Add(AgentsCommand.Create());
root.Subcommands.Add(SaveCommand.Create());

var command = root.Parse(args);
try
{
    // Without --json, System.CommandLine shows the errors along with the command's help.
    if (command.Action is ParseErrorAction && GlobalOptions.WantsJson(command))
        return Reporter.For(command).Error(string.Join(" ", command.Errors.Select(error => error.Message)));
    return command.Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
}
catch (Exception e) when (Reporter.IsExpected(e))
{
    return Reporter.For(command).Error(e.Message);
}
