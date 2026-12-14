using System.CommandLine;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;

namespace Subcore.Cli.Commands;

internal static class UninstallCommand
{
    private static readonly Option<bool> Purge = new("--purge")
    {
        Description = "Also delete Subcore's own config file (~/.config/subcore/config.json).",
    };

    public static Command Create()
    {
        var command = new Command("uninstall", "Remove Subcore plugins and MCP registrations from AI hosts.");
        command.Options.Add(Purge);
        command.SetAction(Run);
        return command;
    }

    private static int Run(ParseResult args)
    {
        var host = HostEnvironment.Current;
        var config = GlobalOptions.Config();
        var purge = args.GetValue(Purge);
        var entries = HostUninstaller.UninstallAll(host, config, purge);

        var hasManual = entries.Any(e => e.Status == UninstallStatus.Manual);
        var exitCode = hasManual ? ExitCodes.Failure : ExitCodes.Success;
        var text = string.Join('\n', entries.Select(FormatLine));

        return Reporter.For(args).Finish(
            text,
            new
            {
                Purge = purge,
                Entries = entries.Select(e => new
                {
                    e.Target,
                    e.Path,
                    Status = Snake(e.Status),
                    Backup = e.BackupPath,
                    e.Detail,
                }),
            },
            exitCode,
            hasManual ? "One or more hosts require manual removal." : null);
    }

    private static string FormatLine(UninstallEntry e) => e.Status switch
    {
        UninstallStatus.Removed => $"{e.Target,-20}removed ({e.Path})"
            + (e.BackupPath is null ? string.Empty : $", backup: {e.BackupPath}")
            + (e.Detail is null ? string.Empty : $" — {e.Detail}"),
        UninstallStatus.NotInstalled => $"{e.Target,-20}not installed ({e.Path})",
        UninstallStatus.Manual => $"{e.Target,-20}manual ({e.Path})"
            + (e.Detail is null ? string.Empty : $" — {e.Detail}"),
        _ => $"{e.Target,-20}{e.Status} ({e.Path})",
    };

    private static string Snake(UninstallStatus status) => status switch
    {
        UninstallStatus.Removed => "removed",
        UninstallStatus.NotInstalled => "not_installed",
        UninstallStatus.Manual => "manual",
        _ => status.ToString().ToLowerInvariant(),
    };
}
