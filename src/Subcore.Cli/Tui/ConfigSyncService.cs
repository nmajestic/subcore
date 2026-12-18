using Subcore.Core.Configuration;
using Subcore.Core.Hosts;
using Subcore.Core.Scaffold;

namespace Subcore.Cli.Tui;

internal sealed record ModSyncResult(bool Skipped, string ModDir, AgentsActionResult? Agents);

internal sealed record GlobalSyncResult(
    IReadOnlyList<HostInstallResult> Hosts,
    int Installed,
    int UpToDate,
    int Skipped,
    int Manual);

internal static class ConfigSyncService
{
    public static ModSyncResult SyncMod(string? modDir, SubcoreConfig global)
    {
        if (string.IsNullOrWhiteSpace(modDir) || !File.Exists(Path.Combine(modDir, "About", "About.xml")))
            return new ModSyncResult(Skipped: true, ModDir: modDir ?? string.Empty, Agents: null);

        var agentsPath = Path.Combine(modDir, "AGENTS.md");
        var mode = AgentsFileGenerator.DetectExistingMode(agentsPath);
        var result = AgentsFileGenerator.Sync(new AgentsRequest(
            modDir,
            Mode: mode,
            Shims: [],
            GlobalModels: global.Models));
        return new ModSyncResult(Skipped: false, ModDir: modDir, Agents: result);
    }

    public static GlobalSyncResult SyncGlobal(
        HostEnvironment host,
        SubcoreConfig global,
        SystemPaths? system = null)
    {
        var mcp = McpServerLocator.Resolve(host, global, system: system);
        var hosts = HostInstaller.InstallAll(host, global, mcp, system: system);
        return SummarizeHosts(hosts);
    }

    public static GlobalSyncResult SummarizeHosts(IReadOnlyList<HostInstallResult> hosts)
    {
        var installed = 0;
        var upToDate = 0;
        var skipped = 0;
        var manual = 0;
        foreach (var host in hosts)
        {
            switch (host.Status)
            {
                case InstallStatus.Installed:
                    installed++;
                    break;
                case InstallStatus.UpToDate:
                    upToDate++;
                    break;
                case InstallStatus.Skipped:
                    skipped++;
                    break;
                case InstallStatus.Manual:
                    manual++;
                    break;
            }
        }

        return new GlobalSyncResult(hosts, installed, upToDate, skipped, manual);
    }
}
