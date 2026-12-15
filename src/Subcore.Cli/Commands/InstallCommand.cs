using System.CommandLine;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;

namespace Subcore.Cli.Commands;

internal static class InstallCommand
{
    private static readonly Option<bool> PrintMcpJson = new("--print-mcp-json")
    {
        Description = "Print a generic MCP server JSON snippet to stdout without modifying any host configs.",
    };

    public static Command Create()
    {
        var command = new Command("install", "Register Subcore plugins and MCP servers with detected AI hosts.");
        command.Options.Add(PrintMcpJson);
        command.SetAction(Run);
        return command;
    }

    private static int Run(ParseResult args)
    {
        var host = HostEnvironment.Current;
        var config = GlobalOptions.Config();
        var mcp = McpServerLocator.Resolve(host, config);

        if (args.GetValue(PrintMcpJson))
        {
            Console.Write(PluginBundle.GenericMcpJson(mcp));
            return ExitCodes.Success;
        }

        var results = HostInstaller.InstallAll(host, config, mcp);

        var hasManual = results.Any(r => r.Status == InstallStatus.Manual);
        var exitCode = hasManual ? ExitCodes.Failure : ExitCodes.Success;
        var text = string.Join('\n', results.Select(FormatLine));

        return Reporter.For(args).Finish(
            text,
            new
            {
                McpServer = new { mcp.Command, mcp.Args },
                Hosts = results.Select(r => new
                {
                    r.Id,
                    Name = r.DisplayName,
                    r.Found,
                    InstallMethod = Snake(r.InstallMethod),
                    Status = Snake(r.Status),
                    r.Path,
                    Backup = r.BackupPath,
                    r.Detail,
                }),
            },
            exitCode,
            hasManual ? "One or more hosts require a manual configuration step." : null);
    }

    private static string FormatLine(HostInstallResult r) => r.Status switch
    {
        InstallStatus.Installed => $"{r.Id,-17}installed ({r.Path})"
            + (r.BackupPath is null ? string.Empty : $", backup: {r.BackupPath}")
            + (r.Detail is null ? string.Empty : $" — {r.Detail}"),
        InstallStatus.UpToDate => $"{r.Id,-17}already up to date ({r.Path})",
        InstallStatus.Skipped => $"{r.Id,-17}skipped (not found)",
        InstallStatus.Manual => $"{r.Id,-17}manual step needed: {r.Detail}",
        _ => $"{r.Id,-17}{r.Status}",
    };

    private static string Snake(InstallMethod method) => method switch
    {
        InstallMethod.Unknown => "unknown",
        InstallMethod.Official => "official",
        InstallMethod.Aur => "aur",
        InstallMethod.AppImage => "appimage",
        InstallMethod.Tarball => "tarball",
        _ => method.ToString().ToLowerInvariant(),
    };

    private static string Snake(InstallStatus status) => status switch
    {
        InstallStatus.Installed => "installed",
        InstallStatus.UpToDate => "up_to_date",
        InstallStatus.Skipped => "skipped",
        InstallStatus.Manual => "manual",
        _ => status.ToString().ToLowerInvariant(),
    };
}
