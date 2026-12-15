using Subcore.Core;
using Subcore.Core.Hosts;
using Subcore.Core.Scaffold;

namespace Subcore.Cli.Tui;

internal static class SaveAndSyncFlow
{
    public static TuiSyncOutcome Execute(ConfigTuiState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.IsModMode ? ExecuteModSync(state) : ExecuteGlobalSync(state);
    }

    private static TuiSyncOutcome ExecuteGlobalSync(ConfigTuiState state)
    {
        McpServerCommand mcp;
        try
        {
            mcp = McpServerLocator.Resolve(state.Host, state.DraftConfig, system: state.System);
        }
        catch (Exception ex) when (ex is SubcoreException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new TuiSyncOutcome(
                Ok: false,
                Summary: $"Saved config, but host sync failed: {ex.Message}",
                Details: [ex.Message]);
        }

        IReadOnlyList<HostInstallResult> results;
        try
        {
            results = HostInstaller.InstallAll(state.Host, state.DraftConfig, mcp, system: state.System);
        }
        catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new TuiSyncOutcome(
                Ok: false,
                Summary: $"Saved config, but host sync failed: {ex.Message}",
                Details: [ex.Message]);
        }

        var foundResults = results.Where(r => r.Found).ToList();
        if (foundResults.Count == 0)
        {
            return new TuiSyncOutcome(
                Ok: true,
                Summary: "Saved config; no supported AI hosts detected to sync",
                Details: []);
        }

        var installed = foundResults.Count(r => r.Status == InstallStatus.Installed);
        var upToDate = foundResults.Count(r => r.Status == InstallStatus.UpToDate);
        var manual = foundResults.Count(r => r.Status == InstallStatus.Manual);
        var skipped = foundResults.Count(r => r.Status == InstallStatus.Skipped);

        var summaryParts = new List<string>();
        if (installed > 0)
            summaryParts.Add($"{installed} updated");
        if (upToDate > 0)
            summaryParts.Add($"{upToDate} up to date");
        if (manual > 0)
            summaryParts.Add($"{manual} manual");
        if (skipped > 0)
            summaryParts.Add($"{skipped} skipped");

        var summary = $"Saved & synced hosts: {string.Join(", ", summaryParts)}";
        var details = foundResults.Select(FormatHostResult).ToList();
        return new TuiSyncOutcome(Ok: manual == 0, Summary: summary, Details: details);
    }

    private static TuiSyncOutcome ExecuteModSync(ConfigTuiState state)
    {
        var modDir = state.ModDir;
        if (string.IsNullOrWhiteSpace(modDir) || !File.Exists(Path.Combine(modDir, "About", "About.xml")))
        {
            return new TuiSyncOutcome(
                Ok: true,
                Summary: "Saved subcore.json (no About/About.xml found; skipped AGENTS.md sync)",
                Details: []);
        }

        try
        {
            var agentsPath = Path.Combine(modDir, "AGENTS.md");
            var mode = AgentsFileGenerator.DetectExistingMode(agentsPath);
            var result = AgentsFileGenerator.Sync(new AgentsRequest(
                modDir,
                Mode: mode,
                Shims: [],
                GlobalModels: state.DraftConfig.Models));

            var statusLabel = !result.Ok
                ? "failed"
                : result.Changed
                    ? "updated"
                    : "up to date";

            var details = new List<string>();
            if (!result.Ok)
            {
                details.Add(result.Error ?? "AGENTS.md sync failed.");
            }
            else
            {
                details.Add($"- AGENTS.md: {statusLabel} ({result.AgentsPath})");
                foreach (var warning in result.Warnings)
                    details.Add($"- Warning: {warning}");
            }

            return new TuiSyncOutcome(
                Ok: result.Ok,
                Summary: $"Saved subcore.json & synced AGENTS.md ({statusLabel})",
                Details: details);
        }
        catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new TuiSyncOutcome(
                Ok: false,
                Summary: $"Saved subcore.json, but AGENTS.md sync failed: {ex.Message}",
                Details: [ex.Message]);
        }
    }

    private static string FormatHostResult(HostInstallResult result)
    {
        return result.Status switch
        {
            InstallStatus.Installed => result.Path is not null
                ? $"- {result.DisplayName}: installed ({result.Path})"
                : $"- {result.DisplayName}: installed",
            InstallStatus.UpToDate => $"- {result.DisplayName}: up to date",
            InstallStatus.Manual => result.Detail is not null
                ? $"- {result.DisplayName}: manual action required ({result.Detail})"
                : $"- {result.DisplayName}: manual action required",
            _ => $"- {result.DisplayName}: skipped",
        };
    }
}
