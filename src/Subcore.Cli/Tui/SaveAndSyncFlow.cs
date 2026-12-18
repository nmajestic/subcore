using Subcore.Core;
using Subcore.Core.Hosts;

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
        GlobalSyncResult sync;
        try
        {
            sync = ConfigSyncService.SyncGlobal(state.Host, state.DraftConfig, system: state.System);
        }
        catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new TuiSyncOutcome(
                Ok: false,
                Summary: $"Saved config, but host sync failed: {ex.Message}",
                Details: [ex.Message]);
        }

        var foundResults = sync.Hosts.Where(r => r.Found).ToList();
        if (foundResults.Count == 0)
        {
            return new TuiSyncOutcome(
                Ok: true,
                Summary: "Saved config; no supported AI hosts detected to sync",
                Details: []);
        }

        var counts = ConfigSyncService.SummarizeHosts(foundResults);
        var summaryParts = new List<string>();
        if (counts.Installed > 0)
            summaryParts.Add($"{counts.Installed} updated");
        if (counts.UpToDate > 0)
            summaryParts.Add($"{counts.UpToDate} up to date");
        if (counts.Manual > 0)
            summaryParts.Add($"{counts.Manual} manual");
        if (counts.Skipped > 0)
            summaryParts.Add($"{counts.Skipped} skipped");

        var summary = $"Saved & synced hosts: {string.Join(", ", summaryParts)}";
        var details = foundResults.Select(FormatHostResult).ToList();
        return new TuiSyncOutcome(Ok: counts.Manual == 0, Summary: summary, Details: details);
    }

    private static TuiSyncOutcome ExecuteModSync(ConfigTuiState state)
    {
        try
        {
            var sync = ConfigSyncService.SyncMod(state.ModDir, state.DraftConfig);
            if (sync.Skipped || sync.Agents is not { } result)
            {
                return new TuiSyncOutcome(
                    Ok: true,
                    Summary: "Saved subcore.json (no About/About.xml found; skipped AGENTS.md sync)",
                    Details: []);
            }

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
